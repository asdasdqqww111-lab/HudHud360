using System.Collections.Concurrent;
using System.Diagnostics;
using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Notifications;
using HudHud360.Engines.Records;
using HudHud360.Engines.Transactions;
using HudHud360.Security;
using K = HudHud360.Domain.Logic.OperationKind;

namespace HudHud360.Engines.Operations;

public sealed record OperationFrame(string NodeId, string Name, IReadOnlyDictionary<string, object?> Variables, double DurationMs);
public sealed record OperationResult(Dictionary<string, object?> Outputs, IReadOnlyList<OperationFrame> Trace);

/// <summary>System-local interpreter. The public runtime entry point never accepts an executable definition.</summary>
public sealed partial class ComplexOperationsEngine(SystemServices sys)
{
    private const string Source = "استوديو العمليات المعقدة";
    private readonly ConcurrentDictionary<string, byte> _runningWrites = new();
    private sealed class PreviewRollback : Exception;

    public async Task<OperationResult> RunAsync(UserSession session, string operationId,
        IReadOnlyDictionary<string, object?>? inputs = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        session.Demand(SystemPermission.Run);
        session.DemandAction(UserSession.ActionKeys.Operation(operationId), "العملية المعقدة");
        return await sys.Engine.InvokeAsync("operations",session,()=>ExecuteAsync(session, Published(operationId), inputs, false, null, ct)).ConfigureAwait(false);
    }

    public async Task<OperationResult> PreviewAsync(UserSession session, ComplexOperation operation,
        IReadOnlyDictionary<string, object?>? inputs = null, Func<OperationFrame, CancellationToken, Task>? before = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        session.Demand(SystemPermission.Design);
        return await sys.Engine.InvokeAsync("operations",session,()=>ExecuteAsync(session, operation, inputs, true, before, ct)).ConfigureAwait(false);
    }

    private sealed class RunState(SystemServices services, UserSession session, bool preview,
        Func<OperationFrame, CancellationToken, Task>? before, int maxSteps, int maxRows)
    {
        public SystemServices Sys { get; } = services;
        public UserSession Session { get; } = session;
        public string[] Roles { get; } = session.Roles.Where(r => !r.Disabled).Select(r => r.Name).ToArray();
        public bool Debug { get; } = preview;
        /// <summary>True for preview/debug executions: side-effecting steps (file writes) are skipped.</summary>
        public bool IsTest => Debug;
        public Func<OperationFrame, CancellationToken, Task>? Before { get; } = before;
        public List<OperationFrame> Trace { get; } = [];
        public DebugSnapshots Snapshots { get; } = new();
        public Dictionary<string, object?> Shared { get; } = new(Names);
        public Dictionary<string, List<object?>> Queries { get; } = [];
        public int MaxRows { get; } = maxRows;
        public ValueBudget RetainedData { get; } = new(maxRows);
        public TxScope? Tx { get; set; }
        public int Checkpoint { get; set; }
        private readonly int _version = services.Context.DesignVersion;
        public void Check(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Session.IsRevoked) throw new PermissionDeniedException("انتهت صلاحية الجلسة.");
            if (_version != Sys.Context.DesignVersion) throw new HudHudException(ErrorCategory.Conflict, "تغير التصميم أثناء التنفيذ؛ أعد تحميله.");
        }
        public void Step(CancellationToken ct)
        {
            Check(ct);
            if (Trace.Count >= maxSteps) throw new HudHudException(ErrorCategory.Security, "تجاوز حد خطوات العملية؛ راجع شروط الحلقات.");
        }
    }

    private async Task<OperationResult> ExecuteAsync(UserSession session, ComplexOperation root,
        IReadOnlyDictionary<string, object?>? inputs, bool preview, Func<OperationFrame, CancellationToken, Task>? before, CancellationToken ct)
    {
        var run = new RunState(sys, session, preview, before, root.MaxSteps, root.MaxRows);
        var timer = Stopwatch.StartNew();
        var id = root.OperationId;
        var result = "فشل";
        bool ownsGate = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct,sys.Engine.Shutdown);
        try
        {
            if (root.TimeoutMs is > 0 and <= 600_000) timeout.CancelAfter(root.TimeoutMs);
            var plans = preview ? Compile(root) : PublishedPlans(root);
            var plan = plans[id];
            var args = (Dictionary<string, object?>)new ValueBudget(root.MaxRows).Copy(inputs ?? new Dictionary<string, object?>())!;
            var transactional = plans.Values.Any(p => p.Nodes.Values.Any(n => Writes(n.Kind) || n.Kind == K.Begin));
            foreach (var p in plans.Values)
            {
                var op = p.Definition;
                session.DemandAction(UserSession.ActionKeys.Operation(op.OperationId), op.Name);
                // AllowedRoles restricts runtime invocation; preview is design-time execution already gated by the Design permission in PreviewAsync.
                if (!preview && !Blank(op.AllowedRoles) && !session.Roles.Any(r => !r.Disabled && Parts(op.AllowedRoles).Any(a => Names.Equals(a, r.Name) || a == r.Id)))
                    throw session.Deny("لا يسمح دور المستخدم بتنفيذ هذه العملية.");
                // Outside SQLite's writer lock: denied-session sinks and the visual query service write their own audits.
                foreach (var node in p.Nodes.Values) Authorize(run, node);
            }
            if (transactional)
            {
                if (!(ownsGate = _runningWrites.TryAdd(id, 0))) throw new HudHudException(ErrorCategory.Conflict, "توجد نسخة قيد التنفيذ. انتظر انتهاء المعاملة.");
                foreach (var p in plans.Values)
                    foreach (var n in p.Nodes.Values.Where(n => n.Kind == K.Query))
                    {
                        run.Check(timeout.Token);
                        if (SavedQuery(run, n) is { } query && !run.Queries.ContainsKey(query.Id))
                            run.Queries[query.Id] = (List<object?>)run.RetainedData.Copy(QueryRows(run, query, Math.Min(run.MaxRows, p.Definition.MaxRows)))!;
                    }
            }
            Dictionary<string, object?> outputs = new(Names);
            async Task Body(TxScope? tx)
            {
                run.Tx = tx;
                run.Check(timeout.Token);
                outputs = await new Invocation(run, plan).InvokeAsync(args, timeout.Token).ConfigureAwait(false);
                run.Check(timeout.Token);
                if (tx != null && preview) throw new PreviewRollback();
            }
            if (transactional)
            {
                try { await sys.Transactions.RunAsync(session, Source, tx => Body(tx), timeout.Token).ConfigureAwait(false); }
                catch (PreviewRollback) when (preview) { /* TransactionEngine rolled back the writes and all deferred events. */ }
            }
            else await Body(null).ConfigureAwait(false);
            result = "نجاح";
            return new OperationResult(outputs, run.Trace.AsReadOnly());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { result = "إلغاء"; throw; }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { throw Invalid($"انتهت مهلة العملية «{root.Name}»؛ راجع زمن الانتظار وحدود التنفيذ."); }
        catch (HudHudException) { throw; }
        catch (Exception) { throw new HudHudException(ErrorCategory.Unexpected, "تعذر تنفيذ العملية؛ تحقق من الاتصال المحلي بالبيانات والتصميم."); }
        finally
        {
            if (ownsGate) _runningWrites.TryRemove(id, out _);
            // Never store inputs, expression results, keys, variable snapshots, user-supplied errors or exception messages.
            try
            {
                if (!ownsGate && _runningWrites.ContainsKey(id))
                {
                    // Another invocation may be paused at a breakpoint holding SQLite's writer lock.
                    // Do not wait on a second connection or a synchronous UI caller could never resume it.
                    sys.Context.Logger.LogWarningSafe("رفض تنفيذ متزامن لعملية معقدة.");
                }
                else
                {
                    sys.Audit.Write(session, preview ? "اختبار عملية معقدة" : "تنفيذ عملية معقدة", source: Source, result: result,
                        newValues: new { OperationId = id, root.Version, Steps = run.Trace.Count, DurationMs = timer.ElapsedMilliseconds });
                    if (!preview && result == "فشل")
                        sys.Notifications.Send(NotificationCategories.Error, "فشل تنفيذ عملية معقدة", "راجع شروط التنفيذ والصلاحيات.", userId: session.User.Id);
                }
            }
            catch (Exception) { /* A reporting failure after commit must not cause callers to retry a successful write. */ }
        }
    }
}
