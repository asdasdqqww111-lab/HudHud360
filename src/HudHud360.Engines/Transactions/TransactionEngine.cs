using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Records;
using HudHud360.Engines.Rules;
using HudHud360.Engines.System;
using HudHud360.Engines.Notifications;
using HudHud360.Security;
using Microsoft.Data.Sqlite;

namespace HudHud360.Engines.Transactions;

/// <summary>
/// Summary of one operation performed inside a transaction. The data write is atomic (committed together with the
/// whole transaction); the post-commit side effects (AfterSave rules, notifications, rule actions, workflow events)
/// are recorded here and run by <see cref="TransactionEngine"/> only after the transaction has committed.
/// </summary>
public enum TxOperationKind { Save, Delete, Archive, Restore }

public sealed record TxOperation(
    TxOperationKind Kind, TableDef Table, long Id, bool Created,
    Dictionary<string, object?> Saved, Dictionary<string, object?>? Old,
    RuleOutcome? Before, SaveOptions? Options, string Source, List<string>? ChangedRelations = null);

/// <summary>
/// Outcome of a transaction: the list of operations that were committed (in order) and whether the transaction
/// committed or rolled back. Rollback means NO data write from any operation is present in the database.
/// </summary>
public sealed record TransactionResult(bool Committed, int OperationCount, List<TxOperation> Operations, string? Error)
{
    public long LastId => Operations.LastOrDefault()?.Id ?? 0;
}

/// <summary>
/// The scope handed to the body of a transaction. Every data operation executed through it joins the single
/// transaction owned by <see cref="TransactionEngine"/>, so either ALL operations commit together or NONE do.
/// Post-commit side effects are deferred until the engine commits the transaction.
/// </summary>
public sealed class TxScope
{
    private readonly TransactionEngine _engine;
    private readonly UserSession _session;
    private readonly SqliteConnection _conn;
    private readonly SqliteTransaction _tx;
    private readonly List<TxOperation> _operations = [];

    internal TxScope(TransactionEngine engine, UserSession session, SqliteConnection conn, SqliteTransaction tx)
    {
        _engine = engine; _session = session; _conn = conn; _tx = tx;
    }

    public int OperationCount => _operations.Count;

    /// <summary>Creates a record atomically inside the transaction. Returns the new record id.</summary>
    public long Save(TableDef t, IDictionary<string, object?> values, SaveOptions? options = null)
    {
        options ??= new SaveOptions();
        var core = _engine.Records.SaveAtomic(_session, t, null, values, options, _conn, _tx);
        _operations.Add(new TxOperation(TxOperationKind.Save, t, core.Id, true, core.Saved, core.Old, core.Before, options, options.Source, core.ChangedRelations));
        return core.Id;
    }

    /// <summary>Updates a record atomically inside the transaction.</summary>
    public void Update(TableDef t, long id, IDictionary<string, object?> values, SaveOptions? options = null)
    {
        options ??= new SaveOptions();
        var core = _engine.Records.SaveAtomic(_session, t, id, values, options, _conn, _tx);
        _operations.Add(new TxOperation(TxOperationKind.Save, t, core.Id, false, core.Saved, core.Old, core.Before, options, options.Source, core.ChangedRelations));
    }

    /// <summary>Deletes a record atomically inside the transaction (guards + referential check run first).</summary>
    public void Delete(TableDef t, long id, string? reason = null)
    {
        var core = _engine.Records.DeleteAtomic(_session, t, id, reason, "محرك معاملات", _conn, _tx);
        _operations.Add(new TxOperation(TxOperationKind.Delete, t, id, false, [], core.Old, null, null, "محرك معاملات"));
    }

    /// <summary>Archives or restores a record atomically inside the transaction.</summary>
    public void Archive(TableDef t, long id, bool archived)
    {
        var core = _engine.Records.ArchiveAtomic(_session, t, id, archived, "محرك معاملات", _conn, _tx);
        _operations.Add(new TxOperation(archived ? TxOperationKind.Archive : TxOperationKind.Restore, t, id, false, core.New, core.Old, null, null, "محرك معاملات"));
    }

    /// <summary>Creates a named savepoint for partial, controlled rollback within the transaction.</summary>
    private readonly List<(string Name, int Count)> checkpoints = [];
    public void Savepoint(string name)
    {
        Dapper.SqlMapper.Execute(_conn, $"SAVEPOINT {SqlIdent(name)}", transaction: _tx);
        checkpoints.Add((name, _operations.Count));
    }

    /// <summary>Rolls back to a named savepoint (everything after the savepoint is undone, the rest stays) and releases it.</summary>
    public void RollbackTo(string name)
    {
        int i = checkpoints.FindLastIndex(x => StringComparer.OrdinalIgnoreCase.Equals(x.Name, name));
        if (i < 0) throw new InvalidOperationException("نقطة تراجع غير معروفة");
        Dapper.SqlMapper.Execute(_conn, $"ROLLBACK TO {SqlIdent(name)}", transaction: _tx);
        Dapper.SqlMapper.Execute(_conn, $"RELEASE {SqlIdent(name)}", transaction: _tx);
        _operations.RemoveRange(checkpoints[i].Count, _operations.Count - checkpoints[i].Count);
        checkpoints.RemoveRange(i, checkpoints.Count - i);
    }

    private static string SqlIdent(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    /// <summary>Executes a parameterized (bound-parameters only) SQL statement inside the transaction.</summary>
    public int Execute(string sql, object? parameters = null) => Dapper.SqlMapper.Execute(_conn, sql, parameters, _tx);

    /// <summary>Runs a scalar parameterized query inside the transaction.</summary>
    public T? ExecuteScalar<T>(string sql, object? parameters = null) => Dapper.SqlMapper.ExecuteScalar<T>(_conn, sql, parameters, _tx);

    internal IReadOnlyList<TxOperation> Operations => _operations;
    internal SqliteConnection Connection => _conn;
    internal SqliteTransaction Transaction => _tx;
}

/// <summary>
/// General, platform-level transaction engine for multi-step, multi-record operations.
///
/// It opens ONE SQLite connection + transaction, executes any number of record creates/updates/deletes/archives
/// (and parameterized SQL) against it, then commits. If any operation throws, the whole transaction rolls back —
/// no partial, inconsistent data is left. Post-commit side effects (AfterSave rules, notifications, rule-requested
/// actions, workflow events) are executed only AFTER a successful commit, so a rolled-back transaction never
/// triggers them. Supports savepoints for partial rollback and nested savepoint-based rollback.
///
/// This is a shared engine: any template, workflow, block graph or action can use it to make a multi-record
/// operation atomic, instead of composing independent saves that cannot be rolled back together.
/// </summary>
public sealed class TransactionEngine(SystemContext ctx, RecordService records, RulesEngine rules, AuditService audit, NotificationService notifications)
{
    public RecordService Records => records;

    /// <summary>
    /// Runs <paramref name="body"/> inside a single transaction. Commits on success and runs the deferred
    /// post-commit side effects for every operation; rolls back (and runs no side effects) on any failure.
    /// </summary>
    public TransactionResult Run(UserSession s, string source, Action<TxScope> body) =>
        ctx.Invoke("transactions",s,()=>RunCore(s,source,body));
    private TransactionResult RunCore(UserSession s, string source, Action<TxScope> body)
    {
        var result = new TransactionResult(false, 0, [], null);
        using var c = ctx.Db.Open();
        using var tx = c.BeginTransaction();
        var scope = new TxScope(this, s, c, tx);
        try
        {
            body(scope);
            tx.Commit();
        }
        catch (Exception)
        {
            try { tx.Rollback(); } catch { /* already rolled back / connection lost */ }
            audit.Write(s, "معاملة رُجِعت", source: source, conn: c);
            throw;
        }
        return FinishCommitted(s, scope, source, c);
    }

    /// <summary>Async variant of <see cref="Run"/>.</summary>
    public Task<TransactionResult> RunAsync(UserSession s, string source, Func<TxScope, Task> body, CancellationToken ct = default) =>
        ctx.Engine is { } engine ? engine.InvokeAsync("transactions",s,()=>RunCoreAsync(s,source,body,ct)) : RunCoreAsync(s,source,body,ct);
    private async Task<TransactionResult> RunCoreAsync(UserSession s, string source, Func<TxScope, Task> body, CancellationToken ct)
    {
        s.DemandSystem(ctx.Info.SystemId);
        var result = new TransactionResult(false, 0, [], null);
        using var c = await ctx.Db.OpenAsync(ct);
        using var tx = c.BeginTransaction();
        var scope = new TxScope(this, s, c, tx);
        try
        {
            await body(scope).ConfigureAwait(false);
            tx.Commit();
        }
        catch (Exception)
        {
            try { tx.Rollback(); } catch { }
            audit.Write(s, "معاملة رُجِعت", source: source, conn: c);
            throw;
        }
        return FinishCommitted(s, scope, source, c);
    }

    /// <summary>
    /// Runs the side effects that must NOT be part of the atomic data write: AfterSave rules, notifications,
    /// rule-requested action sequences and workflow/record-change events. Identical to what <see cref="RecordService.Save"/>
    /// does after its own commit, applied here per committed operation.
    /// </summary>
    private TransactionResult FinishCommitted(UserSession s, TxScope scope, string source, SqliteConnection c)
    {
        var warnings = new List<string>();
        void After(Action action)
        {
            try { action(); } catch (Exception e) { warnings.Add(e.Message); }
        }
        After(() => audit.Write(s, "معاملة نفّذت", source: source, conn: c));
        foreach (var op in scope.Operations) After(() => RunPostCommit(s, op));
        After(() => RunTransactionCompletion(s, scope.Operations));
        if (warnings.Count != 0) After(() => audit.Write(s, "تحذير بعد الحفظ", newValues: warnings.ToArray(), source: source, conn: c));
        return new TransactionResult(true, scope.OperationCount, [.. scope.Operations], warnings.Count == 0 ? null : string.Join("; ", warnings));
    }

    private void RunPostCommit(UserSession s, TxOperation op)
    {
        switch (op.Kind)
        {
            case TxOperationKind.Save:
            {
                var after = rules.Evaluate(op.Table, op.Saved, RuleTrigger.AfterSave, s);
                var beforeNotifications = op.Before?.Notifications ?? [];
                foreach (var (title, body) in beforeNotifications.Concat(after.Notifications))
                    notifications.Send(NotificationCategories.Rule, title, body, tableId: op.Table.Id, recordId: op.Id);
                var ruleActions = (op.Before?.Actions ?? []).Concat(after.Actions).Where(a => a.Count > 0).ToList();
                if (ruleActions.Count > 0 && op.Options is not { Draft: true })
                    records.PublishRuleActions(new RuleActionsEvent(op.Table, op.Id, op.Saved, ruleActions, s));
                // RelationChange rules fire when relation fields changed on this write (post-commit).
                if (op.ChangedRelations is { Count: > 0 } rels && op.Options is not { Draft: true })
                {
                    var relChange = rules.Evaluate(op.Table, op.Saved, RuleTrigger.RelationChange, s);
                    foreach (var (title, body) in relChange.Notifications)
                        notifications.Send(NotificationCategories.Rule, title, body, tableId: op.Table.Id, recordId: op.Id);
                    var relActions = relChange.Actions.Where(a => a.Count > 0).ToList();
                    if (relActions.Count > 0)
                        records.PublishRuleActions(new RuleActionsEvent(op.Table, op.Id, op.Saved, relActions, s));
                }
                if (op.Options is not { SkipWorkflows: true } and not { Draft: true })
                    records.Publish(new RecordEvent(op.Created ? RecordEventKind.Created : RecordEventKind.Updated, op.Table, op.Id, op.Old, op.Saved, s, op.Source));
                break;
            }
            case TxOperationKind.Delete:
                records.Publish(new RecordEvent(RecordEventKind.Deleted, op.Table, op.Id, op.Old, null, s, op.Source));
                break;
            case TxOperationKind.Restore:
            case TxOperationKind.Archive:
                records.Publish(new RecordEvent(op.Kind == TxOperationKind.Restore ? RecordEventKind.Restored : RecordEventKind.Archived, op.Table, op.Id, op.Old, op.Saved, s, op.Source));
                break;
        }
    }

    /// <summary>Fires TransactionCompletion rules once per distinct table touched by a committed transaction.</summary>
    private void RunTransactionCompletion(UserSession s, IReadOnlyList<TxOperation> ops)
    {
        foreach (var table in ops.Select(o => o.Table).Distinct().ToList())
        {
            var last = ops.Last(o => o.Table == table);
            var outcome = rules.Evaluate(table, last.Saved ?? last.Old ?? [], RuleTrigger.TransactionCompletion, s);
            foreach (var (title, body) in outcome.Notifications)
                notifications.Send(NotificationCategories.Rule, title, body, tableId: table.Id, recordId: last.Id);
            var actions = outcome.Actions.Where(a => a.Count > 0).ToList();
            if (actions.Count > 0)
                records.PublishRuleActions(new RuleActionsEvent(table, last.Id, last.Saved ?? last.Old ?? [], actions, s));
        }
    }
}

internal static class ExceptionExt
{
    public static string? UserMessage(this Exception ex) => ex is HudHudException hex ? hex.UserMessage : null;
}
