using Dapper;
using HudHud360.Engines.System;
using HudHud360.Security;

namespace HudHud360.Engines.Notifications;

public sealed class NotificationItem
{
    public long Id { get; set; }
    public string At { get; set; } = "";
    public string? UserId { get; set; }
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public bool Important { get; set; }
    public bool IsRead { get; set; }
    public bool Archived { get; set; }
    public string? TableId { get; set; }
    public long? RecordId { get; set; }
}

public static class NotificationCategories
{
    public const string Task = "المهام", Approval = "الموافقات", Deadline = "المواعيد النهائية", Change = "التغييرات", Error = "الأخطاء",
        Backup = "النسخ الاحتياطي", Restore = "الاستعادة", ImportExport = "الاستيراد والتصدير", Automation = "الأتمتة", System = "حالة النظام", Rule = "القواعد";
    public static readonly string[] All = [Task, Approval, Deadline, Change, Error, Backup, Restore, ImportExport, Automation, System, Rule];
}

/// <summary>Local notification center for a system (no external services).</summary>
public sealed class NotificationService(SystemContext ctx)
{
    public event EventHandler? Changed;

    public long Send(string category, string title, string? body = null, string? userId = null, bool important = false, string? tableId = null, long? recordId = null)
    {
        using var c = ctx.Db.Open();
        var id = c.ExecuteScalar<long>("INSERT INTO _hh_notifications(at, user_id, category, title, body, important, table_id, record_id) VALUES (@a, @u, @c, @t, @b, @i, @tid, @rid); SELECT last_insert_rowid();",
            new { a = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), u = userId, c = category, t = title, b = body, i = important ? 1 : 0, tid = tableId, rid = recordId });
        Changed?.Invoke(this, EventArgs.Empty);
        return id;
    }

    public List<NotificationItem> List(UserSession s, bool includeArchived = false, bool unreadOnly = false, string? category = null, string? search = null, int limit = 300)
    {
        using var c = ctx.Db.Open();
        var sql = "SELECT id AS Id, at AS At, user_id AS UserId, category AS Category, title AS Title, body AS Body, important AS Important, is_read AS IsRead, archived AS Archived, table_id AS TableId, record_id AS RecordId " +
                  "FROM _hh_notifications WHERE (user_id IS NULL OR user_id = @u)" + (includeArchived ? "" : " AND archived = 0") + (unreadOnly ? " AND is_read = 0" : "") +
                  (category is null ? "" : " AND category = @cat") + (string.IsNullOrWhiteSpace(search) ? "" : " AND (title LIKE @q OR body LIKE @q)") + " ORDER BY id DESC LIMIT @l";
        return c.Query<NotificationItem>(sql, new { u = s.User.Id, cat = category, q = $"%{search}%", l = limit }).ToList();
    }

    public int UnreadCount(UserSession s)
    {
        using var c = ctx.Db.Open();
        return c.ExecuteScalar<int>("SELECT COUNT(*) FROM _hh_notifications WHERE (user_id IS NULL OR user_id = @u) AND is_read = 0 AND archived = 0", new { u = s.User.Id });
    }

    public void MarkRead(UserSession s, long id, bool read = true) => Update("is_read", read ? 1 : 0, id, s);
    public void Archive(UserSession s, long id, bool archived = true) => Update("archived", archived ? 1 : 0, id, s);

    public void MarkAllRead(UserSession s)
    {
        using var c = ctx.Db.Open();
        c.Execute("UPDATE _hh_notifications SET is_read = 1 WHERE user_id IS NULL OR user_id = @u", new { u = s.User.Id });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Update(string column, int value, long id, UserSession s)
    {
        using var c = ctx.Db.Open();
        // column is one of two constants above – never user input
        c.Execute($"UPDATE _hh_notifications SET {(column == "archived" ? "archived" : "is_read")} = @v WHERE id = @id AND (user_id IS NULL OR user_id = @u)", new { v = value, id, u = s.User.Id });
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
