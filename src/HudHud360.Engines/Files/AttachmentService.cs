using System.Security.Cryptography;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Domain.Security;
using HudHud360.Engines.System;
using HudHud360.Security;

namespace HudHud360.Engines.Files;

public sealed class AttachmentInfo
{
    public string Id { get; set; } = "";
    public string? TableId { get; set; }
    public long? RecordId { get; set; }
    public string? FieldId { get; set; }
    public string FileName { get; set; } = "";
    public string StoredPath { get; set; } = "";
    public long Size { get; set; }
    public string? ContentType { get; set; }
    public string Sha256 { get; set; } = "";
    public string? AddedBy { get; set; }
    public string AddedAt { get; set; } = "";
    public bool IsImage => ContentType?.StartsWith("image/") == true;
    public string SizeText => Size switch { < 1024 => $"{Size} بايت", < 1048576 => $"{Size / 1024.0:0.#} ك.ب", _ => $"{Size / 1048576.0:0.##} م.ب" };
}

/// <summary>
/// Stores files outside SQLite (Attachments/yyyy/MM/{id}{ext}) with metadata, SHA-256 and permission checks in the DB.
/// </summary>
public sealed class AttachmentService(SystemContext ctx, AuditService audit, Notifications.NotificationService notifications)
{
    private static readonly HashSet<string> AlwaysBlocked = new(StringComparer.OrdinalIgnoreCase)
    { ".exe", ".dll", ".bat", ".cmd", ".com", ".msi", ".ps1", ".vbs", ".js", ".jse", ".scr", ".pif", ".reg", ".hta", ".cpl", ".msc", ".jar", ".lnk", ".sys", ".wsf" };

    public event Action<AttachmentInfo>? Added;

    public static string ContentTypeOf(string ext) => ext.ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".bmp" => "image/bmp", ".webp" => "image/webp",
        ".pdf" => "application/pdf", ".txt" => "text/plain", ".csv" => "text/csv", ".json" => "application/json", ".xml" => "application/xml",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".zip" => "application/zip", ".mp3" => "audio/mpeg", ".mp4" => "video/mp4", _ => "application/octet-stream"
    };

    public void EnsureAllowed(string fileName, long size, IReadOnlyCollection<string>? fieldAllowed = null, double? fieldMaxMb = null)
    {
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext) || AlwaysBlocked.Contains(ext)) throw new HudHudException(ErrorCategory.Security, $"نوع الملف «{ext}» غير مسموح لأسباب أمنية.");
        var allowed = fieldAllowed is { Count: > 0 } ? fieldAllowed : ctx.Design.Settings.AllowedExtensions;
        if (allowed.Count > 0 && !allowed.Any(a => string.Equals(a.StartsWith('.') ? a : "." + a, ext, StringComparison.OrdinalIgnoreCase)))
            throw new HudHudException(ErrorCategory.Validation, $"نوع الملف «{ext}» غير مسموح في هذا النظام. الأنواع المسموحة: {string.Join("، ", allowed)}");
        var maxMb = fieldMaxMb ?? ctx.Design.Settings.MaxAttachmentMb;
        if (maxMb > 0 && size > maxMb * 1024 * 1024) throw new HudHudException(ErrorCategory.Validation, $"حجم الملف يتجاوز الحد المسموح ({maxMb} م.ب).");
    }

    public AttachmentInfo Add(UserSession s, string sourcePath, string? tableId, long? recordId, string? fieldId = null) =>
        ctx.Invoke("files",s,()=>AddCore(s,sourcePath,tableId,recordId,fieldId));
    private AttachmentInfo AddCore(UserSession s, string sourcePath, string? tableId, long? recordId, string? fieldId)
    {
        if (!File.Exists(sourcePath)) throw new HudHudException(ErrorCategory.NotFound, "الملف المحدد غير موجود.");
        var table = tableId is null ? null : ctx.Design.Table(tableId) ?? throw new HudHudException(ErrorCategory.NotFound, "الجدول غير موجود.");
        if (table is not null)
        {
            s.Demand(table.Id, TablePermission.Attach, table.ToString());
            if (recordId is { } rid && !RecordVisible(s, table, rid)) throw s.Deny("ليست لديك صلاحية على هذا السجل.");
        }
        var field = fieldId is null ? null : table?.Field(fieldId);
        if (table is not null && field is not null && s.FieldAccessFor(table.Id, field.Id) is FieldAccess.Hidden or FieldAccess.ReadOnly)
            throw s.Deny($"ليست لديك صلاحية تعديل الحقل «{field}».");
        var fi = new FileInfo(sourcePath);
        EnsureAllowed(fi.Name, fi.Length, field?.Settings.AllowedExtensions, field?.Settings.MaxFileSizeMb);
        var id = Domain.Ids.New();
        var ext = fi.Extension.ToLowerInvariant();
        var rel = Path.Combine(DateTime.Now.ToString("yyyy"), DateTime.Now.ToString("MM"), id + ext);
        var dest = Path.Combine(ctx.Paths.Attachments, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var maxMb = field?.Settings.MaxFileSizeMb ?? ctx.Design.Settings.MaxAttachmentMb;
        var maxBytes = maxMb > 0 ? (long)(maxMb * 1024 * 1024) : long.MaxValue;
        string hash;
        long copied;
        try
        {
            using var src = File.OpenRead(sourcePath);
            using var dst = File.Create(dest);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            copied = CopyBounded(src, dst, maxBytes, sha);
            hash = Convert.ToHexString(sha.GetHashAndReset());
        }
        catch
        {
            try { File.Delete(dest); } catch { /* best-effort cleanup of the partial copy */ }
            throw;
        }
        var info = new AttachmentInfo
        {
            Id = id, TableId = tableId, RecordId = recordId, FieldId = fieldId, FileName = fi.Name, StoredPath = rel, Size = copied,
            ContentType = ContentTypeOf(ext), Sha256 = hash, AddedBy = s.UserName, AddedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };
        try
        {
            using var c = ctx.Db.Open();
            c.Execute("INSERT INTO _hh_attachments(id, table_id, record_id, field_id, file_name, stored_path, size, content_type, sha256, added_by, added_at) VALUES (@Id, @TableId, @RecordId, @FieldId, @FileName, @StoredPath, @Size, @ContentType, @Sha256, @AddedBy, @AddedAt)", info);
        }
        catch
        {
            File.Delete(dest);
            throw;
        }
        audit.Write(s, "إضافة مرفق", tableId, table?.Name, recordId, newValues: new { info.FileName, info.Size, info.Sha256 }, source: "المرفقات");
        Added?.Invoke(info);
        return info;
    }

    /// <summary>Links attachments uploaded while a record was being created (record_id still NULL) to the saved record.</summary>
    public int LinkToRecord(UserSession s, IEnumerable<string> attachmentIds, string tableId, long recordId)
    {
        var table = ctx.Design.Table(tableId) ?? throw new HudHudException(ErrorCategory.NotFound, "الجدول غير موجود.");
        s.Demand(table.Id, TablePermission.Attach, table.ToString());
        if (!RecordVisible(s, table, recordId)) throw s.Deny("ليست لديك صلاحية على هذا السجل.");
        var ids = attachmentIds.Distinct().ToList();
        if (ids.Count == 0) return 0;
        using var c = ctx.Db.Open();
        return c.Execute("UPDATE _hh_attachments SET record_id = @recordId WHERE id IN @ids AND table_id = @tableId AND record_id IS NULL AND added_by = @user",
            new { recordId, ids, tableId, user = s.UserName });
    }

    public List<AttachmentInfo> ForRecord(UserSession s, string tableId, long recordId)
    {
        var t = ctx.Design.Table(tableId) ?? throw new HudHudException(ErrorCategory.NotFound, "الجدول غير موجود.");
        s.Demand(t.Id, TablePermission.View, t.ToString());
        if (!RecordVisible(s, t, recordId)) throw s.Deny("ليست لديك صلاحية على هذا السجل.");
        using var c = ctx.Db.Open();
        return c.Query<AttachmentInfo>(Select + " WHERE table_id = @t AND record_id = @r AND deleted = 0 ORDER BY added_at DESC", new { t = tableId, r = recordId })
            .Where(a => a.FieldId is null || s.FieldAccessFor(t.Id, a.FieldId) != FieldAccess.Hidden).ToList();
    }

    /// <summary>
    /// Single authorization point for reading one attachment (1.3): the table right, the record scope of the user's roles
    /// (an attachment of a record the user cannot see is refused), the field's visibility, and for files not linked to a record yet,
    /// only the person who uploaded them (or a system administrator role).
    /// </summary>
    public bool CanRead(UserSession s, AttachmentInfo a, TablePermission need = TablePermission.View)
    {
        if (s.IsRevoked) return false;
        if (a.TableId is null) return a.AddedBy == s.UserName || s.IsAdmin;
        var t = ctx.Design.Table(a.TableId);
        if (t is null) return s.IsAdmin;
        if (!s.Can(t.Id, TablePermission.View) || !s.Can(t.Id, need)) return false;
        if (a.FieldId is not null && s.FieldAccessFor(t.Id, a.FieldId) == FieldAccess.Hidden) return false;
        if (a.RecordId is null) return a.AddedBy == s.UserName || s.IsAdmin;
        return RecordVisible(s, t, a.RecordId.Value);
    }

    private void Authorize(UserSession s, AttachmentInfo a, TablePermission need, string what)
    {
        if (!CanRead(s, a, need)) throw s.Deny($"ليست لديك صلاحية {what} هذا المرفق.");
    }

    /// <summary>True when the record exists inside the user's record scope (same filter RecordService applies).</summary>
    private bool RecordVisible(UserSession s, Domain.Data.TableDef t, long recordId)
    {
        var sec = s.RecordFilter(t.Id, fid => t.Field(fid)?.Name);
        var q = new Data.Records.RecordQuery { Table = t, Ids = [recordId], IncludeArchived = true, IncludeLookups = false, SecurityFilter = sec, Limit = 1 };
        return ctx.Repository.Query(q, new Data.Records.UserRef(s.User.Id, s.UserName)).Rows.Count > 0;
    }

    /// <summary>Metadata only (name, size, type) for display; reading the file itself always goes through <see cref="Open"/>.</summary>
    public AttachmentInfo? Get(string id)
    {
        using var c = ctx.Db.Open();
        return c.QueryFirstOrDefault<AttachmentInfo>(Select + " WHERE id = @id AND deleted = 0", new { id });
    }

    /// <summary>Resolve only attachment names linked to visible rows of the requested table, in bounded batches.</summary>
    public Dictionary<string, string> DisplayNames(UserSession s, string tableId, IEnumerable<string> requested)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var table = ctx.Design.Table(tableId);
        if (table is null || !s.Can(table.Id, TablePermission.View)) return names;
        var ids = requested.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return names;
        using var db = ctx.Db.Open();
        foreach (var batch in ids.Chunk(400))
        {
            var records = db.Query<AttachmentInfo>(Select + " WHERE deleted = 0 AND table_id=@tableId AND id IN @batch", new { tableId, batch })
                .Where(a => a.RecordId.HasValue && (a.FieldId == null || s.FieldAccessFor(table.Id, a.FieldId) != FieldAccess.Hidden)).ToArray();
            if (records.Length == 0) continue;
            var filter = s.RecordFilter(table.Id, fid => table.Field(fid)?.Name);
            var query = new Data.Records.RecordQuery { Table = table, Ids = records.Select(a => a.RecordId!.Value).Distinct().ToArray(),
                SecurityFilter = filter, IncludeArchived = true, IncludeLookups = false };
            var visible = ctx.Repository.Query(query, new Data.Records.UserRef(s.User.Id, s.UserName)).Rows.Select(r => Convert.ToInt64(r["id"])).ToHashSet();
            foreach (var record in records) if (visible.Contains(record.RecordId!.Value)) names[record.Id] = record.FileName;
        }
        return names;
    }

    public List<AttachmentInfo> Search(UserSession s, string text, int limit = 200)
    {
        using var c = ctx.Db.Open();
        var term = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        return c.Query<AttachmentInfo>(Select + " WHERE deleted = 0 AND file_name LIKE @q ESCAPE '\\' ORDER BY added_at DESC LIMIT @l", new { q = term, l = limit * 4 })
            .Where(a => CanRead(s, a, TablePermission.Search)).Take(limit).ToList();
    }

    private const string Select = "SELECT id AS Id, table_id AS TableId, record_id AS RecordId, field_id AS FieldId, file_name AS FileName, stored_path AS StoredPath, size AS Size, content_type AS ContentType, sha256 AS Sha256, added_by AS AddedBy, added_at AS AddedAt FROM _hh_attachments";

    /// <summary>Returns the absolute path after verifying permission and file integrity.</summary>
    public string Open(UserSession s, string id, bool verifyHash = true) => ctx.Invoke("files",s,()=>OpenCore(s,id,verifyHash));
    private string OpenCore(UserSession s, string id, bool verifyHash)
    {
        var a = Get(id) ?? throw new HudHudException(ErrorCategory.NotFound, "المرفق غير موجود.");
        Authorize(s, a, TablePermission.View, "فتح");
        var full = FullPath(a);
        if (!File.Exists(full)) throw new HudHudException(ErrorCategory.Integrity, $"ملف المرفق «{a.FileName}» مفقود من مجلد المرفقات.");
        if (verifyHash && ComputeHash(full) != a.Sha256)
        {
            notifications.Send(Notifications.NotificationCategories.Error, "مرفق تالف أو معدل", a.FileName, important: true);
            throw new HudHudException(ErrorCategory.Integrity, $"تحذير: محتوى المرفق «{a.FileName}» لا يطابق البصمة المسجلة (تالف أو معدل).");
        }
        return full;
    }

    public string FullPath(AttachmentInfo a)
    {
        var root = ResolveFinalPath(ctx.Paths.Attachments);
        if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
        var full = ResolveFinalPath(Path.Combine(ctx.Paths.Attachments, a.StoredPath));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new HudHudException(ErrorCategory.Security, "مسار مرفق غير آمن.");
        return full;
    }

    public void ExportTo(UserSession s, string id, string destination)
    {
        var a = Get(id) ?? throw new HudHudException(ErrorCategory.NotFound, "المرفق غير موجود.");
        if (a.TableId is not null) Authorize(s, a, TablePermission.Export, "تصدير");
        var src = Open(s, id);
        File.Copy(src, destination, overwrite: true);
        audit.Write(s, "تصدير مرفق", a.TableId, null, a.RecordId, newValues: new { a.FileName, destination }, source: "المرفقات");
    }

    /// <summary>Soft delete: the metadata row is flagged deleted; the file itself stays in Attachments/ so it remains in backups and recoverable.</summary>
    public void Delete(UserSession s, string id)
    {
        var a = Get(id) ?? throw new HudHudException(ErrorCategory.NotFound, "المرفق غير موجود.");
        if (a.TableId is not null) Authorize(s, a, TablePermission.Delete, "حذف");
        else if (!CanRead(s, a)) throw s.Deny("ليست لديك صلاحية حذف هذا المرفق.");
        using var c = ctx.Db.Open();
        c.Execute("UPDATE _hh_attachments SET deleted = 1 WHERE id = @id", new { id });
        audit.Write(s, "حذف مرفق", a.TableId, null, a.RecordId, oldValues: new { a.FileName, a.Sha256 }, source: "المرفقات");
    }

    /// <summary>Streams a copy while hashing, aborting the moment the configured size cap is exceeded —
    /// the pre-copy length check alone cannot stop a file that grows (or is swapped) while being read.
    /// Returns the number of bytes copied.</summary>
    internal static long CopyBounded(Stream src, Stream dst, long maxBytes, IncrementalHash sha)
    {
        var buf = new byte[81920];
        long total = 0;
        int n;
        while ((n = src.Read(buf)) > 0)
        {
            total += n;
            if (total > maxBytes)
                throw new HudHudException(ErrorCategory.Validation, "حجم الملف يتجاوز الحد المسموح.");
            dst.Write(buf, 0, n);
            sha.AppendData(buf, 0, n);
        }
        return total;
    }

    /// <summary>Follows symlink/junction chains component-by-component (existing ancestors included), so a link
    /// planted inside the Attachments folder cannot smuggle a read outside it, while a legitimately redirected
    /// root — resolved the same way on both sides of the containment check — keeps working.</summary>
    internal static string ResolveFinalPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileSystemInfo? info = Directory.Exists(current) ? new DirectoryInfo(current)
                : File.Exists(current) ? new FileInfo(current) : null;
            var target = info?.ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null) current = target.FullName;
        }
        return current;
    }

    public static string ComputeHash(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    /// <summary>Verifies every attachment file exists and matches its hash.</summary>
    public List<string> VerifyAll()
    {
        using var c = ctx.Db.Open();
        var problems = new List<string>();
        foreach (var a in c.Query<AttachmentInfo>(Select + " WHERE deleted = 0"))
        {
            var p = FullPath(a);
            if (!File.Exists(p)) problems.Add($"مرفق مفقود: {a.FileName}");
            else if (ComputeHash(p) != a.Sha256) problems.Add($"مرفق لا يطابق بصمته: {a.FileName}");
        }
        return problems;
    }
}
