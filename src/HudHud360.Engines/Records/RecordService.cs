using System.Globalization;
using Microsoft.Data.Sqlite;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Core.Validation;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Operations;
using HudHud360.Engines.Rules;
using HudHud360.Engines.System;
using HudHud360.Security;

namespace HudHud360.Engines.Records;

public enum RecordEventKind { Created, Updated, Deleted, Archived, Restored }

public sealed record RecordEvent(RecordEventKind Kind, TableDef Table, long Id, IReadOnlyDictionary<string, object?>? Old, IReadOnlyDictionary<string, object?>? New, UserSession Session, string Source);

public sealed record RuleActionsEvent(TableDef Table, long Id, Dictionary<string, object?> Record, List<List<ActionStep>> Actions, UserSession Session);

public sealed class SaveOptions
{
    public bool Draft { get; set; }
    public string Source { get; set; } = "واجهة المستخدم";
    public string? Reason { get; set; }
    public bool SkipWorkflows { get; set; }
    /// <summary>Per-form required overrides (field id → required).</summary>
    public Dictionary<string, bool>? RequiredOverrides { get; set; }
    /// <summary>Optimistic-concurrency check: the <c>_version</c> the caller loaded. If the stored version differs at
    /// update time, the write affects 0 rows and a conflict is raised. Null disables the check (existing behavior).</summary>
    public long? ExpectedVersion { get; set; }
}

public sealed class SaveResult
{
    public long Id { get; init; }
    public bool Created { get; init; }
    public List<string> Messages { get; init; } = [];
}

/// <summary>Write being checked by <see cref="IRecordGuard"/> (after rules, calculated fields and validation; before the transaction).</summary>
public sealed class RecordGuardContext
{
    public required UserSession Session { get; init; }
    public required TableDef Table { get; init; }
    public long? Id { get; init; }
    public bool IsNew => Id is null;
    public IReadOnlyDictionary<string, object?>? Old { get; init; }
    /// <summary>Values that will be written (field name → normalized value). Guards may change them.</summary>
    public required Dictionary<string, object?> Work { get; init; }
    public required IReadOnlySet<string> Changed { get; init; }
    public required List<ValidationError> Errors { get; init; }
    public required SaveOptions Options { get; init; }
}

/// <summary>
/// Engine-level invariants that must hold for every write path (forms, grids, imports, actions, workflows, plugins):
/// a guard can adjust values, add validation errors or throw to refuse a delete/archive.
/// </summary>
public interface IRecordGuard
{
    void BeforeSave(RecordGuardContext g);
    void BeforeDelete(UserSession s, TableDef t, long id, IReadOnlyDictionary<string, object?> old);
    void BeforeArchive(UserSession s, TableDef t, long id, bool archived);
}

/// <summary>
/// Engine-level read scope combined (AND) with the role's record scope on List/Get/Count/Aggregate – e.g. the warehouse engine
/// restricts documents, movements and balances to the warehouses the user may see. Return null for no extra restriction.
/// </summary>
public interface IRecordReadScope
{
    ConditionNode? ReadFilter(UserSession s, TableDef t);
}

public sealed class DeleteImpact
{
    public List<string> Blocking { get; } = [];
    public List<string> Cascades { get; } = [];
    public List<string> Nullified { get; } = [];
    public bool CanDelete => Blocking.Count == 0;
}

/// <summary>
/// The secure gateway to user data. Enforces table/field/record permissions, validation, rules, calculated fields,
/// auto numbers, secret encryption and auditing – all inside the service layer, independent of the UI.
/// </summary>
public sealed class RecordService(SystemContext ctx, RulesEngine rules, AuditService audit, Notifications.NotificationService notifications, ComplexOperationsEngine operations)
{
    public const string Mask = "••••••";
    public event Action<RecordEvent>? RecordChanged;
    /// <summary>Raised after commit when rules requested action sequences (RunActions effect). Executed by the action engine.</summary>
    public event Action<RuleActionsEvent>? RuleActionsRequested;
    /// <summary>Engine guards (e.g. the inventory engine) consulted on every save, delete and archive.</summary>
    public List<IRecordGuard> Guards { get; } = [];
    /// <summary>The platform transaction engine, set by SystemServices after construction (avoids a construction-time cycle).
    /// Used by bulk operations so they are atomic (all-or-nothing) with correct post-commit side effects.</summary>
    public Transactions.TransactionEngine? Transactions { get; set; }
    /// <summary>Publishes a change made by an engine that writes inside its own transaction (workflows, notifications).</summary>
    public void Publish(RecordEvent e) => RecordChanged?.Invoke(e);

    /// <summary>Raises the rule-actions event for a committed operation (used by the transaction engine's post-commit phase).</summary>
    public void PublishRuleActions(RuleActionsEvent e) => RuleActionsRequested?.Invoke(e);

    private static UserRef Ref(UserSession s) => new(s.User.Id, s.UserName);
    private Func<string, object?, string, object?> LookupProvider(TableDef t, UserSession? s) => new LookupEngine(ctx).Provider(t, s);
    internal ConditionNode? SecurityFilter(UserSession s, TableDef t)
    {
        var filter = s.RecordFilter(t.Id, fid => t.Field(fid)?.Name);
        foreach (var scope in ReadScopes)
            if (scope.ReadFilter(s, t) is { } extra) filter = filter is null ? extra : ConditionNode.All(filter, extra);
        return filter;
    }

    /// <summary>Engine read scopes (see <see cref="IRecordReadScope"/>).</summary>
    public List<IRecordReadScope> ReadScopes { get; } = [];

    public TableDef Table(string idOrName) => ctx.Design.Table(idOrName) ?? throw new HudHudException(ErrorCategory.NotFound, $"الجدول «{idOrName}» غير موجود.");

    // ------------------------------------------------------------------ read

    public PagedResult List(UserSession s, RecordQuery q) => ctx.Invoke("records",s,()=>ListCore(s,q));
    private PagedResult ListCore(UserSession s, RecordQuery q)
    {
        s.Demand(q.Table.Id, TablePermission.View, q.Table.ToString());
        ApplyQueryRights(s, q);
        q.SecurityFilter = SecurityFilter(s, q.Table);
        if (q.OnlyArchived || q.IncludeArchived) s.Demand(q.Table.Id, TablePermission.View, q.Table.ToString());
        var r = ctx.Repository.Query(q, Ref(s));
        foreach (var row in r.Rows) Present(s, q.Table, row);
        return r;
    }

    /// <summary>
    /// Search / filter rights (1.3) and field secrecy inside queries:
    /// typed search needs <see cref="TablePermission.Search"/> and only looks into fields the user can see (a match in a hidden field
    /// must not reveal that the record exists); an ad-hoc user filter needs <see cref="TablePermission.Filter"/> and may not reference
    /// hidden fields; sorting by a hidden field is ignored (the order would leak its values).
    /// </summary>
    private static void ApplyQueryRights(UserSession s, RecordQuery q)
    {
        var t = q.Table;
        bool Hidden(string? idOrName) => idOrName is not null && t.Field(idOrName) is { } f && s.FieldAccessFor(t.Id, f.Id) == FieldAccess.Hidden;
        if (!string.IsNullOrWhiteSpace(q.SearchText))
        {
            s.Demand(t.Id, TablePermission.Search, t.ToString());
            var visible = t.Fields.Where(f => s.FieldAccessFor(t.Id, f.Id) != FieldAccess.Hidden).Select(f => f.Id).ToHashSet();
            q.SearchFieldIds = (q.SearchFieldIds ?? [.. visible]).Where(visible.Contains).ToList();
        }
        if (q.UserFilter is { } uf)
        {
            s.Demand(t.Id, TablePermission.Filter, t.ToString());
            var names = t.Fields.Where(f => s.FieldAccessFor(t.Id, f.Id) == FieldAccess.Hidden).SelectMany(f => new[] { f.Id, f.Name }).ToList();
            foreach (var n in Flatten(uf))
            {
                var bad = n.Kind switch
                {
                    ConditionKind.Comparison => Hidden(n.Field) || (n.RightKind == OperandKind.Field && Hidden(n.Value)),
                    ConditionKind.Expression => names.Any(x => (n.Expression ?? "").Contains(x, StringComparison.OrdinalIgnoreCase)),
                    _ => false
                };
                if (bad) throw s.Deny("لا يمكنك التصفية على حقل غير مسموح لك برؤيته.");
            }
            q.Filter = q.Filter is null ? uf : ConditionNode.All(q.Filter, uf);
            q.UserFilter = null;
        }
        if (q.Sort.Count > 0) q.Sort = q.Sort.Where(x => !Hidden(x.Path)).ToList();
    }

    private static IEnumerable<ConditionNode> Flatten(ConditionNode n) => n.Children.SelectMany(Flatten).Prepend(n);

    public Dictionary<string, object?>? Get(UserSession s, TableDef t, long id, bool present = true) => ctx.Invoke("records",s,()=>GetCore(s,t,id,present));
    private Dictionary<string,object?>? GetCore(UserSession s, TableDef t, long id, bool present)
    {
        s.Demand(t.Id, TablePermission.View, t.ToString());
        var row = ctx.Repository.Query(new RecordQuery { Table = t, Ids = [id], IncludeArchived = true, SecurityFilter = SecurityFilter(s, t), Limit = 1 }, Ref(s)).Rows.FirstOrDefault();
        if (row is not null && present) Present(s, t, row);
        return row;
    }

    public long Count(UserSession s, TableDef t, ConditionNode? filter = null)
    {
        s.DemandSystem(ctx.Info.SystemId);
        s.Demand(t.Id, TablePermission.View, t.ToString());
        return ctx.Repository.Count(t, filter, SecurityFilter(s, t), Ref(s));
    }

    public List<GroupValue> Aggregate(UserSession s, TableDef t, AggregateKind agg, string? valueField, string? groupField, string? dateBucket, ConditionNode? filter, int maxGroups = 50)
    {
        s.DemandSystem(ctx.Info.SystemId);
        s.Demand(t.Id, TablePermission.View, t.ToString());
        foreach (var fid in new[] { valueField, groupField }.Where(x => x is not null))
            if (t.Field(fid!) is { } f && s.FieldAccessFor(t.Id, f.Id) == FieldAccess.Hidden)
                throw s.Deny($"ليست لديك صلاحية على الحقل «{f}».");
        return ctx.Repository.Aggregate(t, agg, valueField, groupField, dateBucket, filter, SecurityFilter(s, t), Ref(s), maxGroups);
    }

    /// <summary>Compute each KPI period from the same scoped aggregate as charts, never from raw records.</summary>
    public decimal Kpi(UserSession s, TableDef t, AggregateKind aggregate, string? valueField, ConditionNode? filter, OperationBinding? binding)
    {
        if (binding != null) t = Table(t.Id);
        if (binding != null && valueField != null && (t.Field(valueField) is not { } field || !ComplexOperationsEngine.ProjectionField(field)))
            throw new PermissionDeniedException("حقل المؤشر غير متاح للحساب.");
        var projection = binding == null ? null : operations.BindProjection(s, binding, key => key.ToLowerInvariant() switch
        {
            "value" => "Value", "count" => "Count", _ => null
        });
        var group = Aggregate(s, t, aggregate, valueField, null, null, filter).FirstOrDefault();
        if (projection == null) return group?.Value ?? 0;
        var result = projection.Evaluate(new Dictionary<string, object?> { ["Value"] = group?.Value ?? 0, ["Count"] = group?.Count ?? 0 });
        return result is decimal or int or long or double && Values.TryNumber(result, out var number)
            ? number : throw new HudHudException(ErrorCategory.Validation, "عملية المؤشر يجب أن تعيد رقماً.");
    }

    /// <summary>Applies field-level security, secret masking and read-time formula fields to a raw row.</summary>
    public void Present(UserSession s, TableDef t, Dictionary<string, object?> row)
    {
        foreach (var f in t.Fields.Where(f => f.Type == FieldType.Formula))
        {
            try { row[f.Name] = ExpressionEvaluator.Evaluate(f.Settings.Expression!, RulesEngine.Scope(t, row, s, LookupProvider(t, s))); }
            catch (HudHudException) { row[f.Name] = "#خطأ"; }
        }
        foreach (var f in t.Fields)
        {
            if (s.FieldAccessFor(t.Id, f.Id) == FieldAccess.Hidden) { row.Remove(f.Name); row.Remove(f.Name + RecordRepository.DisplaySuffix); continue; }
            if (f.Type == FieldType.Secret && row.TryGetValue(f.Name, out var v) && !Values.IsEmpty(v)) row[f.Name] = Mask;
        }
    }

    public string RevealSecret(UserSession s, TableDef t, long id, string fieldId)
    {
        s.DemandSystem(ctx.Info.SystemId);
        var f = t.Field(fieldId) ?? throw new HudHudException(ErrorCategory.NotFound, "الحقل غير موجود.");
        if (f.Type != FieldType.Secret) throw new HudHudException(ErrorCategory.Validation, "الحقل ليس قيمة سرية.");
        if (s.FieldAccessFor(t.Id, f.Id) != FieldAccess.Edit) throw s.Deny($"ليست لديك صلاحية كشف «{f}».");
        var raw = Get(s, t, id, present: false) ?? throw new HudHudException(ErrorCategory.NotFound, "السجل غير موجود.");
        audit.Write(s, "كشف قيمة سرية", t.Id, t.Name, id, newValues: new { Field = f.Name }, source: "واجهة المستخدم");
        return raw.TryGetValue(f.Name, out var v) && v is string str ? ctx.KeyRing.DecryptValue(str) : "";
    }

    /// <summary>Default values for a new record (static defaults or "=expression").</summary>
    public Dictionary<string, object?> Defaults(UserSession s, TableDef t)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in t.Fields.Where(f => !string.IsNullOrWhiteSpace(f.DefaultValue)))
        {
            try
            {
                var raw = f.DefaultValue!.StartsWith('=') ? ExpressionEvaluator.Evaluate(f.DefaultValue[1..], RulesEngine.Scope(t, values, s, LookupProvider(t, s))) : f.DefaultValue;
                values[f.Name] = FieldValues.Normalize(f, raw, out var err) is var n && err is null ? n : null;
            }
            catch (HudHudException ex) { ctx.Logger.LogWarningSafe($"Default for {t.Name}.{f.Name} failed: {ex.Message}"); }
        }
        return values;
    }

    // ------------------------------------------------------------------ write

    public SaveResult Save(UserSession s, TableDef t, long? id, IDictionary<string, object?> input, SaveOptions? options = null) =>
        ctx.Invoke("records",s,()=>SaveCore(s,t,id,input,options));
    private SaveResult SaveCore(UserSession s, TableDef t, long? id, IDictionary<string,object?> input, SaveOptions? options)
    {
        options ??= new SaveOptions();
        var core = SaveAtomic(s, t, id, input, options, null, null);

        var after = rules.Evaluate(t, core.Saved, RuleTrigger.AfterSave, s);
        foreach (var (title, body) in core.Before.Notifications.Concat(after.Notifications))
            notifications.Send(Notifications.NotificationCategories.Rule, title, body, tableId: t.Id, recordId: core.Id);
        var ruleActions = core.Before.Actions.Concat(after.Actions).Where(a => a.Count > 0).ToList();
        if (ruleActions.Count > 0 && !options.Draft) RuleActionsRequested?.Invoke(new RuleActionsEvent(t, core.Id, core.Saved, ruleActions, s));
        // RelationChange rules fire when one or more relation fields changed on this write (post-commit).
        if (core.ChangedRelations.Count > 0 && !options.Draft)
        {
            var relChange = rules.Evaluate(t, core.Saved, RuleTrigger.RelationChange, s);
            foreach (var (title, body) in relChange.Notifications)
                notifications.Send(Notifications.NotificationCategories.Rule, title, body, tableId: t.Id, recordId: core.Id);
            var relActions = relChange.Actions.Where(a => a.Count > 0).ToList();
            if (relActions.Count > 0) RuleActionsRequested?.Invoke(new RuleActionsEvent(t, core.Id, core.Saved, relActions, s));
        }
        if (!options.SkipWorkflows && !options.Draft)
            RecordChanged?.Invoke(new RecordEvent(core.Created ? RecordEventKind.Created : RecordEventKind.Updated, t, core.Id, core.Old, core.Saved, s, options.Source));
        return new SaveResult { Id = core.Id, Created = core.Created, Messages = [.. core.Before.Messages, .. after.Messages] };
    }

    /// <summary>Fires UserAction rules for a record when a user explicitly triggers an action/command
    /// (e.g. from a button). Rules may notify or run actions. The action name is exposed to rules as $action.</summary>
    public void RunUserAction(UserSession s, TableDef t, long recordId, string actionName)
    {
        var record = Get(s, t, recordId) ?? throw new HudHudException(ErrorCategory.NotFound, "السجل غير موجود.");
        var outcome = rules.Evaluate(t, record, RuleTrigger.UserAction, s, onlyRules: ctx.Design.Rules
            .Where(r => r.Enabled && r.TableId == t.Id && r.Triggers.Contains(RuleTrigger.UserAction)));
        foreach (var (title, body) in outcome.Notifications)
            notifications.Send(Notifications.NotificationCategories.Rule, title, body, tableId: t.Id, recordId: recordId);
        var actions = outcome.Actions.Where(a => a.Count > 0).ToList();
        if (actions.Count > 0) RuleActionsRequested?.Invoke(new RuleActionsEvent(t, recordId, record, actions, s));
        audit.Write(s, "تشغيل إجراء", t.Id, t.Name, recordId, newValues: new { actionName, rules = outcome.Trace.Count }, source: "إجراء المستخدم", result: "نجاح");
    }

    /// <summary>
    /// The transactional core of a save: normalization, BeforeSave rules, calculated fields, validation, guards,
    /// secret encryption and the DB write (insert/update + audit). When <paramref name="conn"/>/<paramref name="tx"/>
    /// are supplied the write joins that caller-owned transaction (no commit here); otherwise it opens and commits
    /// its own. Side effects that must not be atomic (AfterSave rules, notifications, rule actions, workflow events)
    /// are NOT run here – the caller runs them after commit.
    /// </summary>
    internal AtomicSaveResult SaveAtomic(UserSession s, TableDef t, long? id, IDictionary<string, object?> input,
        SaveOptions options, SqliteConnection? conn, SqliteTransaction? tx)
    {
        var isNew = id is null;
        // A stale form must not be able to bypass new operation bindings or supply obsolete field rights.
        var schema = Table(t.Id);
        if (schema.BeforeSaveValidation != null || schema.Fields.Any(f => f.BeforeSaveCalculation != null || f.Settings.PresetNumber!=null)) t = schema;
        s.Demand(t.Id, isNew ? TablePermission.Add : TablePermission.Edit, t.ToString());
        Dictionary<string, object?>? old = null;
        if (!isNew)
        {
            old = conn is not null ? ctx.Repository.Get(t, id!.Value, conn) : Get(s, t, id!.Value, present: false);
            if (old is null) throw new HudHudException(ErrorCategory.NotFound, "السجل غير موجود أو ليست لديك صلاحية الوصول إليه.");
        }
        var work = new Dictionary<string, object?>(old ?? Defaults(s, t), StringComparer.OrdinalIgnoreCase);
        var errors = new List<ValidationError>();
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, raw) in input)
        {
            var f = t.Field(key);
            if (f is null || !FieldTypeInfo.HasColumn(f.Type) || f.Type is FieldType.AutoNumber or FieldType.Calculated) continue;
            if (f.ReadOnly && (!isNew || f.Settings.PresetNumber is 6 or 11)) continue;
            if (s.FieldAccessFor(t.Id, f.Id) != FieldAccess.Edit) continue;
            if (f.Type == FieldType.Secret && raw is string m && m == Mask) continue; // unchanged mask
            var v = FieldValues.Normalize(f, raw, out var err);
            if (err is not null) { errors.Add(new ValidationError(f.Id, err)); continue; }
            work[f.Name] = v; changed.Add(f.Name);
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        // Apply pure calculations in field order before rules, normalization/validation and guards.
        var calculations = schema.Fields.Where(f => f.BeforeSaveCalculation != null).OrderBy(f => f.Order).ToList();
        if (calculations.Count > 16) throw new HudHudException(ErrorCategory.Validation, "الحد الأقصى 16 عملية حساب قبل الحفظ.");
        foreach (var f in calculations)
        {
            if (!ComplexOperationsEngine.ProjectionField(f) || f.ReadOnly || f.Type is FieldType.AutoNumber or FieldType.Calculated ||
                s.FieldAccessFor(schema.Id, f.Id) != FieldAccess.Edit)
                throw new PermissionDeniedException("حقل ناتج العملية غير قابل للتحرير.");
            var value = operations.BindRow(s, schema, f.BeforeSaveCalculation!).Evaluate(work);
            work[f.Name] = FieldValues.Normalize(f, value, out var error);
            if (error != null) throw new ValidationFailedException([new(f.Id, error)]);
            changed.Add(f.Name);
        }

        // rules (before save) may set values or block saving
        var outcome = rules.Evaluate(t, work, RuleTrigger.BeforeSave, s);
        foreach (var (fname, v) in outcome.SetValues)
        {
            var f = t.Field(fname)!;
            work[f.Name] = FieldValues.Normalize(f, v, out var err);
            if (err is not null) errors.Add(new ValidationError(f.Id, err));
        }
        if (outcome.BlockSaveMessages.Count > 0) errors.AddRange(outcome.BlockSaveMessages.Select(m => new ValidationError(null, m)));
        if (outcome.Errors.Count > 0) ctx.Logger.LogWarningSafe(string.Join("; ", outcome.Errors));

        // calculated (stored) fields
        foreach (var f in t.Fields.Where(f => f.Type == FieldType.Calculated))
        {
            try { work[f.Name] = FieldValues.Normalize(f, ExpressionEvaluator.Evaluate(f.Settings.Expression!, RulesEngine.Scope(t, work, s, LookupProvider(t, s))), out _); }
            catch (HudHudException ex) { errors.Add(new ValidationError(f.Id, $"تعذر حساب «{f}»: {ex.UserMessage}")); }
        }

        if (schema.BeforeSaveValidation is { } validation && operations.BindRow(s, schema, validation, validation: true).Evaluate(work) is not true)
            errors.Add(new ValidationError(null, "لم يتحقق شرط عملية التحقق قبل الحفظ. راجع البيانات."));

        // validation
        var scope = RulesEngine.Scope(t, work, s, LookupProvider(t, s));
        foreach (var f in t.Fields.Where(f => FieldTypeInfo.HasColumn(f.Type)))
        {
            work.TryGetValue(f.Name, out var v);
            bool? req = options.Draft ? false : options.RequiredOverrides?.TryGetValue(f.Id, out var ro) == true ? ro : outcome.Required.Contains(f.Id) || outcome.Required.Contains(f.Name) ? true : null;
            if (f.Type == FieldType.Secret && !changed.Contains(f.Name) && v is string sv && sv.StartsWith("enc1:")) continue;
            errors.AddRange(FieldValues.Validate(f, v, scope, req).Select(m => new ValidationError(f.Id, m)));
            if (f.Unique && !Values.IsEmpty(v) && ctx.Repository.ExistsWithValue(t, f, v, id))
                errors.Add(new ValidationError(f.Id, $"القيمة «{Values.Text(v)}» موجودة مسبقاً في «{f}» ويجب أن تكون فريدة."));
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        // engine guards (inventory invariants etc.): run last, after rules and validation, so nothing can override them
        if (Guards.Count > 0)
        {
            var g = new RecordGuardContext { Session = s, Table = t, Id = id, Old = old, Work = work, Changed = changed, Errors = errors, Options = options };
            foreach (var guard in Guards) guard.BeforeSave(g);
            if (errors.Count > 0) throw new ValidationFailedException(errors);
        }

        // secrets
        foreach (var f in t.Fields.Where(f => f.Type == FieldType.Secret && changed.Contains(f.Name)))
            if (work[f.Name] is string plain && plain.Length > 0 && !plain.StartsWith("enc1:")) work[f.Name] = ctx.KeyRing.EncryptValue(plain);

        work[SystemColumns.Draft] = options.Draft;
        long newId;
        if (conn is not null)
        {
            if (isNew)
            {
                foreach (var f in t.Fields.Where(f => f.Type == FieldType.AutoNumber))
                {
                    var n = ctx.Repository.NextSequence($"{t.Id}:{f.Id}", conn, tx);
                    work[f.Name] = (f.Settings.AutoNumberPrefix ?? "") + n.ToString(CultureInfo.InvariantCulture).PadLeft(Math.Clamp(f.Settings.AutoNumberPadding, 1, 12), '0');
                }
                newId = ctx.Repository.Insert(t, work, Ref(s), conn, tx);
                audit.Write(s, "إضافة", t.Id, t.Name, newId, newValues: AuditView(t, work), source: options.Source, reason: options.Reason, conn: conn, tx: tx);
            }
            else
            {
                newId = id!.Value;
                var diffOld = new Dictionary<string, object?>(); var diffNew = new Dictionary<string, object?>();
                foreach (var f in t.Fields.Where(f => FieldTypeInfo.HasColumn(f.Type)))
                {
                    old!.TryGetValue(f.Name, out var ov); work.TryGetValue(f.Name, out var nv);
                    if (!Values.Equals(ov, nv) || Values.Text(ov) != Values.Text(nv)) { diffOld[f.Name] = f.Type == FieldType.Secret ? Mask : ov; diffNew[f.Name] = f.Type == FieldType.Secret ? Mask : nv; }
                }
                CheckOptimistic(ctx.Repository.Update(t, newId, work, Ref(s), conn, tx, options.ExpectedVersion), options.ExpectedVersion, t, newId);
                audit.Write(s, "تعديل", t.Id, t.Name, newId, diffOld, diffNew, source: options.Source, reason: options.Reason, conn: conn, tx: tx);
            }
        }
        else
        {
            using var c = ctx.Db.Open();
            using var ownTx = c.BeginTransaction();
            try
            {
                if (isNew)
                {
                    foreach (var f in t.Fields.Where(f => f.Type == FieldType.AutoNumber))
                    {
                        var n = ctx.Repository.NextSequence($"{t.Id}:{f.Id}", c, ownTx);
                        work[f.Name] = (f.Settings.AutoNumberPrefix ?? "") + n.ToString(CultureInfo.InvariantCulture).PadLeft(Math.Clamp(f.Settings.AutoNumberPadding, 1, 12), '0');
                    }
                    newId = ctx.Repository.Insert(t, work, Ref(s), c, ownTx);
                    audit.Write(s, "إضافة", t.Id, t.Name, newId, newValues: AuditView(t, work), source: options.Source, reason: options.Reason, conn: c, tx: ownTx);
                }
                else
                {
                    newId = id!.Value;
                    var diffOld = new Dictionary<string, object?>(); var diffNew = new Dictionary<string, object?>();
                    foreach (var f in t.Fields.Where(f => FieldTypeInfo.HasColumn(f.Type)))
                    {
                        old!.TryGetValue(f.Name, out var ov); work.TryGetValue(f.Name, out var nv);
                        if (!Values.Equals(ov, nv) || Values.Text(ov) != Values.Text(nv)) { diffOld[f.Name] = f.Type == FieldType.Secret ? Mask : ov; diffNew[f.Name] = f.Type == FieldType.Secret ? Mask : nv; }
                    }
                    CheckOptimistic(ctx.Repository.Update(t, newId, work, Ref(s), c, ownTx, options.ExpectedVersion), options.ExpectedVersion, t, newId);
                    audit.Write(s, "تعديل", t.Id, t.Name, newId, diffOld, diffNew, source: options.Source, reason: options.Reason, conn: c, tx: ownTx);
                }
                ownTx.Commit();
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex) { ownTx.Rollback(); throw RecordRepository.Translate(ex); }
            catch { ownTx.Rollback(); throw; }
        }

        var saved = conn is not null ? ctx.Repository.Get(t, newId, conn)! : ctx.Repository.Get(t, newId)!;
        // relation fields that changed on this write (for the RelationChange rule trigger)
        var changedRelations = t.Fields.Where(f => f.Type == FieldType.Relation && changed.Contains(f.Name)).Select(f => f.Name).ToList();
        return new AtomicSaveResult(newId, isNew, saved, old, outcome, options, changedRelations);
    }

    /// <summary>Result of an atomic save core. Side effects run by the caller after commit.</summary>
    public sealed record AtomicSaveResult(long Id, bool Created, Dictionary<string, object?> Saved, Dictionary<string, object?>? Old, RuleOutcome Before, SaveOptions Options, List<string> ChangedRelations);

    private static Dictionary<string, object?> AuditView(TableDef t, IDictionary<string, object?> values) =>
        t.Fields.Where(f => FieldTypeInfo.HasColumn(f.Type) && values.ContainsKey(f.Name))
            .ToDictionary(f => f.Name, f => f.Type == FieldType.Secret && !Values.IsEmpty(values[f.Name]) ? (object?)Mask : values[f.Name]);

    public DeleteImpact AnalyzeDelete(TableDef t, long id)
    {
        var impact = new DeleteImpact();
        foreach (var (child, field, count) in ctx.Repository.References(id, t))
        {
            var rel = ctx.Design.Relations.FirstOrDefault(r => r.ForeignKeyFieldId == field.Id);
            var action = rel?.OnDelete ?? ReferentialAction.Restrict;
            var text = $"{count} سجل في «{child}» عبر الحقل «{field}»";
            (action switch { ReferentialAction.Cascade => impact.Cascades, ReferentialAction.SetNull => impact.Nullified, _ => impact.Blocking }).Add(text);
        }
        return impact;
    }

    public void Delete(UserSession s, TableDef t, long id, string? reason = null, string source = "واجهة المستخدم")
    {
        s.DemandSystem(ctx.Info.SystemId);
        var core = DeleteAtomic(s, t, id, reason, source, null, null);
        RecordChanged?.Invoke(new RecordEvent(RecordEventKind.Deleted, t, id, core.Old, null, s, source));
        // AfterDelete rules fire post-commit (notifications / actions only).
        var afterDel = rules.Evaluate(t, core.Old, RuleTrigger.AfterDelete, s);
        foreach (var (title, body) in core.BeforeRules.Notifications.Concat(afterDel.Notifications))
            notifications.Send(Notifications.NotificationCategories.Rule, title, body, tableId: t.Id, recordId: id);
        var delActions = core.BeforeRules.Actions.Concat(afterDel.Actions).Where(a => a.Count > 0).ToList();
        if (delActions.Count > 0) RuleActionsRequested?.Invoke(new RuleActionsEvent(t, id, core.Old, delActions, s));
    }

    /// <summary>Transactional core of a delete: guards, referential check, DB delete + audit. Joins a caller transaction when conn/tx are supplied.</summary>
    internal DeleteResult DeleteAtomic(UserSession s, TableDef t, long id, string? reason, string source, SqliteConnection? conn, SqliteTransaction? tx)
    {
        s.Demand(t.Id, TablePermission.Delete, t.ToString());
        var old = conn is not null ? ctx.Repository.Get(t, id, conn) : Get(s, t, id, present: false);
        if (old is null) throw new HudHudException(ErrorCategory.NotFound, "السجل غير موجود أو ليست لديك صلاحية الوصول إليه.");
        foreach (var guard in Guards) guard.BeforeDelete(s, t, id, old);
        // BeforeDelete rules may refuse the delete (BlockSave effect) and may schedule notifications.
        var beforeDel = rules.Evaluate(t, old, RuleTrigger.BeforeDelete, s);
        if (beforeDel.BlockSaveMessages.Count > 0)
            throw new HudHudException(ErrorCategory.Conflict, "لا يمكن الحذف وفق قواعد النظام:\n" + string.Join("\n", beforeDel.BlockSaveMessages));
        var impact = AnalyzeDelete(t, id);
        if (!impact.CanDelete) throw new HudHudException(ErrorCategory.Conflict, "لا يمكن حذف السجل لوجود سجلات مرتبطة به:\n" + string.Join("\n", impact.Blocking) + "\nيمكنك أرشفته بدلاً من حذفه.");
        if (conn is not null)
        {
            ctx.Repository.Delete(t, id, conn, tx);
            audit.Write(s, "حذف", t.Id, t.Name, id, oldValues: AuditView(t, old), source: source, reason: reason, conn: conn, tx: tx);
        }
        else
        {
            using var c = ctx.Db.Open();
            using var ownTx = c.BeginTransaction();
            try
            {
                ctx.Repository.Delete(t, id, c, ownTx);
                audit.Write(s, "حذف", t.Id, t.Name, id, oldValues: AuditView(t, old), source: source, reason: reason, conn: c, tx: ownTx);
                ownTx.Commit();
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex) { ownTx.Rollback(); throw RecordRepository.Translate(ex); }
        }
        return new DeleteResult(old, beforeDel);
    }

    public sealed record DeleteResult(Dictionary<string, object?> Old, RuleOutcome BeforeRules);

    public void SetArchived(UserSession s, TableDef t, long id, bool archived, string source = "واجهة المستخدم")
    {
        s.DemandSystem(ctx.Info.SystemId);
        var core = ArchiveAtomic(s, t, id, archived, source, null, null);
        RecordChanged?.Invoke(new RecordEvent(archived ? RecordEventKind.Archived : RecordEventKind.Restored, t, id, core.Old, core.New, s, source));
        // StatusChange rules fire post-commit on archive/restore transitions.
        var status = rules.Evaluate(t, core.New, RuleTrigger.StatusChange, s);
        foreach (var (title, body) in status.Notifications)
            notifications.Send(Notifications.NotificationCategories.Rule, title, body, tableId: t.Id, recordId: id);
        var scActions = status.Actions.Where(a => a.Count > 0).ToList();
        if (scActions.Count > 0) RuleActionsRequested?.Invoke(new RuleActionsEvent(t, id, core.New, scActions, s));
    }

    /// <summary>Transactional core of an archive/restore: guard, DB update + audit. Joins a caller transaction when conn/tx are supplied.</summary>
    internal ArchiveResult ArchiveAtomic(UserSession s, TableDef t, long id, bool archived, string source, SqliteConnection? conn, SqliteTransaction? tx)
    {
        s.Demand(t.Id, archived ? TablePermission.Archive : TablePermission.Restore, t.ToString());
        var old = conn is not null ? ctx.Repository.Get(t, id, conn) : Get(s, t, id, present: false);
        if (old is null) throw new HudHudException(ErrorCategory.NotFound, "السجل غير موجود.");
        foreach (var guard in Guards) guard.BeforeArchive(s, t, id, archived);
        if (conn is not null)
        {
            ctx.Repository.Update(t, id, new Dictionary<string, object?> { [SystemColumns.Archived] = archived }, Ref(s), conn, tx);
            audit.Write(s, archived ? "أرشفة" : "استعادة من الأرشيف", t.Id, t.Name, id, source: source, conn: conn, tx: tx);
        }
        else
        {
            using var c = ctx.Db.Open();
            using var ownTx = c.BeginTransaction();
            ctx.Repository.Update(t, id, new Dictionary<string, object?> { [SystemColumns.Archived] = archived }, Ref(s), c, ownTx);
            audit.Write(s, archived ? "أرشفة" : "استعادة من الأرشيف", t.Id, t.Name, id, source: source, conn: c, tx: ownTx);
            ownTx.Commit();
        }
        var newRow = conn is not null ? ctx.Repository.Get(t, id, conn)! : ctx.Repository.Get(t, id)!;
        return new ArchiveResult(old, newRow);
    }

    public sealed record ArchiveResult(Dictionary<string, object?> Old, Dictionary<string, object?> New);

    public long Duplicate(UserSession s, TableDef t, long id)
    {
        var src = Get(s, t, id, present: false) ?? throw new HudHudException(ErrorCategory.NotFound, "السجل غير موجود.");
        var copy = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in t.Fields.Where(f => FieldTypeInfo.HasColumn(f.Type) && !f.Unique && f.Type is not (FieldType.AutoNumber or FieldType.Calculated or FieldType.Secret)))
            if (src.TryGetValue(f.Name, out var v)) copy[f.Name] = v;
        return Save(s, t, null, copy, new SaveOptions { Source = "تكرار سجل" }).Id;
    }

    /// <summary>Atomically updates a field on many records in ONE transaction: either all succeed or none do.
    /// Runs full validation/rules per record inside the transaction (no partial bulk update on failure).</summary>
    public int BulkUpdate(UserSession s, TableDef t, IEnumerable<long> ids, string fieldId, object? value)
    {
        var f = t.Field(fieldId) ?? throw new HudHudException(ErrorCategory.NotFound, "الحقل غير موجود.");
        if (s.FieldAccessFor(t.Id, f.Id) != FieldAccess.Edit) throw s.Deny($"ليست لديك صلاحية تعديل الحقل «{f}».");
        var idList = ids.Distinct().ToList();
        if (idList.Count == 0) return 0;
        s.Demand(t.Id, TablePermission.Edit, t.ToString());
        var count = 0;
        Transactions!.Run(s, "تحديث جماعي", scope =>
        {
            foreach (var id in idList) { scope.Update(t, id, new Dictionary<string, object?> { [f.Name] = value }, new SaveOptions { Source = "تحديث جماعي" }); count++; }
        });
        return count;
    }

    /// <summary>Atomically creates many records in ONE transaction: either all are inserted or none (no partial bulk insert).</summary>
    public List<long> BulkSave(UserSession s, TableDef t, IEnumerable<IDictionary<string, object?>> rows)
    {
        s.Demand(t.Id, TablePermission.Add, t.ToString());
        var rowList = rows.ToList();
        if (rowList.Count == 0) return [];
        var ids = new List<long>();
        Transactions!.Run(s, "إدخال جماعي", scope =>
        {
            foreach (var row in rowList) ids.Add(scope.Save(t, row, new SaveOptions { Source = "إدخال جماعي" }));
        });
        return ids;
    }

    public long? CreateDraft(UserSession s, string? formId, TableDef t, long? recordId, IDictionary<string, object?> values)
    {
        if (!s.Can(t.Id, TablePermission.Add) && !s.Can(t.Id, TablePermission.Edit))
            throw s.Deny($"ليست لديك صلاحية حفظ مسودات في جدول «{t}».");
        using var c = ctx.Db.Open();
        return Dapper.SqlMapper.ExecuteScalar<long>(c, "INSERT INTO _hh_drafts(user_id, form_id, table_id, record_id, json, saved_at) VALUES (@u, @f, @t, @r, @j, @a); SELECT last_insert_rowid();",
            new { u = s.User.Id, f = formId, t = t.Id, r = recordId, j = Json.Serialize(values, false), a = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") });
    }

    public List<(long Id, string SavedAt, Dictionary<string, object?> Values)> Drafts(UserSession s, string tableId)
    {
        using var c = ctx.Db.Open();
        return Dapper.SqlMapper.Query<(long, string, string)>(c, "SELECT id, saved_at, json FROM _hh_drafts WHERE user_id = @u AND table_id = @t ORDER BY id DESC", new { u = s.User.Id, t = tableId })
            .Select(x => (x.Item1, x.Item2, Json.Deserialize<Dictionary<string, object?>>(x.Item3))).ToList();
    }

    public void DeleteDraft(UserSession s, long draftId)
    {
        using var c = ctx.Db.Open();
        Dapper.SqlMapper.Execute(c, "DELETE FROM _hh_drafts WHERE id = @id AND user_id = @u", new { id = draftId, u = s.User.Id });
    }

    /// <summary>Optimistic-concurrency guard: when an expected version was supplied and the update matched 0 rows,
    /// the record was modified by another writer since the caller loaded it → raise a conflict.</summary>
    private static void CheckOptimistic(int affected, long? expected, TableDef t, long id)
    {
        if (expected is not null && affected == 0)
            throw new HudHudException(ErrorCategory.Conflict,
                $"تعارض في التعديل: نُشرت تغييرات على السجل «{t}» رقم {id} بعد تحميلك له (الالتزامن المتفائل). جدّد البيانات وحاول مرة أخرى.");
    }
}

internal static class LoggerExtensions
{
    public static void LogWarningSafe(this Microsoft.Extensions.Logging.ILogger logger, string message) =>
        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, "{Message}", message);
}
