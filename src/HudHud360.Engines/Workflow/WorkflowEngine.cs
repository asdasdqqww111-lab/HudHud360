using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Files;
using HudHud360.Engines.Records;
using HudHud360.Engines.Rules;
using HudHud360.Engines.Tasks;
using HudHud360.Security;

namespace HudHud360.Engines.Workflow;

public sealed class WorkflowRun
{
    public long Id { get; set; }
    public string WorkflowId { get; set; } = "";
    public string? WorkflowName { get; set; }
    public string? Trigger { get; set; }
    public string? TableId { get; set; }
    public long? RecordId { get; set; }
    public string Status { get; set; } = "";
    public string? CurrentStepId { get; set; }
    public string? ResumeAt { get; set; }
    public int Attempts { get; set; }
    public string? DedupKey { get; set; }
    public string StartedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public string? FinishedAt { get; set; }
    public string? Error { get; set; }
    public string Log { get; set; } = "[]";
    public string? Context { get; set; }
    public List<WorkflowLogEntry> Entries => Json.Deserialize<List<WorkflowLogEntry>>(Log);
    public string StatusText => Enum.TryParse<WorkflowRunStatus>(Status, out var st) ? WorkflowEngine.StatusName(st) : Status;
}

public sealed record WorkflowLogEntry(string At, string Step, bool Success, string Message);

/// <summary>
/// Event/schedule driven automation. Runs are persisted (status, current step, log) so they survive restarts
/// and can be paused, resumed, retried and inspected ("أين توقفت ولماذا").
/// </summary>
public sealed class WorkflowEngine
{
    private readonly SystemServices _sys;
    private static readonly AsyncLocal<int> Depth = new();
    private const int MaxDepth = 5;
    private const string Select = "SELECT id AS Id, workflow_id AS WorkflowId, workflow_name AS WorkflowName, trigger AS Trigger, table_id AS TableId, record_id AS RecordId, status AS Status, current_step_id AS CurrentStepId, resume_at AS ResumeAt, attempts AS Attempts, dedup_key AS DedupKey, started_at AS StartedAt, updated_at AS UpdatedAt, finished_at AS FinishedAt, error AS Error, log AS Log, context AS Context FROM _hh_workflow_runs";

    public WorkflowEngine(SystemServices sys)
    {
        _sys = sys;
        sys.Records.RecordChanged += OnRecordChanged;
        sys.Tasks.TaskFinished += OnTaskFinished;
        sys.Attachments.Added += OnAttachmentAdded;
    }

    public static string StatusName(WorkflowRunStatus s) => s switch
    {
        WorkflowRunStatus.Running => "قيد التنفيذ", WorkflowRunStatus.Waiting => "بالانتظار", WorkflowRunStatus.Completed => "مكتمل",
        WorkflowRunStatus.Failed => "فشل", WorkflowRunStatus.Paused => "موقوف مؤقتاً", WorkflowRunStatus.Cancelled => "ملغى", _ => s.ToString()
    };

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", global::System.Globalization.CultureInfo.InvariantCulture);
    private IEnumerable<WorkflowDef> Active => _sys.Context.Design.Workflows.Where(w => w.Enabled);

    // ---------------------------------------------------------------- triggers

    private void OnRecordChanged(RecordEvent e)
    {
        foreach (var wf in Active.Where(w => w.Trigger.TableId == e.Table.Id))
        {
            var tr = wf.Trigger;
            bool fire = tr.Type switch
            {
                WorkflowTriggerType.RecordCreated => e.Kind == RecordEventKind.Created,
                WorkflowTriggerType.RecordUpdated => e.Kind == RecordEventKind.Updated,
                WorkflowTriggerType.RecordDeleted => e.Kind == RecordEventKind.Deleted,
                WorkflowTriggerType.StatusChanged => e.Kind is RecordEventKind.Updated or RecordEventKind.Created && StatusChanged(e, tr),
                WorkflowTriggerType.ConditionMet => e.Kind is RecordEventKind.Created or RecordEventKind.Updated && ConditionBecameTrue(e, tr),
                _ => false
            };
            if (!fire) continue;
            if (tr.Type is not WorkflowTriggerType.ConditionMet && tr.Condition is not null && e.New is not null
                && !SafeCondition(tr.Condition, e.Table, e.New, e.Session)) continue;
            Start(wf, tr.Type.ToString(), e.Table, e.Id, e.New ?? e.Old, e.Session);
        }
    }

    private static bool StatusChanged(RecordEvent e, WorkflowTrigger tr)
    {
        var f = e.Table.Field(tr.FieldId ?? "");
        if (f is null || e.New is null) return false;
        e.New.TryGetValue(f.Name, out var nv);
        object? ov = null; e.Old?.TryGetValue(f.Name, out ov);
        if (Values.Equals(ov, nv) && e.Old is not null) return false;
        return string.IsNullOrWhiteSpace(tr.Value) || Values.Equals(nv, tr.Value);
    }

    private bool ConditionBecameTrue(RecordEvent e, WorkflowTrigger tr)
    {
        if (tr.Condition is null || e.New is null) return false;
        var now = SafeCondition(tr.Condition, e.Table, e.New, e.Session);
        var before = e.Old is not null && SafeCondition(tr.Condition, e.Table, e.Old, e.Session);
        return now && !before;
    }

    private bool SafeCondition(ConditionNode c, TableDef t, IReadOnlyDictionary<string, object?> values, UserSession s)
    {
        try { return ConditionEvaluator.Evaluate(c, RulesEngine.Scope(t, values.ToDictionary(), s)); }
        catch (HudHudException ex) { _sys.Context.Logger.LogErrorSafe(ex, "Workflow trigger condition failed"); return false; }
    }

    private void OnTaskFinished(TaskItem task, TaskOutcome outcome)
    {
        if (task.WorkflowRunId is { } runId) ResumeApproval(runId, outcome);
        var table = _sys.Context.Design.Table(task.TableId);
        foreach (var wf in Active.Where(w => (w.Trigger.Type == WorkflowTriggerType.TaskCompleted || (w.Trigger.Type == WorkflowTriggerType.Approved && outcome == TaskOutcome.Approved))
                                             && (w.Trigger.TableId is null || w.Trigger.TableId == task.TableId)))
            Start(wf, wf.Trigger.Type.ToString(), table, task.RecordId, null, UserSession.SystemAutomation());
    }

    private void OnAttachmentAdded(AttachmentInfo a)
    {
        var table = _sys.Context.Design.Table(a.TableId);
        foreach (var wf in Active.Where(w => w.Trigger.Type == WorkflowTriggerType.AttachmentAdded && (w.Trigger.TableId is null || w.Trigger.TableId == a.TableId)))
            Start(wf, "AttachmentAdded", table, a.RecordId, null, UserSession.SystemAutomation());
    }

    /// <summary>Synchronous entry point for event/scheduler callers that have no async context (see <see cref="RunSync{T}"/>).</summary>
    public long? StartManual(WorkflowDef wf, TableDef? table, long? recordId, UserSession s) =>
        _sys.Engine.Invoke("workflows",s,()=>RunSync(()=>StartManualCoreAsync(wf,table,recordId,s)));

    /// <summary>Async entry point used by action/block execution so no thread ever blocks on a workflow (HH-008).</summary>
    public Task<long?> StartManualAsync(WorkflowDef wf, TableDef? table, long? recordId, UserSession s) =>
        _sys.Engine.InvokeAsync("workflows",s,()=>StartManualCoreAsync(wf,table,recordId,s),r=>r is not null);

    private async Task<long?> StartManualCoreAsync(WorkflowDef wf, TableDef? table, long? recordId, UserSession s)
    {
        s.DemandAction(global::HudHud360.Security.UserSession.ActionKeys.Workflow(wf.Id), "سير العمل " + wf.Name);
        if (table is not null) s.Demand(table.Id, Domain.Security.TablePermission.View, table.ToString());
        return await StartAsync(wf, "Manual", table, recordId, null, s).ConfigureAwait(false);
    }

    /// <summary>
    /// Legacy synchronous bridge: record-change events fire inside a save and the scheduler tick has no
    /// SynchronizationContext to await on. The async core is marshalled to the thread pool (Task.Run) where
    /// every await uses ConfigureAwait(false), so capturing is impossible and no deadlock can occur —
    /// unlike blocking the caller thread on the async work directly. New async callers use the *Async APIs.
    /// </summary>
    private static T RunSync<T>(Func<Task<T>> work) => Task.Run(work).GetAwaiter().GetResult();
    private static void RunSync(Func<Task> work) => Task.Run(work).GetAwaiter().GetResult();

    // ---------------------------------------------------------------- execution

    /// <summary>Synchronous facade for trigger/scheduler callers (see <see cref="RunSync{T}"/>); the run itself executes in <see cref="StartAsync"/>.</summary>
    private long? Start(WorkflowDef wf, string trigger, TableDef? table, long? recordId, IReadOnlyDictionary<string, object?>? values, UserSession s, string? marker = null) =>
        RunSync(() => StartAsync(wf, trigger, table, recordId, values, s, marker));

    private async Task<long?> StartAsync(WorkflowDef wf, string trigger, TableDef? table, long? recordId, IReadOnlyDictionary<string, object?>? values, UserSession s, string? marker = null)
    {
        if (!wf.Enabled) return null;
        if (Depth.Value >= MaxDepth)
        {
            _sys.Notifications.Send(Notifications.NotificationCategories.Automation, "تم إيقاف سلسلة أتمتة متكررة", $"سير العمل «{wf.Name}» تجاوز حد التداخل ({MaxDepth}) لمنع حلقة لا نهائية.", important: true);
            return null;
        }
        var dedup = $"{wf.Id}:{trigger}:{table?.Id}:{recordId}";
        using (var c = _sys.Context.Db.Open())
        {
            using var claim = c.BeginTransaction(deferred: false);
            if (marker != null && c.ExecuteScalar<long>("SELECT COUNT(*) FROM _hh_workflow_runs WHERE context=@marker", new { marker }, claim) != 0) return null;
            if (wf.PreventDuplicateSeconds > 0 && trigger != "Manual")
            {
                var since = DateTime.Now.AddSeconds(-wf.PreventDuplicateSeconds).ToString("yyyy-MM-dd HH:mm:ss", global::System.Globalization.CultureInfo.InvariantCulture);
                if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM _hh_workflow_runs WHERE dedup_key = @d AND started_at >= @since", new { d = dedup, since }, claim) > 0) return null;
            }
            var first = wf.Steps.FirstOrDefault()?.Id;
            var id = c.ExecuteScalar<long>("INSERT INTO _hh_workflow_runs(workflow_id, workflow_name, trigger, table_id, record_id, status, current_step_id, dedup_key, started_at, updated_at, context) VALUES (@w, @n, @t, @tid, @rid, @st, @cs, @d, @a, @a, @ctx); SELECT last_insert_rowid();",
                new { w = wf.Id, n = wf.Name, t = trigger, tid = table?.Id, rid = recordId, st = WorkflowRunStatus.Running.ToString(), cs = first, d = dedup, a = Now(), ctx = marker ?? Json.Serialize(new { user = s.User.Id }, false) }, claim);
            claim.Commit();
            AppendLog(c, id, "بدء", true, $"بدأ التشغيل بواسطة المحفز: {trigger}");
            Depth.Value++;
            try { await ContinueCoreAsync(id, s).ConfigureAwait(false); }
            finally { Depth.Value--; }
            return id;
        }
    }

    /// <summary>Runs a workflow from its current step until it completes, waits, pauses or fails (synchronous facade, see <see cref="RunSync{T}"/>).</summary>
    public void Continue(long runId) => RunSync(() => ContinueCoreAsync(runId, null));

    /// <summary>Async continuation used by async callers (HH-008).</summary>
    public Task ContinueAsync(long runId, UserSession? session = null) => ContinueCoreAsync(runId, session);

    private async Task ContinueCoreAsync(long runId, UserSession? initiatingSession)
    {
        var run = GetRun(runId) ?? throw new HudHudException(ErrorCategory.NotFound, "تشغيل سير العمل غير موجود.");
        var wf = _sys.Context.Design.Workflow(run.WorkflowId);
        using var c = _sys.Context.Db.Open();
        if (wf is null) { Finish(c, runId, WorkflowRunStatus.Failed, "سير العمل لم يعد موجوداً في التصميم."); return; }
        var session = UserSession.SystemAutomation();
        bool usesOperations = wf.Steps.Any(step => step.Actions.Any(a => a.Type == ActionType.RunComplexOperation));
        var variables = new Dictionary<string,object?>(StringComparer.OrdinalIgnoreCase);
        if (usesOperations)
        {
            // Never promote a manual/record-driven operation to the scheduler account on resume.
            if (initiatingSession != null) session = initiatingSession;
            else if (run.Context is { } context && context.StartsWith('{'))
            {
                var uid = Json.Deserialize<Dictionary<string,string>>(context).GetValueOrDefault("user");
                if (uid != "system")
                {
                    var user = uid is null ? null : _sys.Users.FindUser(uid);
                    if (user == null || user.Id != uid || !user.IsActive) { Finish(c,runId,WorkflowRunStatus.Failed,"لم تعد جلسة مشغّل العملية متاحة."); return; }
                    session = new UserSession(user, _sys.Users.Roles().Where(r=>!r.Disabled && user.RoleIds.Contains(r.Id)).ToList());
                }
            }
            else if (run.Trigger is not ("Schedule" or "DateReached")) { Finish(c,runId,WorkflowRunStatus.Failed,"تعذر تحديد مشغّل العملية."); return; }
        }
        var table = _sys.Context.Design.Table(run.TableId);
        var stepId = run.CurrentStepId;
        var guard = 0;
        SetStatus(c, runId, WorkflowRunStatus.Running, stepId, null);
        while (stepId is not null)
        {
            if (++guard > 500) { Finish(c, runId, WorkflowRunStatus.Failed, "تجاوز عدد الخطوات المسموح (حلقة في سير العمل)."); return; }
            var step = wf.Steps.FirstOrDefault(x => x.Id == stepId);
            if (step is null) { Finish(c, runId, WorkflowRunStatus.Failed, "خطوة غير موجودة في التصميم."); return; }
            string? next = WorkflowRoutes.Resolve(wf,step);
            try
            {
                Dictionary<string,object?> record = new(StringComparer.OrdinalIgnoreCase);
                if (table != null && run.RecordId is { } rid)
                {
                    record = usesOperations ? _sys.Records.Get(session, table, rid) ?? throw new PermissionDeniedException("تعذّر الوصول إلى سجل العملية.")
                        : _sys.Context.Repository.Get(table, rid) ?? [];
                }
                switch (step.Type)
                {
                    case WorkflowStepType.End:
                        AppendLog(c, runId, step.Name, true, "نهاية سير العمل");
                        next = null; break;
                    case WorkflowStepType.Condition:
                        var ok = table is null || ConditionEvaluator.Evaluate(step.Condition, RulesEngine.Scope(table, record, session));
                        AppendLog(c, runId, step.Name, true, ok ? "الشرط متحقق" : "الشرط غير متحقق");
                        next = WorkflowRoutes.Resolve(wf,step,ok);
                        break;
                    case WorkflowStepType.Delay:
                        var minutes = (int.TryParse(step.P("Minutes"), out var m) ? m : 0) + (int.TryParse(step.P("Hours"), out var h) ? h * 60 : 0) + (int.TryParse(step.P("Days"), out var d) ? d * 1440 : 0);
                        var resume = DateTime.Now.AddMinutes(Math.Max(1, minutes));
                        AppendLog(c, runId, step.Name, true, $"انتظار حتى {resume:yyyy-MM-dd HH:mm}");
                        SetStatus(c, runId, WorkflowRunStatus.Waiting, next, resume.ToString("yyyy-MM-dd HH:mm:ss", global::System.Globalization.CultureInfo.InvariantCulture));
                        return;
                    case WorkflowStepType.Approval:
                        var roles = (step.P("Roles") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                        var usersP = (step.P("Users") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                        var levels = roles.Select(r => new ApprovalLevel { Title = $"اعتماد {r}", RoleId = _sys.Users.FindRole(r)?.Id })
                            .Concat(usersP.Select(u => new ApprovalLevel { Title = $"اعتماد {u}", UserId = _sys.Users.FindUser(u)?.Id }))
                            .Where(l => l.RoleId is not null || l.UserId is not null).ToList();
                        if (levels.Count == 0) throw new HudHudException(ErrorCategory.Validation, "خطوة الاعتماد بلا معتمدين صالحين (أدوار أو مستخدمين).");
                        var title = table is null ? step.P("Title") ?? step.Name : RulesEngine.Interpolate(step.P("Title") ?? step.Name, table, record, session);
                        var task = new TaskItem { Title = title, Description = step.P("Description"), TableId = table?.Id, RecordId = run.RecordId, WorkflowRunId = runId,
                            DueAt = int.TryParse(step.P("DueDays"), out var dd) ? DateTime.Now.AddDays(dd).ToString("yyyy-MM-dd HH:mm:ss", global::System.Globalization.CultureInfo.InvariantCulture) : null };
                        var created = _sys.Tasks.Create(session, task, levels);
                        AppendLog(c, runId, step.Name, true, $"بانتظار الاعتماد (مهمة رقم {created.Id}، {levels.Count} مستوى)");
                        SetStatus(c, runId, WorkflowRunStatus.Waiting, step.Id, null);
                        return;
                    case WorkflowStepType.CreateTask:
                        var t2 = new TaskItem
                        {
                            Title = table is null ? step.P("Title") ?? step.Name : RulesEngine.Interpolate(step.P("Title") ?? step.Name, table, record, session),
                            Description = step.P("Description"), Priority = step.P("Priority"), TableId = table?.Id, RecordId = run.RecordId,
                            AssigneeUserId = step.P("UserName") is { } un ? _sys.Users.FindUser(un)?.Id : null,
                            AssigneeRoleId = step.P("RoleName") is { } rn ? _sys.Users.FindRole(rn)?.Id : null,
                            DueAt = int.TryParse(step.P("DueDays"), out var d2) ? DateTime.Now.AddDays(d2).ToString("yyyy-MM-dd HH:mm:ss", global::System.Globalization.CultureInfo.InvariantCulture) : null
                        };
                        AppendLog(c, runId, step.Name, true, $"تم إنشاء مهمة رقم {_sys.Tasks.Create(session, t2).Id}");
                        break;
                    case WorkflowStepType.Notify:
                        var nt = table is null ? step.P("Title") ?? step.Name : RulesEngine.Interpolate(step.P("Title") ?? step.Name, table, record, session);
                        var nb = table is null ? step.P("Body") : RulesEngine.Interpolate(step.P("Body") ?? "", table, record, session);
                        string? uid = step.P("UserName") is { } nun ? _sys.Users.FindUser(nun)?.Id : null;
                        _sys.Notifications.Send(step.P("Category") ?? Notifications.NotificationCategories.Automation, nt, nb, uid, step.P("Important") == "true", table?.Id, run.RecordId);
                        AppendLog(c, runId, step.Name, true, $"تم إرسال إشعار: {nt}");
                        break;
                    case WorkflowStepType.SetField:
                        if (table is null || run.RecordId is null) throw new HudHudException(ErrorCategory.Validation, "لا يوجد سجل لتحديثه.");
                        var field = step.P("Field") ?? throw new HudHudException(ErrorCategory.Validation, "حدد الحقل.");
                        var raw = step.P("Value");
                        var value = raw is not null && raw.StartsWith('=') ? ExpressionEvaluator.Evaluate(raw[1..], RulesEngine.Scope(table, record, session)) : raw;
                        _sys.Records.Save(session, table, run.RecordId.Value, new Dictionary<string, object?> { [field] = value }, new SaveOptions { Source = $"سير العمل: {wf.Name}" });
                        AppendLog(c, runId, step.Name, true, $"تم تعيين {table.Field(field)?.ToString() ?? field} = {Values.Text(value)}");
                        break;
                    case WorkflowStepType.Action:
                        var ar = await _sys.Actions.ExecuteAsync(step.Actions, new ActionContext { Session = session, Table = table, RecordId = run.RecordId, Record = record, Variables = usesOperations ? variables : new(StringComparer.OrdinalIgnoreCase), Source = $"سير العمل: {wf.Name}", Depth = Depth.Value })
                            .ConfigureAwait(false);
                        foreach (var l in ar.Log) AppendLog(c, runId, $"{step.Name} › {l.Step}", l.Success, l.Message);
                        if (!ar.Success) throw new HudHudException(ErrorCategory.Unexpected, ar.Error ?? "فشل أحد الإجراءات");
                        break;
                }
            }
            catch (HudHudException ex)
            {
                var attempts = GetRun(runId)!.Attempts + 1;
                c.Execute("UPDATE _hh_workflow_runs SET attempts = @a WHERE id = @id", new { a = attempts, id = runId });
                AppendLog(c, runId, step.Name, false, ex.UserMessage);
                if (attempts <= step.RetryCount)
                {
                    SetStatus(c, runId, WorkflowRunStatus.Waiting, step.Id, DateTime.Now.AddMinutes(1).ToString("yyyy-MM-dd HH:mm:ss", global::System.Globalization.CultureInfo.InvariantCulture));
                    AppendLog(c, runId, step.Name, true, $"ستتم إعادة المحاولة ({attempts}/{step.RetryCount}) بعد دقيقة");
                    return;
                }
                Finish(c, runId, WorkflowRunStatus.Failed, $"توقف عند الخطوة «{step.Name}»: {ex.UserMessage}");
                _sys.Notifications.Send(Notifications.NotificationCategories.Automation, $"فشل سير العمل «{wf.Name}»", $"الخطوة «{step.Name}»: {ex.UserMessage}", important: true, tableId: table?.Id, recordId: run.RecordId);
                return;
            }
            stepId = next;
            c.Execute("UPDATE _hh_workflow_runs SET current_step_id = @s, updated_at = @a WHERE id = @id", new { s = stepId, a = Now(), id = runId });
        }
        Finish(c, runId, WorkflowRunStatus.Completed, null);
        FireWorkflowEvent(runId, WorkflowRunStatus.Completed);
    }

    /// <summary>Fires WorkflowEvent rules for a run that reached a terminal state (completed/failed/cancelled).</summary>
    private void FireWorkflowEvent(long runId, WorkflowRunStatus status)
    {
        var run = GetRun(runId);
        if (run is null) return;
        var table = _sys.Context.Design.Table(run.TableId ?? "");
        if (table is null) return;
        var record = run.RecordId is { } rid ? _sys.Records.Get(UserSession.SystemAutomation(), table, rid) : null;
        var values = record ?? new Dictionary<string, object?>();
        var outcome = _sys.Rules.Evaluate(table, values, RuleTrigger.WorkflowEvent, UserSession.SystemAutomation());
        foreach (var (title, body) in outcome.Notifications)
            _sys.Notifications.Send(Notifications.NotificationCategories.Automation, title, body, tableId: run.TableId, recordId: run.RecordId);
    }


    private void ResumeApproval(long runId, TaskOutcome outcome)
    {
        var run = GetRun(runId);
        if (run is null || run.Status != WorkflowRunStatus.Waiting.ToString()) return;
        var wf = _sys.Context.Design.Workflow(run.WorkflowId);
        var step = wf?.Steps.FirstOrDefault(s => s.Id == run.CurrentStepId);
        if (wf is null || step is null || step.Type != WorkflowStepType.Approval) return;
        using var c = _sys.Context.Db.Open();
        var approved = outcome == TaskOutcome.Approved;
        AppendLog(c, runId, step.Name, true, approved ? "تم الاعتماد" : outcome == TaskOutcome.Rejected ? "تم الرفض" : "أُرجع للتعديل");
        var next = WorkflowRoutes.Resolve(wf,step,approved);
        if (next is null) { Finish(c, runId, WorkflowRunStatus.Completed, approved ? null : "انتهى بعد الرفض"); return; }
        c.Execute("UPDATE _hh_workflow_runs SET current_step_id = @s WHERE id = @id", new { s = next, id = runId });
        Continue(runId);
    }

    /// <summary>Scheduler tick: resumes delayed runs, fires date/schedule triggers, deadline notifications.</summary>
    public int Tick() => _sys.Engine.Invoke("workflows",null,TickCore);
    private int TickCore()
    {
        var processed = 0;
        List<long> due;
        using (var c = _sys.Context.Db.Open())
            due = c.Query<long>("SELECT id FROM _hh_workflow_runs WHERE status = @w AND resume_at IS NOT NULL AND resume_at <= @now", new { w = WorkflowRunStatus.Waiting.ToString(), now = Now() }).ToList();
        foreach (var id in due) { Continue(id); processed++; }

        foreach (var wf in Active.Where(w => w.Trigger.Type == WorkflowTriggerType.Schedule))
        {
            var key = $"wf_last_schedule_{wf.Id}";
            var last = _sys.Context.GetMeta(key);
            if (last is null || DateTime.Parse(last, global::System.Globalization.CultureInfo.InvariantCulture) <= DateTime.Now.AddMinutes(-Math.Max(1, wf.Trigger.IntervalMinutes)))
            {
                _sys.Context.SetMeta(key, DateTime.Now.ToString("o"));
                Start(wf, "Schedule", _sys.Context.Design.Table(wf.Trigger.TableId), null, null, UserSession.SystemAutomation());
                processed++;
            }
        }
        // Schedule-triggered rules fire on a recurring interval (per-rule dedup via metadata; 1-minute default).
        foreach (var rule in _sys.Context.Design.Rules.Where(r => r.Enabled && r.Triggers.Contains(RuleTrigger.Schedule)))
        {
            var key = $"rule_schedule_{rule.Id}";
            var last = _sys.Context.GetMeta(key);
            if (last is not null && DateTime.Parse(last, global::System.Globalization.CultureInfo.InvariantCulture) > DateTime.Now.AddMinutes(-1)) continue;
            _sys.Context.SetMeta(key, DateTime.Now.ToString("o"));
            var table = _sys.Context.Design.Table(rule.TableId);
            if (table is null) continue;
            var outcome = _sys.Rules.Evaluate(table, new Dictionary<string, object?>(), RuleTrigger.Schedule, UserSession.SystemAutomation(), [rule]);
            foreach (var (title, body) in outcome.Notifications)
                _sys.Notifications.Send(Notifications.NotificationCategories.Automation, title, body, tableId: rule.TableId, recordId: null);
            processed++;
        }
        foreach (var wf in Active.Where(w => w.Trigger.Type == WorkflowTriggerType.DateReached))
        {
            var table = _sys.Context.Design.Table(wf.Trigger.TableId);
            var field = table?.Field(wf.Trigger.FieldId ?? "");
            if (table is null || field is null) continue;
            var threshold = DateTime.Now.AddMinutes(-wf.Trigger.OffsetMinutes);
            var rows = _sys.Context.Repository.Query(new Data.Records.RecordQuery
            {
                Table = table, IncludeLookups = false, Limit = null,
                Filter = ConditionNode.Compare(field.Id, CompareOp.LessOrEqual, field.Type == FieldType.Date ? threshold.ToString("yyyy-MM-dd", global::System.Globalization.CultureInfo.InvariantCulture) : threshold.ToString("yyyy-MM-dd HH:mm:ss", global::System.Globalization.CultureInfo.InvariantCulture))
            }, null).Rows;
            using var c = _sys.Context.Db.Open();
            foreach (var row in rows)
            {
                var rid = Convert.ToInt64(row["id"]);
                var marker = $"{wf.Id}:DateReached:{table.Id}:{rid}:{Values.Text(row.GetValueOrDefault(field.Name))}";
                if (Start(wf, "DateReached", table, rid, row, UserSession.SystemAutomation(), marker) != null) processed++;
            }
        }
        processed += _sys.Tasks.NotifyOverdue();
        return processed;
    }

    // ---------------------------------------------------------------- control & inspection

    public WorkflowRun? GetRun(long id)
    {
        using var c = _sys.Context.Db.Open();
        return c.QueryFirstOrDefault<WorkflowRun>(Select + " WHERE id = @id", new { id });
    }

    public List<WorkflowRun> Runs(string? workflowId = null, int limit = 300)
    {
        using var c = _sys.Context.Db.Open();
        return c.Query<WorkflowRun>(Select + (workflowId is null ? "" : " WHERE workflow_id = @w") + " ORDER BY id DESC LIMIT @l", new { w = workflowId, l = limit }).ToList();
    }

    public void Pause(UserSession s, long id) => Control(s, id, WorkflowRunStatus.Paused, "إيقاف مؤقت", [WorkflowRunStatus.Waiting, WorkflowRunStatus.Running]);
    public void Cancel(UserSession s, long id) => Control(s, id, WorkflowRunStatus.Cancelled, "إلغاء", [WorkflowRunStatus.Waiting, WorkflowRunStatus.Running, WorkflowRunStatus.Paused, WorkflowRunStatus.Failed]);

    public void Resume(UserSession s, long id)
    {
        var run = GetRun(id) ?? throw new HudHudException(ErrorCategory.NotFound, "التشغيل غير موجود.");
        if (run.Status is not (nameof(WorkflowRunStatus.Paused) or nameof(WorkflowRunStatus.Failed)))
            throw new HudHudException(ErrorCategory.Conflict, "يمكن استئناف التشغيلات الموقوفة أو الفاشلة فقط.");
        using (var c = _sys.Context.Db.Open())
        {
            c.Execute("UPDATE _hh_workflow_runs SET attempts = 0, error = NULL, finished_at = NULL WHERE id = @id", new { id });
            AppendLog(c, id, "تحكم", true, $"استئناف بواسطة {s.UserName}");
        }
        _sys.Audit.Write(s, "استئناف سير عمل", newValues: new { run.Id, run.WorkflowName }, source: "الأتمتة");
        Continue(id);
    }

    private void Control(UserSession s, long id, WorkflowRunStatus to, string label, WorkflowRunStatus[] allowedFrom)
    {
        s.Demand(Domain.Security.SystemPermission.Design);
        var run = GetRun(id) ?? throw new HudHudException(ErrorCategory.NotFound, "التشغيل غير موجود.");
        if (!allowedFrom.Select(x => x.ToString()).Contains(run.Status)) throw new HudHudException(ErrorCategory.Conflict, $"لا يمكن {label} تشغيل حالته «{run.StatusText}».");
        using var c = _sys.Context.Db.Open();
        AppendLog(c, id, "تحكم", true, $"{label} بواسطة {s.UserName}");
        if (to == WorkflowRunStatus.Cancelled) Finish(c, id, to, "أُلغي يدوياً");
        else SetStatus(c, id, to, run.CurrentStepId, null);
        _sys.Audit.Write(s, $"{label} سير عمل", newValues: new { run.Id, run.WorkflowName }, source: "الأتمتة");
    }

    /// <summary>Dry run: walks the workflow against a sample record without side effects and reports the path.</summary>
    public List<string> Test(WorkflowDef wf, TableDef? table, IDictionary<string, object?> sample)
    {
        var lines = new List<string>();
        var session = UserSession.SystemAutomation();
        if(wf.Steps.Count==0) return ["⚠ لا توجد خطوات في سير العمل."];
        var ids=wf.Steps.Select(x=>x.Id).ToHashSet();
        if(ids.Count!=wf.Steps.Count || ids.Any(string.IsNullOrWhiteSpace)) return ["⚠ معرّف خطوة فارغ أو مكرر."];
        foreach(var item in wf.Steps)
            foreach(var dest in new[]{item.NextStepId,item.TrueStepId,item.FalseStepId}.OfType<string>())
                if(!ids.Contains(dest)) lines.Add($"⚠ الخطوة «{item.Name}» تشير إلى وجهة مفقودة: {dest}");
        if(lines.Count>0) return lines;
        if(wf.Trigger.TableId is {Length:>0} tid && table?.Id!=tid) return ["⚠ جدول المحفز غير متاح."];
        if(table is not null && wf.Trigger.Condition is not null)
        {
            if(!ConditionEvaluator.Evaluate(wf.Trigger.Condition,RulesEngine.Scope(table,sample,session)))
                return ["⚠ شرط المحفز غير متحقق، لم تُختبر الخطوات. غيّر بيانات العينة."];
            lines.Add("شرط المحفز متحقق");
        }
        var stepId = wf.Steps.FirstOrDefault()?.Id; var guard = 0;
        var visited=new HashSet<string>();
        while (stepId is not null && guard++ < 500)
        {
            if(!visited.Add(stepId)) return [..lines,"⚠ حلقة في مسار العينة عند: "+wf.Steps.First(s=>s.Id==stepId).Name];
            var step = wf.Steps.First(s => s.Id == stepId);
            var next = WorkflowRoutes.Resolve(wf,step);
            switch (step.Type)
            {
                case WorkflowStepType.Condition:
                    var ok = table is null || ConditionEvaluator.Evaluate(step.Condition, RulesEngine.Scope(table, sample, session));
                    lines.Add($"◆ {step.Name}: {(ok ? "صح" : "خطأ")}");
                    next = WorkflowRoutes.Resolve(wf,step,ok);
                    break;
                case WorkflowStepType.End: lines.Add($"■ {step.Name}: نهاية"); next = null; break;
                case WorkflowStepType.Approval: lines.Add($"✋ {step.Name}: ينتظر الاعتماد ثم يتابع حسب القرار"); next = step.TrueStepId ?? next; break;
                case WorkflowStepType.Delay: lines.Add($"⏱ {step.Name}: انتظار"); break;
                default: lines.Add($"▶ {step.Name} ({step.Type})" + (step.Actions.Count > 0 ? $": {string.Join("، ", step.Actions.Select(a => ActionInfo.ArabicNames[a.Type]))}" : "")); break;
            }
            stepId = next;
        }
        if (stepId!=null) lines.Add("⚠ تجاوز المسار 500 خطوة.");
        else if(visited.Count<wf.Steps.Count) lines.Add($"خطوات لم تمر بها العينة: {wf.Steps.Count-visited.Count}. اختبر المسارات الأخرى بعينات مختلفة.");
        lines.Add("انتهى الاختبار دون تنفيذ أي تغيير فعلي.");
        return lines;
    }

    private static void AppendLog(Microsoft.Data.Sqlite.SqliteConnection c, long id, string step, bool ok, string message)
    {
        var log = c.ExecuteScalar<string>("SELECT log FROM _hh_workflow_runs WHERE id = @id", new { id }) ?? "[]";
        var list = Json.Deserialize<List<WorkflowLogEntry>>(log);
        list.Add(new WorkflowLogEntry(Now(), step, ok, message));
        if (list.Count > 500) list.RemoveRange(0, list.Count - 500);
        c.Execute("UPDATE _hh_workflow_runs SET log = @l, updated_at = @a WHERE id = @id", new { l = Json.Serialize(list, false), a = Now(), id });
    }

    private static void SetStatus(Microsoft.Data.Sqlite.SqliteConnection c, long id, WorkflowRunStatus st, string? stepId, string? resumeAt) =>
        c.Execute("UPDATE _hh_workflow_runs SET status = @s, current_step_id = @cs, resume_at = @r, updated_at = @a WHERE id = @id", new { s = st.ToString(), cs = stepId, r = resumeAt, a = Now(), id });

    private static void Finish(Microsoft.Data.Sqlite.SqliteConnection c, long id, WorkflowRunStatus st, string? error)
    {
        c.Execute("UPDATE _hh_workflow_runs SET status = @s, finished_at = @a, updated_at = @a, error = @e, resume_at = NULL WHERE id = @id", new { s = st.ToString(), a = Now(), e = error, id });
        AppendLog(c, id, "انتهاء", st == WorkflowRunStatus.Completed, StatusName(st) + (error is null ? "" : $": {error}"));
    }
}
