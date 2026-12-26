using Dapper;
using HudHud360.Core.Common;
using HudHud360.Domain.Security;
using HudHud360.Engines.Notifications;
using HudHud360.Engines.System;
using HudHud360.Security;

namespace HudHud360.Engines.Tasks;

public sealed class ApprovalLevel
{
    public string Title { get; set; } = "";
    public string? UserId { get; set; }
    public string? RoleId { get; set; }
}

public sealed class TaskItem
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string Status { get; set; } = "";
    public string? Priority { get; set; }
    public string? AssigneeUserId { get; set; }
    public string? AssigneeRoleId { get; set; }
    public string? DueAt { get; set; }
    public string? TableId { get; set; }
    public long? RecordId { get; set; }
    public string Kind { get; set; } = "task";
    public string? ApprovalLevels { get; set; }
    public int CurrentLevel { get; set; }
    public long? WorkflowRunId { get; set; }
    public string? CreatedBy { get; set; }
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public string? CompletedAt { get; set; }
    public string? Outcome { get; set; }
    public bool IsOverdue => CompletedAt is null && DueAt is not null && string.CompareOrdinal(DueAt, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")) < 0;
    public List<ApprovalLevel> Levels => string.IsNullOrWhiteSpace(ApprovalLevels) ? [] : Json.Deserialize<List<ApprovalLevel>>(ApprovalLevels);
}

public sealed class TaskEvent
{
    public long Id { get; set; }
    public long TaskId { get; set; }
    public string At { get; set; } = "";
    public string? UserName { get; set; }
    public string Kind { get; set; } = "";
    public string? Text { get; set; }
}

public enum TaskOutcome { Completed, Approved, Rejected, Returned, Cancelled }
public enum TaskListFilter { Mine, Pending, Overdue, CreatedByMe, All }

/// <summary>Task and multi-level approval engine, attachable to any record of any table.</summary>
public sealed class TaskService(SystemContext ctx, AuditService audit, NotificationService notifications, Security.UserService users)
{
    public event Action<TaskItem, TaskOutcome>? TaskFinished;

    private const string Select = "SELECT id AS Id, title AS Title, description AS Description, status AS Status, priority AS Priority, assignee_user_id AS AssigneeUserId, assignee_role_id AS AssigneeRoleId, due_at AS DueAt, table_id AS TableId, record_id AS RecordId, kind AS Kind, approval_levels AS ApprovalLevels, current_level AS CurrentLevel, workflow_run_id AS WorkflowRunId, created_by AS CreatedBy, created_at AS CreatedAt, updated_at AS UpdatedAt, completed_at AS CompletedAt, outcome AS Outcome FROM _hh_tasks";
    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    public TaskItem Create(UserSession s, TaskItem t, IEnumerable<ApprovalLevel>? levels = null) =>
        ctx.Invoke("tasks",s,()=>CreateCore(s,t,levels));
    private TaskItem CreateCore(UserSession s, TaskItem t, IEnumerable<ApprovalLevel>? levels)
    {
        if (string.IsNullOrWhiteSpace(t.Title)) throw new HudHudException(ErrorCategory.Validation, "عنوان المهمة مطلوب.");
        var lv = levels?.ToList() ?? [];
        if (lv.Count > 0)
        {
            t.Kind = "approval"; t.ApprovalLevels = Json.Serialize(lv, false); t.CurrentLevel = 0;
            t.AssigneeUserId = lv[0].UserId; t.AssigneeRoleId = lv[0].RoleId;
            t.Status = "بانتظار الاعتماد";
        }
        if (string.IsNullOrWhiteSpace(t.Status)) t.Status = ctx.Design.Tasks.Statuses.FirstOrDefault() ?? "جديدة";
        t.CreatedBy = s.UserName; t.CreatedAt = t.UpdatedAt = Now();
        using var c = ctx.Db.Open();
        t.Id = c.ExecuteScalar<long>("""
            INSERT INTO _hh_tasks(title, description, status, priority, assignee_user_id, assignee_role_id, due_at, table_id, record_id, kind, approval_levels, current_level, workflow_run_id, created_by, created_at, updated_at)
            VALUES (@Title, @Description, @Status, @Priority, @AssigneeUserId, @AssigneeRoleId, @DueAt, @TableId, @RecordId, @Kind, @ApprovalLevels, @CurrentLevel, @WorkflowRunId, @CreatedBy, @CreatedAt, @UpdatedAt);
            SELECT last_insert_rowid();
            """, t);
        AddEvent(t.Id, s, "إنشاء", t.Title);
        NotifyAssignee(t, t.Kind == "approval" ? NotificationCategories.Approval : NotificationCategories.Task, t.Kind == "approval" ? "طلب اعتماد جديد" : "مهمة جديدة مسندة إليك");
        audit.Write(s, "إنشاء مهمة", t.TableId, null, t.RecordId, newValues: new { t.Id, t.Title, t.AssigneeUserId, t.AssigneeRoleId }, source: "المهام");
        return t;
    }

    private void NotifyAssignee(TaskItem t, string category, string title)
    {
        if (t.AssigneeUserId is not null) notifications.Send(category, title, t.Title, t.AssigneeUserId, tableId: t.TableId, recordId: t.RecordId);
        else if (t.AssigneeRoleId is not null)
            foreach (var u in users.Users().Where(u => u.RoleIds.Contains(t.AssigneeRoleId)))
                notifications.Send(category, title, t.Title, u.Id, tableId: t.TableId, recordId: t.RecordId);
    }

    public TaskItem? Get(long id)
    {
        using var c = ctx.Db.Open();
        return c.QueryFirstOrDefault<TaskItem>(Select + " WHERE id = @id", new { id });
    }

    public List<TaskItem> List(UserSession s, TaskListFilter filter, string? search = null, string? tableId = null, long? recordId = null)
    {
        s.DemandSystem(ctx.Info.SystemId);
        using var c = ctx.Db.Open();
        var roleIds = s.Roles.Select(r => r.Id).ToList();
        var all = c.Query<TaskItem>(Select + " ORDER BY CASE WHEN completed_at IS NULL THEN 0 ELSE 1 END, due_at IS NULL, due_at, id DESC LIMIT 2000").ToList();
        bool Mine(TaskItem t) => t.AssigneeUserId == s.User.Id || (t.AssigneeUserId is null && t.AssigneeRoleId is not null && roleIds.Contains(t.AssigneeRoleId));
        IEnumerable<TaskItem> q = filter switch
        {
            TaskListFilter.Mine => all.Where(t => Mine(t) && t.CompletedAt is null),
            TaskListFilter.Pending => all.Where(t => t.CompletedAt is null && (Mine(t) || s.Has(SystemPermission.ManageTasks))),
            TaskListFilter.Overdue => all.Where(t => t.IsOverdue && (Mine(t) || s.Has(SystemPermission.ManageTasks))),
            TaskListFilter.CreatedByMe => all.Where(t => t.CreatedBy == s.UserName),
            _ => s.Has(SystemPermission.ManageTasks) ? all : all.Where(t => Mine(t) || t.CreatedBy == s.UserName)
        };
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(t => t.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) || (t.Description ?? "").Contains(search, StringComparison.CurrentCultureIgnoreCase));
        if (tableId is not null) q = q.Where(t => t.TableId == tableId && (recordId is null || t.RecordId == recordId));
        return q.ToList();
    }

    public List<TaskEvent> Events(long taskId)
    {
        using var c = ctx.Db.Open();
        return c.Query<TaskEvent>("SELECT id AS Id, task_id AS TaskId, at AS At, user_name AS UserName, kind AS Kind, text AS Text FROM _hh_task_events WHERE task_id = @id ORDER BY id", new { id = taskId }).ToList();
    }

    private void AddEvent(long taskId, UserSession s, string kind, string? text)
    {
        using var c = ctx.Db.Open();
        c.Execute("INSERT INTO _hh_task_events(task_id, at, user_name, kind, text) VALUES (@t, @a, @u, @k, @x)", new { t = taskId, a = Now(), u = s.UserName, k = kind, x = text });
    }

    private bool CanAct(UserSession s, TaskItem t) =>
        s.IsAdmin || s.Has(SystemPermission.ManageTasks) || t.AssigneeUserId == s.User.Id ||
        (t.AssigneeUserId is null && t.AssigneeRoleId is not null && s.Roles.Any(r => r.Id == t.AssigneeRoleId));

    private TaskItem Load(UserSession s, long id, bool requireAct = true)
    {
        s.DemandSystem(ctx.Info.SystemId);
        var t = Get(id) ?? throw new HudHudException(ErrorCategory.NotFound, "المهمة غير موجودة.");
        if (requireAct && !CanAct(s, t)) throw s.Deny("هذه المهمة غير مسندة إليك.");
        if (requireAct && t.CompletedAt is not null) throw new HudHudException(ErrorCategory.Conflict, "المهمة منتهية مسبقاً.");
        return t;
    }

    private void Update(TaskItem t)
    {
        t.UpdatedAt = Now();
        using var c = ctx.Db.Open();
        c.Execute("UPDATE _hh_tasks SET title=@Title, description=@Description, status=@Status, priority=@Priority, assignee_user_id=@AssigneeUserId, assignee_role_id=@AssigneeRoleId, due_at=@DueAt, current_level=@CurrentLevel, updated_at=@UpdatedAt, completed_at=@CompletedAt, outcome=@Outcome WHERE id=@Id", t);
    }

    public void Comment(UserSession s, long id, string text)
    {
        var t = Load(s, id, requireAct: false);
        if (string.IsNullOrWhiteSpace(text)) return;
        AddEvent(t.Id, s, "تعليق", text);
    }

    public void ChangeStatus(UserSession s, long id, string status)
    {
        var t = Load(s, id);
        if (!ctx.Design.Tasks.Statuses.Contains(status)) throw new HudHudException(ErrorCategory.Validation, "حالة غير معرفة في دورة حياة المهام.");
        var old = t.Status; t.Status = status;
        if (status == ctx.Design.Tasks.CompletedStatus) { Finish(s, t, TaskOutcome.Completed, null); return; }
        Update(t);
        AddEvent(t.Id, s, "تغيير الحالة", $"{old} ← {status}");
    }

    public void Reassign(UserSession s, long id, string? userId, string? roleId, string? note = null)
    {
        var t = Load(s, id);
        t.AssigneeUserId = userId; t.AssigneeRoleId = roleId;
        Update(t);
        AddEvent(t.Id, s, "إعادة إسناد", note);
        NotifyAssignee(t, NotificationCategories.Task, "أُعيد إسناد مهمة إليك");
        audit.Write(s, "إعادة إسناد مهمة", t.TableId, null, t.RecordId, newValues: new { t.Id, userId, roleId }, source: "المهام");
    }

    public void Approve(UserSession s, long id, string? comment = null)
    {
        var t = Load(s, id);
        var levels = t.Levels;
        AddEvent(t.Id, s, "اعتماد", $"{(levels.Count > 0 ? levels[Math.Min(t.CurrentLevel, levels.Count - 1)].Title + ": " : "")}{comment}");
        audit.Write(s, "اعتماد", t.TableId, null, t.RecordId, newValues: new { Task = t.Id, Level = t.CurrentLevel + 1, comment }, source: "المهام");
        if (t.CurrentLevel + 1 < levels.Count)
        {
            t.CurrentLevel++;
            t.AssigneeUserId = levels[t.CurrentLevel].UserId; t.AssigneeRoleId = levels[t.CurrentLevel].RoleId;
            Update(t);
            NotifyAssignee(t, NotificationCategories.Approval, $"طلب اعتماد (المستوى {t.CurrentLevel + 1})");
            return;
        }
        Finish(s, t, TaskOutcome.Approved, comment);
    }

    public void Reject(UserSession s, long id, string? reason)
    {
        var t = Load(s, id);
        AddEvent(t.Id, s, "رفض", reason);
        audit.Write(s, "رفض", t.TableId, null, t.RecordId, newValues: new { Task = t.Id, reason }, source: "المهام");
        Finish(s, t, TaskOutcome.Rejected, reason);
    }

    public void ReturnForCorrection(UserSession s, long id, string? note)
    {
        var t = Load(s, id);
        AddEvent(t.Id, s, "إرجاع للتعديل", note);
        audit.Write(s, "إرجاع للتعديل", t.TableId, null, t.RecordId, newValues: new { Task = t.Id, note }, source: "المهام");
        Finish(s, t, TaskOutcome.Returned, note);
        var creator = users.FindUser(t.CreatedBy ?? "");
        if (creator is not null) notifications.Send(NotificationCategories.Approval, "أُرجع طلب للتعديل", $"{t.Title}: {note}", creator.Id, tableId: t.TableId, recordId: t.RecordId);
    }

    public void Complete(UserSession s, long id, string? note = null)
    {
        var t = Load(s, id);
        AddEvent(t.Id, s, "إنجاز", note);
        Finish(s, t, TaskOutcome.Completed, note);
    }

    public void Cancel(UserSession s, long id, string? note = null)
    {
        var t = Load(s, id);
        AddEvent(t.Id, s, "إلغاء", note);
        Finish(s, t, TaskOutcome.Cancelled, note);
    }

    private void Finish(UserSession s, TaskItem t, TaskOutcome outcome, string? note)
    {
        t.CompletedAt = Now();
        t.Outcome = outcome.ToString();
        t.Status = outcome switch
        {
            TaskOutcome.Approved => "معتمدة", TaskOutcome.Rejected => "مرفوضة", TaskOutcome.Returned => "مُرجعة للتعديل",
            TaskOutcome.Cancelled => "ملغاة", _ => ctx.Design.Tasks.CompletedStatus
        };
        Update(t);
        var creator = users.FindUser(t.CreatedBy ?? "");
        if (creator is not null && outcome != TaskOutcome.Returned)
            notifications.Send(t.Kind == "approval" ? NotificationCategories.Approval : NotificationCategories.Task, $"{t.Status}: {t.Title}", note, creator.Id, tableId: t.TableId, recordId: t.RecordId);
        TaskFinished?.Invoke(t, outcome);
    }

    /// <summary>Sends one deadline notification per overdue task (called by the scheduler).</summary>
    public int NotifyOverdue()
    {
        using var c = ctx.Db.Open();
        var now = Now(); var n = 0;
        foreach (var t in c.Query<TaskItem>(Select + " WHERE completed_at IS NULL AND due_at IS NOT NULL AND due_at < @now", new { now }))
        {
            var key = $"overdue_notified_{t.Id}";
            if (c.ExecuteScalar<string?>("SELECT value FROM _hh_meta WHERE key = @key", new { key }) is not null) continue;
            NotifyAssignee(t, NotificationCategories.Deadline, "مهمة متأخرة عن موعدها");
            c.Execute("INSERT OR REPLACE INTO _hh_meta(key, value) VALUES (@key, @now)", new { key, now });
            n++;
        }
        return n;
    }
}
