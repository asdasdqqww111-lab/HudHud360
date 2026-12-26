using System.Text;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Security;
using Microsoft.Data.Sqlite;

namespace HudHud360.Engines.System;

public sealed class AuditEntry
{
    public long Id { get; set; }
    public string At { get; set; } = "";
    public string? UserId { get; set; }
    public string? UserName { get; set; }
    public string? TableId { get; set; }
    public string? TableName { get; set; }
    public long? RecordId { get; set; }
    public string Operation { get; set; } = "";
    public string? OldValues { get; set; }
    public string? NewValues { get; set; }
    public string Result { get; set; } = "نجاح";
    public string? Source { get; set; }
    public string? Reason { get; set; }
    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";
}

public sealed class AuditFilter
{
    public string? Text { get; set; }
    public string? UserName { get; set; }
    public string? TableId { get; set; }
    public long? RecordId { get; set; }
    public string? Operation { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public bool Descending { get; set; } = true;
    public int Limit { get; set; } = 500;
    public int Offset { get; set; }
}

/// <summary>
/// Append-only audit log. Each entry is chained with SHA-256 to the previous one, and SQLite triggers reject
/// UPDATE/DELETE. This detects tampering through the app; it cannot stop someone editing the file directly with
/// administrator access – <see cref="VerifyChain"/> will however reveal such edits.
/// </summary>
public sealed class AuditService(SystemContext ctx)
{
    public void Write(AuditEntry e, SqliteConnection? conn = null, SqliteTransaction? tx = null)
    {
        var own = conn is null;
        var c = conn ?? ctx.Db.Open();
        try
        {
            e.At = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            e.PrevHash = c.ExecuteScalar<string?>("SELECT hash FROM _hh_audit ORDER BY id DESC LIMIT 1", transaction: tx) ?? "GENESIS";
            e.Hash = ComputeHash(e);
            c.Execute("""
                INSERT INTO _hh_audit(at, user_id, user_name, table_id, table_name, record_id, operation, old_values, new_values, result, source, reason, prev_hash, hash)
                VALUES (@At, @UserId, @UserName, @TableId, @TableName, @RecordId, @Operation, @OldValues, @NewValues, @Result, @Source, @Reason, @PrevHash, @Hash)
                """, e, tx);
        }
        finally { if (own) c.Dispose(); }
    }

    public void Write(UserSession? s, string operation, string? tableId = null, string? tableName = null, long? recordId = null,
        object? oldValues = null, object? newValues = null, string result = "نجاح", string? source = null, string? reason = null,
        SqliteConnection? conn = null, SqliteTransaction? tx = null) =>
        Write(new AuditEntry
        {
            UserId = s?.User.Id, UserName = s?.UserName, TableId = tableId, TableName = tableName, RecordId = recordId, Operation = operation,
            OldValues = oldValues is null ? null : oldValues as string ?? Json.Serialize(oldValues, false),
            NewValues = newValues is null ? null : newValues as string ?? Json.Serialize(newValues, false),
            Result = result, Source = source, Reason = reason
        }, conn, tx);

    private static string ComputeHash(AuditEntry e) => SystemContext.Sha256(string.Join("\u001f",
        e.PrevHash, e.At, e.UserId, e.UserName, e.TableId, e.TableName, e.RecordId, e.Operation, e.OldValues, e.NewValues, e.Result, e.Source, e.Reason));

    public List<AuditEntry> Query(AuditFilter f, UserSession session) => ctx.Invoke("audit",session,()=>QueryCore(f,session));
    private List<AuditEntry> QueryCore(AuditFilter f, UserSession session)
    {
        session.Demand(Domain.Security.SystemPermission.ViewAudit);
        var where = new List<string>(); var p = new DynamicParameters();
        if (!string.IsNullOrWhiteSpace(f.Text)) { where.Add("(operation LIKE @t OR old_values LIKE @t OR new_values LIKE @t OR reason LIKE @t OR table_name LIKE @t OR user_name LIKE @t)"); p.Add("t", $"%{f.Text}%"); }
        if (!string.IsNullOrWhiteSpace(f.UserName)) { where.Add("user_name = @u"); p.Add("u", f.UserName); }
        if (!string.IsNullOrWhiteSpace(f.TableId)) { where.Add("table_id = @tid"); p.Add("tid", f.TableId); }
        if (f.RecordId is { } rid) { where.Add("record_id = @rid"); p.Add("rid", rid); }
        if (!string.IsNullOrWhiteSpace(f.Operation)) { where.Add("operation = @op"); p.Add("op", f.Operation); }
        if (f.From is { } from) { where.Add("at >= @from"); p.Add("from", from.ToString("yyyy-MM-dd")); }
        if (f.To is { } to) { where.Add("at < @to"); p.Add("to", to.AddDays(1).ToString("yyyy-MM-dd")); }
        var sql = "SELECT id AS Id, at AS At, user_id AS UserId, user_name AS UserName, table_id AS TableId, table_name AS TableName, record_id AS RecordId, operation AS Operation, " +
                  "old_values AS OldValues, new_values AS NewValues, result AS Result, source AS Source, reason AS Reason, prev_hash AS PrevHash, hash AS Hash FROM _hh_audit" +
                  (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") + $" ORDER BY id {(f.Descending ? "DESC" : "ASC")} LIMIT {Math.Clamp(f.Limit, 1, 100000)} OFFSET {Math.Max(0, f.Offset)}";
        using var c = ctx.Db.Open();
        return c.Query<AuditEntry>(sql, p).ToList();
    }

    /// <summary>Recomputes the hash chain. Returns the id of the first broken entry, or null when intact.</summary>
    public (bool Intact, long? BrokenAt, long Count) VerifyChain()
    {
        using var c = ctx.Db.Open();
        var prev = "GENESIS"; long n = 0;
        foreach (var e in c.Query<AuditEntry>("SELECT id AS Id, at AS At, user_id AS UserId, user_name AS UserName, table_id AS TableId, table_name AS TableName, record_id AS RecordId, operation AS Operation, old_values AS OldValues, new_values AS NewValues, result AS Result, source AS Source, reason AS Reason, prev_hash AS PrevHash, hash AS Hash FROM _hh_audit ORDER BY id", buffered: false))
        {
            n++;
            if (e.PrevHash != prev || ComputeHash(e) != e.Hash) return (false, e.Id, n);
            prev = e.Hash;
        }
        return (true, null, n);
    }

    public static string ToCsv(IEnumerable<AuditEntry> entries)
    {
        var sb = new StringBuilder("\uFEFFالرقم,التاريخ,المستخدم,الجدول,السجل,العملية,النتيجة,المصدر,السبب,القيم السابقة,القيم الجديدة\r\n");
        static string Esc(object? v) { var s = v?.ToString() ?? ""; return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }
        foreach (var e in entries)
            sb.AppendLine(string.Join(",", new object?[] { e.Id, e.At, e.UserName, e.TableName, e.RecordId, e.Operation, e.Result, e.Source, e.Reason, e.OldValues, e.NewValues }.Select(Esc)));
        return sb.ToString();
    }
}
