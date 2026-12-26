using System.Security.Cryptography;
using System.Text;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines;
using HudHud360.Security;

namespace HudHud360.Reporting.Layout;

/// <summary>Images used by report designs, stored inside the system database (local, backed up with the system). Only PNG/JPEG/GIF/BMP.</summary>
public static class ResourceStore
{
    public const long MaxBytes = 10 * 1024 * 1024;

    public static string? Kind(ReadOnlySpan<byte> b) =>
        b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? "image/png"
        : b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' ? "image/gif"
        : b.Length >= 2 && b[0] == 'B' && b[1] == 'M' ? "image/bmp"
        : null;

    public static bool IsSupportedImage(byte[] b) => Kind(b) is not null;
}

/// <summary>
/// Report design management: global templates (platform administrators, shared with chosen accounts), system designs and personal designs.
/// A personal edit never touches a system design or a template (saving someone else's design always produces a personal copy).
/// Every save keeps a version snapshot; legacy report definitions are backed up to disk BEFORE conversion and are never modified.
/// </summary>
public sealed class ReportLibrary
{
    private readonly SystemServices _sys;
    private readonly string? _platformDb;

    public ReportLibrary(SystemServices sys, string? platformDb = null)
    {
        _sys = sys;
        _platformDb = platformDb;
    }

    private SqliteDb Db => _sys.Context.Db;

    // ------------------------------------------------------------------ rights
    public static bool CanDesignPersonal(UserSession s) => !s.IsRevoked && (s.IsPlatformAdmin || s.IsAdmin || s.Has(SystemPermission.DesignReports) || s.Has(SystemPermission.ManageReports));
    public static bool CanManageSystem(UserSession s) => !s.IsRevoked && (s.IsPlatformAdmin || s.IsAdmin || s.Has(SystemPermission.ManageReports));
    public static bool CanManageGlobal(UserSession s) => !s.IsRevoked && s.IsPlatformAdmin;

    private static void Demand(bool ok, UserSession s, string what)
    {
        if (!ok) throw s.Deny($"لا تملك صلاحية {what}.");
    }

    /// <summary>Can the user open/run this design? (Data rights are enforced again at generation time.)</summary>
    public bool CanView(UserSession s, ReportDesignDoc d)
    {
        if (s.IsRevoked) return false;
        var tableOk = d.TableId is null || s.Can(d.TableId, TablePermission.View);
        var reportOk = d.ReportId is null || s.CanRunReport(d.ReportId);
        return d.Scope switch
        {
            DesignScope.Personal => d.OwnerId == s.User.Id && tableOk && reportOk,
            DesignScope.Global => CanManageGlobal(s) || d.Visible && (d.SharedWith.Contains("*") || s.PlatformAccountId is { } a && d.SharedWith.Contains(a)),
            _ => CanManageSystem(s) || tableOk && reportOk
        };
    }

    public bool CanEdit(UserSession s, ReportDesignDoc d) => d.Scope switch
    {
        DesignScope.Personal => d.OwnerId == s.User.Id && CanDesignPersonal(s),
        DesignScope.Global => CanManageGlobal(s),
        _ => CanManageSystem(s)
    };

    // ------------------------------------------------------------------ query
    private sealed record Row(string id, string scope, string? owner_id, string name, string folder, string? report_id, string? table_id, long is_default, string json, long version,
        string? created_by, string created_at, string? updated_by, string updated_at);

    private static ReportDesignDoc FromRow(Row r)
    {
        var d = Json.Deserialize<ReportDesignDoc>(r.json);
        d.Id = r.id; d.Scope = Enum.Parse<DesignScope>(r.scope); d.OwnerId = r.owner_id; d.Name = r.name; d.Folder = r.folder; d.ReportId = r.report_id;
        d.TableId = r.table_id; d.IsDefault = r.is_default != 0; d.Version = (int)r.version; d.CreatedBy = r.created_by; d.UpdatedBy = r.updated_by;
        d.CreatedAt = DateTime.Parse(r.created_at, null, global::System.Globalization.DateTimeStyles.RoundtripKind);
        d.UpdatedAt = DateTime.Parse(r.updated_at, null, global::System.Globalization.DateTimeStyles.RoundtripKind);
        return d;
    }

    private const string Cols = "id, scope, owner_id, name, folder, report_id, table_id, is_default, json, version, created_by, created_at, updated_by, updated_at";

    /// <summary>System designs, the user's own personal designs and the global templates shared with them.</summary>
    public List<ReportDesignDoc> List(UserSession s, string? search = null, string? folder = null, bool includeGlobal = true)
    {
        using var c = Db.Open();
        var rows = c.Query<Row>($"SELECT {Cols} FROM _hh_report_designs WHERE deleted = 0 AND (scope = 'System' OR (scope = 'Personal' AND owner_id = @u)) ORDER BY folder, name", new { u = s.User.Id })
            .Select(FromRow).ToList();
        if (includeGlobal) rows.AddRange(GlobalTemplates(s));
        return rows.Where(d => CanView(s, d))
            .Where(d => folder is null || d.Folder == folder)
            .Where(d => string.IsNullOrWhiteSpace(search) || d.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || (d.Description ?? "").Contains(search, StringComparison.OrdinalIgnoreCase) || d.Folder.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public IEnumerable<string> Folders(UserSession s) => List(s).Select(d => d.Folder).Where(f => f.Length > 0).Distinct().OrderBy(f => f);

    public ReportDesignDoc? Get(UserSession s, string id)
    {
        using var c = Db.Open();
        var row = c.QueryFirstOrDefault<Row>($"SELECT {Cols} FROM _hh_report_designs WHERE id = @id AND deleted = 0", new { id });
        var d = row is null ? GlobalTemplates(s).FirstOrDefault(x => x.Id == id) : FromRow(row);
        if (d is null) return null;
        if (!CanView(s, d)) throw s.Deny("لا تملك صلاحية فتح هذا التصميم.");
        return d;
    }

    // ------------------------------------------------------------------ save / versions
    /// <summary>Saves a design. Saving a design the user may not edit produces a personal copy instead (originals stay untouched).</summary>
    public ReportDesignDoc Save(UserSession s, ReportDesignDoc d, string? note = null)
    {
        Validate(d);
        if (d.Scope == DesignScope.Global)
        {
            if (CanManageGlobal(s)) return SaveGlobal(s, d, note);
            // an ordinary user editing a shared global template gets a personal copy; the template never changes
            Demand(CanDesignPersonal(s), s, "إنشاء تصاميم شخصية");
            return SaveAs(s, d, d.Name + " (نسختي)", DesignScope.Personal);
        }
        if (d.EmbeddedResources is { Count: > 0 } emb)
        {
            foreach (var (rid, b64) in emb) if (Resource(rid) is null) AddResource(s, Convert.FromBase64String(b64), "من قالب عام");
            d.EmbeddedResources = null;
        }
        d.IsTemplate = false;
        using var c = Db.Open();
        var existing = c.QueryFirstOrDefault<Row>($"SELECT {Cols} FROM _hh_report_designs WHERE id = @id AND deleted = 0", new { id = d.Id });
        if (existing is not null)
        {
            var current = FromRow(existing);
            if (!CanEdit(s, current))
            {
                Demand(CanDesignPersonal(s), s, "إنشاء تصاميم شخصية");
                return SaveAs(s, d, d.Name + " (نسختي)", DesignScope.Personal);
            }
            d.Scope = current.Scope; d.OwnerId = current.OwnerId; d.CreatedAt = current.CreatedAt; d.CreatedBy = current.CreatedBy;
            d.Version = current.Version + 1;
        }
        else
        {
            if (d.Scope == DesignScope.System) Demand(CanManageSystem(s), s, "حفظ تصاميم على مستوى النظام");
            else { Demand(CanDesignPersonal(s), s, "إنشاء تصاميم شخصية"); d.OwnerId = s.User.Id; }
            d.CreatedBy = s.UserName; d.CreatedAt = DateTime.UtcNow; d.Version = 1;
        }
        d.UpdatedBy = s.UserName; d.UpdatedAt = DateTime.UtcNow;
        d.TableId ??= d.Layout.Data.TableId; d.ReportId ??= d.Layout.Data.ReportId;
        var json = Json.Serialize(d, indented: false);
        using var tx = c.BeginTransaction();
        c.Execute("""
            INSERT INTO _hh_report_designs(id, scope, owner_id, name, folder, report_id, table_id, is_default, json, version, created_by, created_at, updated_by, updated_at)
            VALUES (@Id, @Scope, @OwnerId, @Name, @Folder, @ReportId, @TableId, @Def, @json, @Version, @CreatedBy, @Ca, @UpdatedBy, @Ua)
            ON CONFLICT(id) DO UPDATE SET name=@Name, folder=@Folder, report_id=@ReportId, table_id=@TableId, json=@json, version=@Version, updated_by=@UpdatedBy, updated_at=@Ua
            """, new { d.Id, Scope = d.Scope.ToString(), d.OwnerId, d.Name, d.Folder, d.ReportId, d.TableId, Def = d.IsDefault ? 1 : 0, json, d.Version, d.CreatedBy, Ca = d.CreatedAt.ToString("o"), d.UpdatedBy, Ua = d.UpdatedAt.ToString("o") }, tx);
        c.Execute("INSERT INTO _hh_report_design_versions(design_id, version, json, sha256, created_at, created_by, note) VALUES (@id, @v, @json, @sha, @at, @by, @note)",
            new { id = d.Id, v = d.Version, json, sha = Sha(json), at = DateTime.UtcNow.ToString("o"), by = s.UserName, note }, tx);
        tx.Commit();
        _sys.Audit.Write(s, "حفظ تصميم تقرير", d.TableId, null, newValues: new { Design = d.Name, Scope = d.Scope.ToString(), d.Version }, source: "التقارير");
        return d;
    }

    public ReportDesignDoc SaveAs(UserSession s, ReportDesignDoc d, string name, DesignScope scope)
    {
        var copy = Json.Deserialize<ReportDesignDoc>(Json.Serialize(d));
        copy.Id = Domain.Ids.New(); copy.Name = string.IsNullOrWhiteSpace(name) ? d.Name : name.Trim(); copy.Scope = scope; copy.IsDefault = false; copy.SharedWith = [];
        copy.OwnerId = scope == DesignScope.Personal ? s.User.Id : null;
        return scope == DesignScope.Global ? SaveGlobal(s, copy, "نسخة") : Save(s, copy, $"نسخة من «{d.Name}»");
    }

    public ReportDesignDoc CopyToPersonal(UserSession s, string id) =>
        SaveAs(s, Get(s, id) ?? throw new HudHudException(ErrorCategory.NotFound, "التصميم غير موجود."), (Get(s, id)!.Name) + " (نسختي)", DesignScope.Personal);

    public void Rename(UserSession s, string id, string name)
    {
        var d = Get(s, id) ?? throw new HudHudException(ErrorCategory.NotFound, "التصميم غير موجود.");
        Demand(CanEdit(s, d), s, "إعادة تسمية هذا التصميم");
        if (string.IsNullOrWhiteSpace(name)) throw new HudHudException(ErrorCategory.Validation, "الاسم مطلوب.");
        d.Name = name.Trim();
        Save(s, d, "إعادة تسمية");
    }

    public void MoveToFolder(UserSession s, string id, string folder)
    {
        var d = Get(s, id) ?? throw new HudHudException(ErrorCategory.NotFound, "التصميم غير موجود.");
        Demand(CanEdit(s, d), s, "نقل هذا التصميم");
        d.Folder = (folder ?? "").Trim();
        Save(s, d, "نقل إلى مجلد");
    }

    public void Delete(UserSession s, string id)
    {
        var d = Get(s, id) ?? throw new HudHudException(ErrorCategory.NotFound, "التصميم غير موجود.");
        Demand(CanEdit(s, d), s, "حذف هذا التصميم");
        if (d.Scope == DesignScope.Global) { using var pc = new SqliteDb(PlatformDb).Open(); pc.Execute("UPDATE report_templates SET deleted = 1 WHERE id = @id", new { id }); }
        else { using var c = Db.Open(); c.Execute("UPDATE _hh_report_designs SET deleted = 1, updated_at = @at, updated_by = @by WHERE id = @id", new { id, at = DateTime.UtcNow.ToString("o"), by = s.UserName }); }
        _sys.Audit.Write(s, "حذف تصميم تقرير", d.TableId, null, oldValues: new { Design = d.Name, Scope = d.Scope.ToString() }, source: "التقارير");
    }

    public List<(int Version, DateTime At, string? By, string? Note)> Versions(UserSession s, string id)
    {
        var d = Get(s, id) ?? throw new HudHudException(ErrorCategory.NotFound, "التصميم غير موجود.");
        if (d.Scope == DesignScope.Global)
        {
            using var pc = new SqliteDb(PlatformDb).Open();
            return pc.Query<(long, string, string?)>("SELECT version, created_at, created_by FROM report_template_versions WHERE template_id = @id ORDER BY version DESC", new { id })
                .Select(v => ((int)v.Item1, DateTime.Parse(v.Item2, null, global::System.Globalization.DateTimeStyles.RoundtripKind), v.Item3, (string?)null)).ToList();
        }
        using var c = Db.Open();
        return c.Query<(long, string, string?, string?)>("SELECT version, created_at, created_by, note FROM _hh_report_design_versions WHERE design_id = @id ORDER BY version DESC", new { id })
            .Select(v => ((int)v.Item1, DateTime.Parse(v.Item2, null, global::System.Globalization.DateTimeStyles.RoundtripKind), v.Item3, v.Item4)).ToList();
    }

    /// <summary>Restores an older version as a NEW version (history is never rewritten).</summary>
    public ReportDesignDoc Restore(UserSession s, string id, int version)
    {
        var d = Get(s, id) ?? throw new HudHudException(ErrorCategory.NotFound, "التصميم غير موجود.");
        Demand(CanEdit(s, d), s, "استعادة إصدار من هذا التصميم");
        string? json;
        if (d.Scope == DesignScope.Global) { using var pc = new SqliteDb(PlatformDb).Open(); json = pc.ExecuteScalar<string?>("SELECT json FROM report_template_versions WHERE template_id = @id AND version = @version", new { id, version }); }
        else { using var c = Db.Open(); json = c.ExecuteScalar<string?>("SELECT json FROM _hh_report_design_versions WHERE design_id = @id AND version = @version", new { id, version }); }
        if (json is null) throw new HudHudException(ErrorCategory.NotFound, "الإصدار غير موجود.");
        var old = Json.Deserialize<ReportDesignDoc>(json);
        old.Id = d.Id; old.Scope = d.Scope; old.OwnerId = d.OwnerId;
        return Save(s, old, $"استعادة الإصدار {version}");
    }

    // ------------------------------------------------------------------ defaults
    public void SetDefault(UserSession s, string id)
    {
        var d = Get(s, id) ?? throw new HudHudException(ErrorCategory.NotFound, "التصميم غير موجود.");
        var key = d.ReportId ?? d.TableId ?? "";
        if (d.Scope == DesignScope.Personal)
        {
            _sys.Users.SetPreference(s, "report.default:" + key, d.Id);
            return;
        }
        Demand(CanManageSystem(s), s, "تعيين التصميم الافتراضي للنظام");
        using var c = Db.Open();
        using var tx = c.BeginTransaction();
        c.Execute("UPDATE _hh_report_designs SET is_default = 0 WHERE scope = 'System' AND COALESCE(report_id, table_id) = @key", new { key }, tx);
        c.Execute("UPDATE _hh_report_designs SET is_default = 1 WHERE id = @id", new { id }, tx);
        tx.Commit();
    }

    /// <summary>The user's personal default for a report, else the system default, else null (legacy rendering).</summary>
    public ReportDesignDoc? DefaultFor(UserSession s, string reportOrTableId)
    {
        var pid = _sys.Users.GetPreference(s, "report.default:" + reportOrTableId);
        if (pid is not null)
            try { if (Get(s, pid) is { } p) return p; } catch (HudHudException) { /* revoked or deleted: fall back */ }
        using var c = Db.Open();
        var row = c.QueryFirstOrDefault<Row>($"SELECT {Cols} FROM _hh_report_designs WHERE deleted = 0 AND scope = 'System' AND COALESCE(report_id, table_id) = @key ORDER BY is_default DESC, updated_at DESC LIMIT 1", new { key = reportOrTableId });
        var d = row is null ? null : FromRow(row);
        return d is not null && CanView(s, d) ? d : null;
    }

    // ------------------------------------------------------------------ legacy migration
    /// <summary>
    /// Converts a legacy <see cref="ReportDef"/> into a system design. The original definition is written to
    /// Reports/_layout-backup/{id}_{timestamp}.json (with SHA-256) BEFORE conversion and is never modified,
    /// so the classic renderer keeps working. Idempotent: an existing migrated design is returned.
    /// </summary>
    public ReportDesignDoc MigrateLegacy(UserSession s, string reportId, bool asPersonal = false)
    {
        var r = _sys.Context.Design.Report(reportId) ?? throw new HudHudException(ErrorCategory.NotFound, "التقرير غير موجود.");
        if (!s.CanRunReport(r.Id)) throw s.Deny($"لا تملك صلاحية تشغيل التقرير «{r}».");
        var scope = asPersonal || !CanManageSystem(s) ? DesignScope.Personal : DesignScope.System;
        var existing = List(s, includeGlobal: false).FirstOrDefault(d => d.ReportId == r.Id && d.Layout.MigratedFrom == r.Id && d.Scope == scope);
        if (existing is not null) return existing;
        BackupLegacy(r);
        var t = _sys.Context.Design.Table(r.TableId) ?? throw new HudHudException(ErrorCategory.NotFound, "جدول التقرير غير موجود.");
        var doc = new ReportDesignDoc
        {
            Name = r.ToString(), Scope = scope, ReportId = r.Id, TableId = t.Id, Folder = "تقارير محوّلة",
            Layout = LegacyConverter.Convert(r, t, _sys.Context.Display), Description = "حُوِّل تلقائياً من التقرير الكلاسيكي (الأصل محفوظ دون تعديل)."
        };
        return Save(s, doc, "تحويل من التقرير الكلاسيكي");
    }

    public string BackupLegacy(ReportDef r)
    {
        var dir = Path.Combine(_sys.Context.Paths.Reports, "_layout-backup");
        Directory.CreateDirectory(dir);
        var json = Json.Serialize(r);
        var path = Path.Combine(dir, $"{r.Id}_{DateTime.UtcNow:yyyyMMddHHmmssfff}.json");
        File.WriteAllText(path, json, new UTF8Encoding(false));
        File.WriteAllText(path + ".sha256", Sha(json) + "  " + Path.GetFileName(path) + "\n");
        return path;
    }

    // ------------------------------------------------------------------ import / export
    private sealed class Package
    {
        public string Format { get; set; } = "HudHud360.ReportDesign";
        public int Version { get; set; } = 1;
        public ReportDesignDoc Design { get; set; } = new();
        public Dictionary<string, string> Resources { get; set; } = [];
        public string Sha256 { get; set; } = "";
    }

    /// <summary>Writes a self-contained .hhreport file (JSON + embedded images + checksum). No data rows are exported.</summary>
    public string Export(UserSession s, string id, string path)
    {
        var d = Get(s, id) ?? throw new HudHudException(ErrorCategory.NotFound, "التصميم غير موجود.");
        var p = new Package { Design = d };
        foreach (var rid in ResourceIds(d.Layout)) if (Resource(rid) is { } bytes) p.Resources[rid] = Convert.ToBase64String(bytes);
        p.Sha256 = Sha(Json.Serialize(p.Design, indented: false));
        File.WriteAllText(path, Json.Serialize(p), new UTF8Encoding(false));
        return path;
    }

    public ReportDesignDoc Import(UserSession s, string path, DesignScope scope)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length > 50 * 1024 * 1024) throw new HudHudException(ErrorCategory.Validation, "ملف التصميم غير موجود أو أكبر من 50 ميجابايت.");
        Package p;
        try { p = Json.Deserialize<Package>(File.ReadAllText(path)); }
        catch (global::System.Text.Json.JsonException) { throw new HudHudException(ErrorCategory.Validation, $"ملف التصميم تالف أو ليس من {Brand.Name}."); }
        if (p.Format != "HudHud360.ReportDesign") throw new HudHudException(ErrorCategory.Validation, $"الملف ليس تصميم تقرير لـ{Brand.Name}.");
        if (!string.IsNullOrEmpty(p.Sha256) && Sha(Json.Serialize(p.Design, indented: false)) != p.Sha256) throw new HudHudException(ErrorCategory.Integrity, "فشل التحقق من سلامة ملف التصميم (تم تعديله).");
        var map = new Dictionary<string, string>();
        foreach (var (rid, b64) in p.Resources)
        {
            var bytes = Convert.FromBase64String(b64);
            map[rid] = AddResource(s, bytes, "مستورد");
        }
        var d = p.Design;
        Remap(d.Layout, map);
        if (d.TableId is not null && _sys.Context.Design.Table(d.TableId) is null)
        {
            // template from another system: keep the layout, drop the data binding (user picks a table)
            d.TableId = null; d.Layout.Data.TableId = null; d.ReportId = null; d.Layout.Data.ReportId = null;
        }
        d.Id = Domain.Ids.New(); d.Scope = scope; d.IsDefault = false; d.Name = d.Name + " (مستورد)";
        return scope == DesignScope.Global ? SaveGlobal(s, d, "استيراد") : Save(s, d, "استيراد");
    }

    public static IEnumerable<string> ResourceIds(ReportLayout l)
    {
        var ids = new HashSet<string>();
        foreach (var e in l.AllElements)
        {
            if (!string.IsNullOrWhiteSpace(e.Resource) && e.Resource != "logo") ids.Add(e.Resource!);
            if (e.Signature?.ImageResource is { Length: > 0 } sr) ids.Add(sr);
        }
        foreach (var w in l.Watermarks) if (w.ImageResource is { Length: > 0 } wr) ids.Add(wr);
        if (l.Theme.LogoResourceId is { Length: > 0 } lr && lr != "logo") ids.Add(lr);
        return ids;
    }

    private static void Remap(ReportLayout l, Dictionary<string, string> map)
    {
        string? M(string? id) => id is not null && map.TryGetValue(id, out var n) ? n : id;
        foreach (var e in l.AllElements) { e.Resource = M(e.Resource); if (e.Signature is { } sg) sg.ImageResource = M(sg.ImageResource); }
        foreach (var w in l.Watermarks) w.ImageResource = M(w.ImageResource);
        l.Theme.LogoResourceId = M(l.Theme.LogoResourceId);
    }

    // ------------------------------------------------------------------ resources
    public string AddResource(UserSession s, string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) throw new HudHudException(ErrorCategory.NotFound, "الملف غير موجود.");
        if (fi.Length > ResourceStore.MaxBytes) throw new HudHudException(ErrorCategory.Validation, "حجم الصورة يتجاوز 10 ميجابايت.");
        return AddResource(s, File.ReadAllBytes(path), fi.Name);
    }

    public string AddResource(UserSession s, byte[] bytes, string name)
    {
        Demand(CanDesignPersonal(s), s, "إضافة صور إلى التصاميم");
        var mime = ResourceStore.Kind(bytes) ?? throw new HudHudException(ErrorCategory.Validation, "نوع الصورة غير مدعوم (PNG أو JPEG أو GIF أو BMP).");
        if (bytes.Length > ResourceStore.MaxBytes) throw new HudHudException(ErrorCategory.Validation, "حجم الصورة يتجاوز 10 ميجابايت.");
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var id = "img_" + sha[..24];
        using var c = Db.Open();
        c.Execute("INSERT OR IGNORE INTO _hh_report_resources(id, name, mime, sha256, size, data, created_by, created_at) VALUES (@id, @name, @mime, @sha, @size, @bytes, @by, @at)",
            new { id, name, mime, sha, size = bytes.Length, bytes, by = s.UserName, at = DateTime.UtcNow.ToString("o") });
        return id;
    }

    public byte[]? Resource(string id)
    {
        using var c = Db.Open();
        var row = c.QueryFirstOrDefault<(byte[] Data, string Sha)>("SELECT data, sha256 FROM _hh_report_resources WHERE id = @id", new { id });
        if (row.Data is null) return null;
        // integrity: a tampered blob is not drawn
        return Convert.ToHexString(SHA256.HashData(row.Data)).Equals(row.Sha, StringComparison.OrdinalIgnoreCase) ? row.Data : null;
    }

    public List<(string Id, string Name, long Size)> Resources()
    {
        using var c = Db.Open();
        return c.Query<(string, string, long)>("SELECT id, name, size FROM _hh_report_resources ORDER BY created_at DESC").ToList();
    }

    public IImageResolver Images() => new Resolver(this, _sys.Context.Paths.Logo);

    private sealed class Resolver(ReportLibrary lib, string logoPath) : IImageResolver
    {
        public byte[]? Resource(string id) => lib.Resource(id);
        public byte[]? Logo()
        {
            if (!File.Exists(logoPath)) return null;
            var b = File.ReadAllBytes(logoPath);
            return ResourceStore.IsSupportedImage(b) ? b : null;
        }
    }

    // ------------------------------------------------------------------ settings: template visibility, print preferences
    public HashSet<string> HiddenTemplates()
    {
        using var c = Db.Open();
        var v = c.ExecuteScalar<string?>("SELECT value FROM _hh_report_settings WHERE key = 'hidden_templates'");
        return v is null ? [] : [.. Json.Deserialize<List<string>>(v)];
    }

    public void SetTemplateVisible(UserSession s, string key, bool visible)
    {
        Demand(CanManageSystem(s), s, "التحكم في القوالب الظاهرة");
        var set = HiddenTemplates();
        if (visible) set.Remove(key); else set.Add(key);
        using var c = Db.Open();
        c.Execute("INSERT INTO _hh_report_settings(key, value) VALUES ('hidden_templates', @v) ON CONFLICT(key) DO UPDATE SET value = @v", new { v = Json.Serialize(set.ToList(), false) });
    }

    /// <summary>Organisation name shown by {org} (system-level report setting; defaults to the system name).</summary>
    public string Organization()
    {
        using var c = Db.Open();
        return c.ExecuteScalar<string?>("SELECT value FROM _hh_report_settings WHERE key = 'organization'") ?? _sys.Context.Info.Name;
    }

    public void SetOrganization(UserSession s, string name)
    {
        Demand(CanManageSystem(s), s, "تعديل اسم الجهة في التقارير");
        using var c = Db.Open();
        c.Execute("INSERT INTO _hh_report_settings(key, value) VALUES ('organization', @v) ON CONFLICT(key) DO UPDATE SET value = @v", new { v = (name ?? "").Trim() });
    }

    public PrintPreferences PrintPrefs(UserSession s, string designId)
    {
        var v = _sys.Users.GetPreference(s, "print:" + designId) ?? _sys.Users.GetPreference(s, "print:*");
        try { return v is null ? new PrintPreferences() : Json.Deserialize<PrintPreferences>(v); }
        catch (HudHudException) { return new PrintPreferences(); }
    }

    public void SavePrintPrefs(UserSession s, string designId, PrintPreferences p)
    {
        _sys.Users.SetPreference(s, "print:" + designId, Json.Serialize(p, false));
        _sys.Users.SetPreference(s, "print:*", Json.Serialize(p, false));
    }

    // ------------------------------------------------------------------ global templates (platform DB)
    private string PlatformDb => _platformDb ?? throw new HudHudException(ErrorCategory.Validation, "القوالب العامة غير متاحة في هذا السياق.");

    private sealed record GRow(string id, string name, string folder, string json, long version, long visible, string shared_with, string? created_by, string created_at, string? updated_by, string updated_at);

    public List<ReportDesignDoc> GlobalTemplates(UserSession s)
    {
        if (_platformDb is null || !File.Exists(_platformDb)) return [];
        using var c = new SqliteDb(_platformDb).Open();
        return c.Query<GRow>("SELECT id, name, folder, json, version, visible, shared_with, created_by, created_at, updated_by, updated_at FROM report_templates WHERE deleted = 0 ORDER BY folder, name")
            .Select(r =>
            {
                var d = Json.Deserialize<ReportDesignDoc>(r.json);
                d.Id = r.id; d.Name = r.name; d.Folder = r.folder; d.Scope = DesignScope.Global; d.Version = (int)r.version; d.Visible = r.visible != 0;
                d.SharedWith = Json.Deserialize<List<string>>(r.shared_with); d.IsTemplate = true;
                d.CreatedAt = DateTime.Parse(r.created_at, null, global::System.Globalization.DateTimeStyles.RoundtripKind);
                d.UpdatedAt = DateTime.Parse(r.updated_at, null, global::System.Globalization.DateTimeStyles.RoundtripKind);
                return d;
            })
            .Where(d => CanView(s, d)).ToList();
    }

    public ReportDesignDoc SaveGlobal(UserSession s, ReportDesignDoc d, string? note = null)
    {
        Demand(CanManageGlobal(s), s, "إدارة القوالب العامة (لمدير المنصة فقط)");
        Validate(d);
        d.Scope = DesignScope.Global; d.IsTemplate = true; d.OwnerId = s.PlatformAccountId;
        // a global template is data-neutral: it never carries a system-specific table/report binding
        d.TableId = null; d.ReportId = null; d.Layout.Data.TableId = null; d.Layout.Data.ReportId = null; d.Layout.Data.Filter = null; d.Layout.Data.Parameters = [];
        // images travel with the template (ids are content hashes, identical in every system)
        var embedded = new Dictionary<string, string>();
        foreach (var rid in ResourceIds(d.Layout))
            if (Resource(rid) is { } bytes) embedded[rid] = Convert.ToBase64String(bytes);
            else if (d.EmbeddedResources?.TryGetValue(rid, out var prev) == true) embedded[rid] = prev;
        d.EmbeddedResources = embedded.Count == 0 ? null : embedded;
        using var c = new SqliteDb(PlatformDb).Open();
        var cur = c.ExecuteScalar<long?>("SELECT version FROM report_templates WHERE id = @Id", new { d.Id });
        d.Version = (int)(cur ?? 0) + 1;
        d.UpdatedAt = DateTime.UtcNow; d.UpdatedBy = s.UserName;
        if (cur is null) { d.CreatedAt = d.UpdatedAt; d.CreatedBy = s.UserName; }
        var json = Json.Serialize(d, indented: false);
        using var tx = c.BeginTransaction();
        c.Execute("""
            INSERT INTO report_templates(id, name, folder, json, version, visible, shared_with, created_by, created_at, updated_by, updated_at)
            VALUES (@Id, @Name, @Folder, @json, @Version, @Vis, @sh, @CreatedBy, @Ca, @UpdatedBy, @Ua)
            ON CONFLICT(id) DO UPDATE SET name=@Name, folder=@Folder, json=@json, version=@Version, visible=@Vis, shared_with=@sh, updated_by=@UpdatedBy, updated_at=@Ua
            """, new { d.Id, d.Name, d.Folder, json, d.Version, Vis = d.Visible ? 1 : 0, sh = Json.Serialize(d.SharedWith, false), d.CreatedBy, Ca = d.CreatedAt.ToString("o"), d.UpdatedBy, Ua = d.UpdatedAt.ToString("o") }, tx);
        c.Execute("INSERT INTO report_template_versions(template_id, version, json, sha256, created_at, created_by) VALUES (@id, @v, @json, @sha, @at, @by)",
            new { id = d.Id, v = d.Version, json, sha = Sha(json), at = DateTime.UtcNow.ToString("o"), by = s.UserName }, tx);
        tx.Commit();
        return d;
    }

    /// <summary>Shares a global template with platform accounts ("*" = everyone). Platform administrators only.</summary>
    public void ShareGlobal(UserSession s, string id, IEnumerable<string> accountIds, bool visible = true)
    {
        Demand(CanManageGlobal(s), s, "مشاركة القوالب العامة");
        var d = GlobalTemplates(s).FirstOrDefault(x => x.Id == id) ?? throw new HudHudException(ErrorCategory.NotFound, "القالب غير موجود.");
        d.SharedWith = accountIds.Distinct().ToList(); d.Visible = visible;
        SaveGlobal(s, d, "مشاركة");
    }

    /// <summary>Creates a personal or system design from a global template (the template itself is never changed).</summary>
    public ReportDesignDoc UseTemplate(UserSession s, string templateId, string tableId, DesignScope scope)
    {
        var t = GlobalTemplates(s).FirstOrDefault(x => x.Id == templateId) ?? throw s.Deny("القالب غير متاح لك.");
        var table = _sys.Context.Design.Table(tableId) ?? throw new HudHudException(ErrorCategory.NotFound, "الجدول غير موجود.");
        var copy = Json.Deserialize<ReportDesignDoc>(Json.Serialize(t));
        copy.Id = Domain.Ids.New(); copy.Scope = scope; copy.IsTemplate = false; copy.SharedWith = []; copy.TableId = table.Id; copy.Layout.Data.TableId = table.Id;
        foreach (var (rid, b64) in copy.EmbeddedResources ?? [])
            if (Resource(rid) is null) AddResource(s, Convert.FromBase64String(b64), "من قالب عام");
        copy.EmbeddedResources = null;
        ReportTemplates.Rebind(copy.Layout, table);
        return Save(s, copy, $"من القالب العام «{t.Name}»");
    }

    // ------------------------------------------------------------------ helpers
    public static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    public static void Validate(ReportDesignDoc d)
    {
        if (string.IsNullOrWhiteSpace(d.Name)) throw new HudHudException(ErrorCategory.Validation, "اسم التصميم مطلوب.");
        if (d.Name.Length > 150) throw new HudHudException(ErrorCategory.Validation, "اسم التصميم طويل جداً.");
        var errors = LayoutValidator.Errors(d.Layout).ToList();
        if (errors.Count > 0) throw new HudHudException(ErrorCategory.Validation, "التصميم غير صالح:\n• " + string.Join("\n• ", errors.Take(8)));
    }
}
