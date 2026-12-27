using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Platform;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Templates;
using Microsoft.EntityFrameworkCore;

namespace HudHud360.Tests;

/// <summary>
/// Template management (1.2): custom template lifecycle (save, rename, duplicate, delete), permanent
/// deletion of shipped built-in templates (tombstones survive a reload and can be restored), independence
/// of systems created from templates, template package export/import, and platform migration v6.
/// Every test drives the secured platform service exactly like the Manager UI does.
/// </summary>
[Trait("Category", "IntegrationTests")]
public class TemplateManagementTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private string CustomId(string rawId) => "custom:" + rawId;

    /// <summary>Creates a system with a Customers table and saves it as a custom template; returns the template id.</summary>
    private string MakeCustomersTemplate(string templateName)
    {
        var (_, sys, admin) = _env.NewSystem("مصدر القالب");
        TestEnv.AddCustomers(sys, admin);
        var id = _env.Platform.SaveSystemAsTemplate(_env.PlatformAdmin, sys, admin, templateName, "قالب اختبار");
        _env.Close(sys);
        return id;
    }

    [Fact]
    public void CustomTemplate_CreateSaveReopen_AndCreateSystem()
    {
        var id = MakeCustomersTemplate("قالب العملاء الأساسي");
        Assert.False(string.IsNullOrWhiteSpace(id));
        Assert.Contains(_env.Platform.CustomTemplates(_env.PlatformAdmin), t => t.Id == id && t.Name == "قالب العملاء الأساسي");

        // resolved again (fresh read from the platform database)
        var (design, _) = _env.Platform.DesignForTemplate(_env.PlatformAdmin, CustomId(id));
        Assert.Contains(design.Tables, t => t.Name == "Customers");

        // a system created from it (raw id path, like the legacy API) opens with the full design
        var (info, sys, _) = _env.NewSystem("نظام من القالب", id);
        Assert.Contains(sys.Context.Design.Tables, t => t.Name == "Customers");
        _env.Close(sys);
        var (reopened, _) = _env.Open(info.SystemId);
        Assert.Contains(reopened.Context.Design.Tables, t => t.Name == "Customers");
    }

    [Fact]
    public void CustomTemplate_RenameDuplicateDelete()
    {
        var id = MakeCustomersTemplate("قالب قابل للإدارة");

        // rename in place: same id, new name
        var renamedId = _env.Platform.RenameTemplate(_env.PlatformAdmin, CustomId(id), "قالب مُعاد تسميته");
        Assert.Equal(id, renamedId);
        Assert.Contains(_env.Platform.CustomTemplates(_env.PlatformAdmin), t => t.Id == id && t.Name == "قالب مُعاد تسميته");

        // duplicate with explicit name: independent copy under a new id
        var copyId = _env.Platform.DuplicateTemplate(_env.PlatformAdmin, CustomId(id), "نسختي الخاصة");
        Assert.NotEqual(id, copyId);
        var customs = _env.Platform.CustomTemplates(_env.PlatformAdmin);
        Assert.Contains(customs, t => t.Id == id);
        Assert.Contains(customs, t => t.Id == copyId && t.Name == "نسختي الخاصة");

        // the copy is fully usable and independent of the original
        var (copyDesign, _) = _env.Platform.DesignForTemplate(_env.PlatformAdmin, CustomId(copyId));
        Assert.Contains(copyDesign.Tables, t => t.Name == "Customers");

        // delete the copy: gone from the list and no longer resolvable; the original stays intact
        _env.Platform.DeleteTemplate(_env.PlatformAdmin, copyId);
        Assert.DoesNotContain(_env.Platform.CustomTemplates(_env.PlatformAdmin), t => t.Id == copyId);
        Assert.Throws<HudHudException>(() => _env.Platform.DesignForTemplate(_env.PlatformAdmin, CustomId(copyId)));
        Assert.Contains(_env.Platform.CustomTemplates(_env.PlatformAdmin), t => t.Id == id);
        var (stillThere, _) = _env.Platform.DesignForTemplate(_env.PlatformAdmin, CustomId(id));
        Assert.Contains(stillThere.Tables, t => t.Name == "Customers");

        // delete the original too
        _env.Platform.DeleteTemplate(_env.PlatformAdmin, CustomId(id));
        Assert.DoesNotContain(_env.Platform.CustomTemplates(_env.PlatformAdmin), t => t.Id == id);
    }

    [Fact]
    public void BuiltInTemplate_PermanentDeleteSurvivesReload_AndRestore()
    {
        var tpl = TemplateCatalog.All.First();
        var admin = _env.PlatformAdmin;

        // a system created from the built-in template BEFORE deletion
        var (info, sysBefore, _) = _env.NewSystem("نظام وُلد من الأساسي", tpl.Id);
        var tableNames = sysBefore.Context.Design.Tables.Select(t => t.Name).ToList();
        Assert.NotEmpty(tableNames);
        _env.Close(sysBefore);

        // permanently delete the built-in template
        _env.Platform.DeleteTemplate(admin, tpl.Id);
        Assert.Contains(tpl.Id, _env.Platform.HiddenTemplates(admin));
        Assert.Throws<HudHudException>(() => _env.Platform.DesignForTemplate(admin, tpl.Id));

        // the tombstone is persisted in the platform database (survives a restart / update)
        var dbPath = new PlatformPaths(_env.Root).PlatformDb;
        using (var db = PlatformDbContext.Create(dbPath))
            Assert.True(db.HiddenTemplates.AsNoTracking().Any(x => x.TemplateId == tpl.Id));

        // the previously created system is completely unaffected: opens with its tables
        var (sysAfter, _) = _env.Open(info.SystemId);
        Assert.Equal(tableNames, sysAfter.Context.Design.Tables.Select(t => t.Name).ToList());
        _env.Close(sysAfter);

        // creating a new system from the deleted template is refused
        Assert.Throws<HudHudException>(() => _env.Platform.CreateSystem(admin,
            new NewSystemRequest { Name = "لا يجب أن يُنشأ", TemplateId = tpl.Id }));

        // explicit restore brings the template back
        _env.Platform.RestoreBuiltInTemplate(admin, tpl.Id);
        Assert.Empty(_env.Platform.HiddenTemplates(admin));
        var (design, _) = _env.Platform.DesignForTemplate(admin, tpl.Id);
        Assert.NotEmpty(design.Tables);
    }

    [Fact]
    public void RenameBuiltIn_MaterializesEditableCopy_AndKeepsBuiltIn()
    {
        var tpl = TemplateCatalog.All[0];
        var admin = _env.PlatformAdmin;

        var newId = _env.Platform.RenameTemplate(admin, tpl.Id, "اسمي الخاص المعدّل");
        Assert.NotEqual(tpl.Id, newId);
        Assert.Contains(_env.Platform.CustomTemplates(admin), t => t.Id == newId && t.Name == "اسمي الخاص المعدّل");

        // the built-in itself is unchanged and still listed/resolvable
        Assert.DoesNotContain(tpl.Id, _env.Platform.HiddenTemplates(admin));
        var (builtIn, _) = _env.Platform.DesignForTemplate(admin, tpl.Id);
        var (copy, _) = _env.Platform.DesignForTemplate(admin, CustomId(newId));
        Assert.Equal(builtIn.Tables.Count, copy.Tables.Count);
        Assert.NotEmpty(copy.Tables);
    }

    [Fact]
    public void SystemCreatedFromTemplate_IsFullyIndependent()
    {
        var id = MakeCustomersTemplate("قالب الاستقلال");
        var admin = _env.PlatformAdmin;

        var (info1, sys1, admin1) = _env.NewSystem("النظام الأول", CustomId(id));
        var customers1 = sys1.Context.Design.Table("Customers")!;
        sys1.Records.Save(admin1, customers1, null, new Dictionary<string, object?> { ["Name"] = "عميل مستقل" });
        Assert.Equal(1, sys1.Records.Count(admin1, customers1));

        // second system from the same template: no shared data, different database folder
        var (info2, sys2, admin2) = _env.NewSystem("النظام الثاني", CustomId(id));
        Assert.NotEqual(info1.StoragePath, info2.StoragePath);
        Assert.Equal(0, sys2.Records.Count(admin2, sys2.Context.Design.Table("Customers")!));

        // editing the second system's design does not leak into the first
        var d2 = sys2.Context.CloneDesign();
        HudHud360.Engines.Design.DesignOps.AddTable(d2, "جدول إضافي", "ExtraOnly");
        sys2.Context.SaveDesign(d2, admin2);
        Assert.Null(sys1.Context.Design.Table("ExtraOnly"));

        _env.Close(sys1);
        _env.Close(sys2);

        // the first system's saved record survived a reopen (data persisted in its own database)
        var (reopened, adminRe) = _env.Open(info1.SystemId);
        Assert.Equal(1, reopened.Records.Count(adminRe, reopened.Context.Design.Table("Customers")!));

        // deleting the template afterwards still leaves both systems untouched
        _env.Platform.DeleteTemplate(admin, id);
        Assert.DoesNotContain(_env.Platform.CustomTemplates(admin), t => t.Id == id);
        var (sys2Again, _) = _env.Open(info2.SystemId);
        Assert.NotNull(sys2Again.Context.Design.Table("ExtraOnly"));
    }

    [Fact]
    public void TemplateExportImport_RoundTrip()
    {
        var id = MakeCustomersTemplate("قالب قابل للتصدير");
        var admin = _env.PlatformAdmin;
        var file = Path.Combine(_env.Root, "tpl-export.hh360");

        _env.Platform.ExportTemplate(admin, CustomId(id), file);
        Assert.True(File.Exists(file));
        Assert.False(_env.Platform.InspectPackage(admin, file).IncludesData);

        // remove the original, then import the package back as a fresh template
        _env.Platform.DeleteTemplate(admin, id);
        Assert.DoesNotContain(_env.Platform.CustomTemplates(admin), t => t.Id == id);

        var importedId = _env.Platform.ImportTemplate(admin, file);
        Assert.NotEqual(id, importedId);
        Assert.Contains(_env.Platform.CustomTemplates(admin), t => t.Id == importedId && t.Name == "قالب قابل للتصدير");

        var (_, sys, _) = _env.NewSystem("نظام المستورد", CustomId(importedId));
        Assert.Contains(sys.Context.Design.Tables, t => t.Name == "Customers");

        // a built-in template can also be exported and imported as an editable custom copy
        var tpl = TemplateCatalog.All[0];
        var builtInFile = Path.Combine(_env.Root, "builtin-export.hh360");
        _env.Platform.ExportTemplate(admin, tpl.Id, builtInFile);
        var importedBuiltIn = _env.Platform.ImportTemplate(admin, builtInFile);
        Assert.Contains(_env.Platform.CustomTemplates(admin), t => t.Id == importedBuiltIn && t.Name == tpl.Name);
    }

    [Fact]
    public void ImportTemplate_RefusesDataPackages()
    {
        var (info, sys, _) = _env.NewSystem("نظام بيانات للتصدير");
        var file = Path.Combine(_env.Root, "data-package.hh360");
        _env.Platform.ExportPackage(_env.PlatformAdmin, info.SystemId, file, includeData: true);
        Assert.True(_env.Platform.InspectPackage(_env.PlatformAdmin, file).IncludesData);
        Assert.Throws<HudHudException>(() => _env.Platform.ImportTemplate(_env.PlatformAdmin, file));
        _env.Close(sys);
    }

    [Fact]
    public void TemplateManagement_RequiresPlatformAdmin()
    {
        var user = _env.NewPlatformUser("ordinaryuser");
        var tpl = TemplateCatalog.All[0];
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.DeleteTemplate(user, tpl.Id));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.RenameTemplate(user, tpl.Id, "محاولة"));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.DuplicateTemplate(user, tpl.Id));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.HiddenTemplates(user));
        // nothing was hidden or changed by the refused attempts
        Assert.Empty(_env.Platform.HiddenTemplates(_env.PlatformAdmin));
        var (design, _) = _env.Platform.DesignForTemplate(_env.PlatformAdmin, tpl.Id);
        Assert.NotEmpty(design.Tables);
    }

    [Fact]
    public void OldPlatformDb_MigratesToHiddenTemplates_WithoutLosingData()
    {
        var dbPath = Path.Combine(_env.Root, "old-platform.db");
        // a version-5 platform database (schema up to report templates) holding real rows
        var db = new SqliteDb(dbPath);
        using (var c = db.Open())
        {
            c.Execute("CREATE TABLE __platform_version (version INTEGER NOT NULL, applied_at TEXT NOT NULL)");
            c.Execute("INSERT INTO __platform_version(version, applied_at) VALUES (5, '2026-01-01T00:00:00Z')");
            c.Execute("CREATE TABLE templates (Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Description TEXT, Category TEXT NOT NULL, Json TEXT NOT NULL, BuiltIn INTEGER NOT NULL, CreatedAt TEXT NOT NULL)");
            c.Execute("INSERT INTO templates(Id, Name, Description, Category, Json, BuiltIn, CreatedAt) VALUES ('t-old', 'قالب قديم', NULL, 'قوالبي', '{}', 0, '2026-01-01 00:00:00')");
            c.Execute("CREATE TABLE settings (Key TEXT PRIMARY KEY, Value TEXT)");
            c.Execute("INSERT INTO settings(Key, Value) VALUES ('theme', 'dark')");
        }

        Assert.Equal(6, PlatformMigrator.LatestVersion);
        PlatformMigrator.Migrate(dbPath);

        // existing rows survive; the new tombstone table exists and is empty
        using (var ctx = PlatformDbContext.Create(dbPath))
        {
            Assert.True(ctx.Templates.AsNoTracking().Any(t => t.Id == "t-old" && t.Name == "قالب قديم"));
            Assert.False(ctx.HiddenTemplates.AsNoTracking().Any());
        }
        var db2 = new SqliteDb(dbPath);
        using var c2 = db2.Open();
        Assert.Equal("dark", c2.ExecuteScalar<string>("SELECT Value FROM settings WHERE Key = 'theme'"));
        Assert.Equal(6, c2.ExecuteScalar<int>("SELECT MAX(version) FROM __platform_version"));
    }
}
