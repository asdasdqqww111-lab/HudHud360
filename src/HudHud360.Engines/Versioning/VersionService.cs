using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Schema;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.System;
using HudHud360.Security;

namespace HudHud360.Engines.Versioning;

public sealed class DesignVersion
{
    public long Id { get; set; }
    public int VersionNo { get; set; }
    public string Name { get; set; } = "";
    public string? Notes { get; set; }
    public string CreatedAt { get; set; } = "";
    public string? CreatedBy { get; set; }
    public string Sha256 { get; set; } = "";
    public string Kind { get; set; } = "manual";
    public string KindName => Kind switch { "auto" => "تلقائي", "before-restore" => "قبل الاستعادة", "publish" => "نشر", _ => "يدوي" };
}

public sealed record DesignChange(string Area, string Kind, string Description);

/// <summary>Design versioning (structure only – user data is never part of a design version).</summary>
public sealed class VersionService(SystemContext ctx, AuditService audit)
{
    public DesignVersion Create(UserSession s, string name, string? notes = null, string kind = "manual") =>
        ctx.Invoke("versions",s,()=>CreateCore(s,name,notes,kind));
    private DesignVersion CreateCore(UserSession s, string name, string? notes, string kind)
    {
        s.Demand(SystemPermission.Design);
        if (string.IsNullOrWhiteSpace(name)) throw new HudHudException(ErrorCategory.Validation, "اسم الإصدار مطلوب.");
        var json = Json.Serialize(ctx.Design, false);
        var v = new DesignVersion { VersionNo = ctx.DesignVersion, Name = name.Trim(), Notes = notes, CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), CreatedBy = s.UserName, Sha256 = SystemContext.Sha256(json), Kind = kind };
        using (var c = ctx.Db.Open())
        {
            v.Id = c.ExecuteScalar<long>("INSERT INTO _hh_versions(version_no, name, notes, created_at, created_by, design_json, sha256, kind) VALUES (@VersionNo, @Name, @Notes, @CreatedAt, @CreatedBy, @json, @Sha256, @Kind); SELECT last_insert_rowid();",
                new { v.VersionNo, v.Name, v.Notes, v.CreatedAt, v.CreatedBy, json, v.Sha256, v.Kind });
        }
        Directory.CreateDirectory(ctx.Paths.Versions);
        File.WriteAllText(Path.Combine(ctx.Paths.Versions, $"v{v.Id:0000}_design{v.VersionNo}.json"), Json.Serialize(ctx.Design));
        audit.Write(s, "إنشاء إصدار تصميم", newValues: new { v.Id, v.Name, v.VersionNo, v.Kind }, source: "إدارة الإصدارات");
        return v;
    }

    public List<DesignVersion> List()
    {
        using var c = ctx.Db.Open();
        return c.Query<DesignVersion>("SELECT id AS Id, version_no AS VersionNo, name AS Name, notes AS Notes, created_at AS CreatedAt, created_by AS CreatedBy, sha256 AS Sha256, kind AS Kind FROM _hh_versions ORDER BY id DESC").ToList();
    }

    public SystemDesign Load(long id)
    {
        using var c = ctx.Db.Open();
        var row = c.QueryFirstOrDefault<(string Json, string Sha)?>("SELECT design_json, sha256 FROM _hh_versions WHERE id = @id", new { id })
            ?? throw new HudHudException(ErrorCategory.NotFound, "الإصدار غير موجود.");
        if (!string.Equals(SystemContext.Sha256(row.Json), row.Sha, StringComparison.OrdinalIgnoreCase))
            throw new HudHudException(ErrorCategory.Integrity, "بصمة الإصدار لا تطابق محتواه؛ قد يكون الإصدار تالفاً.");
        return Json.Deserialize<SystemDesign>(row.Json);
    }

    /// <summary>Preview of what restoring a version would change in the database structure.</summary>
    public MigrationPlan PreviewRestore(long id) => ctx.Schema.Plan(Load(id));

    /// <summary>Restores a design version. A safety version of the current design is saved first. Data is never dropped (removed items are retired).</summary>
    public MigrationPlan Restore(UserSession s, long id, MigrationPlan? approvedPlan = null)
    {
        s.Demand(SystemPermission.Design);
        var design = Load(id);
        Create(s, $"قبل استعادة الإصدار {id}", "نسخة أمان تلقائية", "before-restore");
        var plan = ctx.SaveDesign(design, s, true, approvedPlan);
        audit.Write(s, "استعادة إصدار تصميم", newValues: new { VersionId = id, plan.Summary }, source: "إدارة الإصدارات");
        return plan;
    }

    public void Delete(UserSession s, long id)
    {
        s.Demand(SystemPermission.Design);
        using var c = ctx.Db.Open();
        if (c.Execute("DELETE FROM _hh_versions WHERE id = @id", new { id }) == 0) throw new HudHudException(ErrorCategory.NotFound, "الإصدار غير موجود.");
        audit.Write(s, "حذف إصدار تصميم", newValues: new { VersionId = id }, source: "إدارة الإصدارات");
    }

    public static List<DesignChange> Compare(SystemDesign from, SystemDesign to)
    {
        var list = new List<DesignChange>();
        void Diff<T>(string area, IEnumerable<T> a, IEnumerable<T> b, Func<T, string> id, Func<T, string> name, Func<T, string>? fingerprint = null)
        {
            var am = a.ToDictionary(id); var bm = b.ToDictionary(id);
            foreach (var x in bm.Keys.Except(am.Keys)) list.Add(new(area, "إضافة", name(bm[x])));
            foreach (var x in am.Keys.Except(bm.Keys)) list.Add(new(area, "حذف", name(am[x])));
            foreach (var x in am.Keys.Intersect(bm.Keys))
            {
                var fa = fingerprint?.Invoke(am[x]) ?? Json.Serialize(am[x], false);
                var fb = fingerprint?.Invoke(bm[x]) ?? Json.Serialize(bm[x], false);
                if (fa != fb) list.Add(new(area, "تعديل", name(am[x]) == name(bm[x]) ? name(bm[x]) : $"{name(am[x])} ← {name(bm[x])}"));
            }
        }
        Diff("الجداول", from.Tables, to.Tables, t => t.Id, t => t.DisplayName, t => $"{t.Name}|{t.DisplayName}|{t.DisplayFieldId}|{Json.Serialize(t.Indexes, false)}");
        foreach (var t in to.Tables.Where(t => from.Table(t.Id) is not null))
            Diff($"حقول «{t.DisplayName}»", from.Table(t.Id)!.Fields, t.Fields, f => f.Id, f => f.DisplayName);
        Diff("العلاقات", from.Relations, to.Relations, r => r.Id, r => r.DisplayName);
        Diff("الشاشات", from.Screens, to.Screens, x => x.Id, x => x.ToString());
        Diff("النماذج", from.Forms, to.Forms, x => x.Id, x => x.ToString());
        Diff("التقارير", from.Reports, to.Reports, x => x.Id, x => x.ToString());
        Diff("القواعد", from.Rules, to.Rules, x => x.Id, x => x.Name);
        Diff("سير العمل", from.Workflows, to.Workflows, x => x.Id, x => x.Name);
        Diff("العمليات المعقدة", from.ComplexOperations, to.ComplexOperations, x => x.OperationId, x => x.Name);
        Diff("مخططات الكتل", from.BlockGraphs, to.BlockGraphs, x => x.Id, x => x.Name);
        if (Json.Serialize(from.Navigation, false) != Json.Serialize(to.Navigation, false)) list.Add(new("التنقل", "تعديل", "القائمة الرئيسية"));
        if (Json.Serialize(from.Theme, false) != Json.Serialize(to.Theme, false)) list.Add(new("المظهر", "تعديل", to.Theme.Name));
        if (Json.Serialize(from.Settings, false) != Json.Serialize(to.Settings, false)) list.Add(new("الإعدادات", "تعديل", "إعدادات النظام"));
        return list;
    }
}
