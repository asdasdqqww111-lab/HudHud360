using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Design;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Templates;
using HudHud360.Engines.Versioning;

namespace HudHud360.Tests;

/// <summary>The five acceptance scenarios from the specification, executed end-to-end against the real engines.</summary>
[Trait("Category", "IntegrationTests")]
public class AcceptanceScenarioTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    [Fact]
    public void Scenario1_create_system_end_to_end()
    {
        var (info, sys, admin) = _env.NewSystem("نظام المبيعات");
        TestEnv.AddCustomers(sys, admin);
        var D = sys.Context.Design;
        Assert.NotEmpty(D.Screens);
        Assert.NotEmpty(D.Forms);
        Assert.NotEmpty(D.Reports);
        Assert.NotEmpty(D.Navigation);
        Assert.True(File.Exists(Path.Combine(sys.Context.Paths.Root, "System.db")));
        Assert.True(File.Exists(Path.Combine(sys.Context.Paths.Root, "System.json")));
        foreach (var sub in new[] { "Attachments", "Reports", "Backups", "Exports", "Logs", "Versions" })
            Assert.True(Directory.Exists(Path.Combine(sys.Context.Paths.Root, sub)), sub);
        Assert.Contains(_env.Platform.Systems(_env.PlatformAdmin), s => s.SystemId == info.SystemId && s.Name == "نظام المبيعات");
        Assert.DoesNotContain(info.Name, info.SystemId);
    }

    [Fact]
    public void Scenario2_runtime_data_persists_after_close_and_reopen()
    {
        var (info, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        for (var i = 1; i <= 25; i++) sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = $"عميل {i}", ["Balance"] = i * 10 });
        _env.Close(sys);
        var (sys2, admin2) = _env.Open(info.SystemId);
        var t2 = sys2.Context.Design.Table("Customers")!;
        var page = sys2.Records.List(admin2, new RecordQuery { Table = t2, Limit = 10, Offset = 10, Sort = [new Domain.Logic.SortSpec { Path = "Balance", Descending = true }] });
        Assert.Equal(25, page.Total);
        Assert.Equal(10, page.Rows.Count);
        Assert.Equal(150m, Convert.ToDecimal(page.Rows[0]["Balance"]));
    }

    [Fact]
    public void Scenario3_second_system_is_fully_isolated()
    {
        var (a, sysA, adminA) = _env.NewSystem("النظام أ");
        var (b, sysB, adminB) = _env.NewSystem("النظام ب");
        var tA = TestEnv.AddCustomers(sysA, adminA);
        sysA.Records.Save(adminA, tA, null, new Dictionary<string, object?> { ["Name"] = "خاص بـ أ" });
        Assert.NotEqual(a.SystemId, b.SystemId);
        Assert.NotEqual(sysA.Context.Paths.Root, sysB.Context.Paths.Root);
        Assert.Null(sysB.Context.Design.Table("Customers"));
        var tB = TestEnv.AddCustomers(sysB, adminB);
        Assert.Equal(0, sysB.Records.Count(adminB, tB));
        Assert.Equal(1, sysA.Records.Count(adminA, tA));
        sysB.Users.SaveUser(adminB, new Domain.Security.UserAccount { UserName = "onlyB", DisplayName = "ب" }, "User@12345");
        Assert.ThrowsAny<HudHudException>(() => sysA.Login("onlyB", "User@12345"));
    }

    [Fact]
    public void Scenario4_backup_and_restore_with_safety_copy()
    {
        var (info, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "قبل النسخ" });
        var src = Path.Combine(_env.Root, "ملف.txt"); File.WriteAllText(src, "مرفق اختباري");
        var att = sys.Attachments.Add(admin, src, t.Id, 1);
        _env.Close(sys);

        var backup = _env.Platform.Backup(_env.PlatformAdmin, info.SystemId, "manual", password: "Backup#123", note: "اختبار");
        Assert.True(_env.Platform.VerifyBackup(_env.PlatformAdmin, backup.Path, "Backup#123").Ok);

        var (sys2, admin2) = _env.Open(info.SystemId);
        var t2 = sys2.Context.Design.Table("Customers")!;
        sys2.Records.Save(admin2, t2, null, new Dictionary<string, object?> { ["Name"] = "بعد النسخ" });
        var d = sys2.Context.CloneDesign(); DesignOps.AddTable(d, "جدول لاحق", "Later"); sys2.Context.SaveDesign(d, admin2.UserName);
        _env.Close(sys2);

        Assert.ThrowsAny<HudHudException>(() => _env.Platform.Restore(_env.PlatformAdmin, info.SystemId, backup.Path, "wrong"));
        _env.Platform.Restore(_env.PlatformAdmin, info.SystemId, backup.Path, "Backup#123");
        var (sys3, admin3) = _env.Open(info.SystemId);
        var t3 = sys3.Context.Design.Table("Customers")!;
        Assert.Equal(["قبل النسخ"], sys3.Records.List(admin3, new RecordQuery { Table = t3 }).Rows.Select(r => (string)r["Name"]!));
        Assert.Null(sys3.Context.Design.Table("Later"));
        Assert.Equal("مرفق اختباري", File.ReadAllText(sys3.Attachments.Open(admin3, att.Id)));
        Assert.Contains(_env.Platform.Backups(_env.PlatformAdmin, info.SystemId), x => x.Kind == "pre-restore");
        Assert.Empty(_env.Platform.CheckIntegrity(_env.PlatformAdmin, info.SystemId).Problems);
    }

    [Fact]
    public void Scenario5_package_export_and_import_as_new_system()
    {
        var (info, sys, admin) = _env.NewSystem("نظام للنقل");
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "منقول", ["Pin"] = "1111" });
        _env.Close(sys);
        var pkg = Path.Combine(_env.Root, "transfer.hh360");
        _env.Platform.ExportPackage(_env.PlatformAdmin, info.SystemId, pkg, includeData: true, password: "Pkg#12345");
        var meta = _env.Platform.InspectPackage(_env.PlatformAdmin, pkg);
        Assert.True(meta.IncludesData);
        var imported = _env.Platform.ImportPackage(_env.PlatformAdmin, pkg, "نظام مستورد", "Pkg#12345");
        Assert.NotEqual(info.SystemId, imported.SystemId);
        var (sys2, admin2) = _env.Open(imported.SystemId);
        var t2 = sys2.Context.Design.Table("Customers")!;
        var row = sys2.Records.List(admin2, new RecordQuery { Table = t2 }).Rows.Single();
        Assert.Equal("منقول", row["Name"]);
        Assert.Equal("1111", sys2.Records.RevealSecret(admin2, t2, (long)row["id"]!, t2.Field("Pin")!.Id));

        var designOnly = Path.Combine(_env.Root, "design.hh360");
        _env.Platform.ExportPackage(_env.PlatformAdmin, info.SystemId, designOnly, includeData: false);
        // 1.3: a design-only package needs no local administrator any more; the platform administrator opens it with the platform account
        var empty = _env.Platform.ImportPackage(_env.PlatformAdmin, designOnly, "نسخة تصميم فقط");
        var (sys3, admin3) = _env.Open(empty.SystemId);
        Assert.True(admin3.IsPlatformAdmin);
        Assert.Equal(0, sys3.Records.Count(admin3, sys3.Context.Design.Table("Customers")!));
        Assert.DoesNotContain(sys3.Users.Users(), u => u.UserName == "admin");   // no default local admin, no default password
    }
}

[Trait("Category", "IntegrationTests")]
public class PlatformManagementTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    [Fact]
    public void All_templates_build_valid_designs_without_demo_data()
    {
        Assert.True(TemplateCatalog.All.Count >= 20);
        foreach (var tpl in TemplateCatalog.All)
        {
            var (info, sys, admin) = _env.NewSystem(tpl.Name, tpl.Id);
            Assert.NotEmpty(sys.Context.Design.Tables);
            Assert.All(sys.Context.Design.Tables, t => Assert.Equal(0, sys.Records.Count(admin, t)));
            Assert.Empty(sys.Context.Schema.Plan(sys.Context.Design).Steps);
            _env.Close(sys);
        }
    }

    [Fact]
    public void Copy_rename_favorite_and_delete_with_confirmation()
    {
        var (info, sys, admin) = _env.NewSystem("الأصل");
        TestEnv.AddCustomers(sys, admin);
        _env.Close(sys);
        var copy = _env.Platform.CopySystem(_env.PlatformAdmin, info.SystemId, "النسخة");
        _env.Platform.UpdateInfo(_env.PlatformAdmin, copy.SystemId, "النسخة المعدلة", "وصف", "#C9A227", null);
        _env.Platform.SetFavorite(_env.PlatformAdmin, copy.SystemId, true);
        Assert.Contains(_env.Platform.Systems(_env.PlatformAdmin), s => s.SystemId == copy.SystemId && s.Name == "النسخة المعدلة" && s.IsFavorite);
        Assert.ThrowsAny<HudHudException>(() => _env.Platform.DeleteSystem(_env.PlatformAdmin, copy.SystemId, "اسم خاطئ", false));
        _env.Platform.DeleteSystem(_env.PlatformAdmin, copy.SystemId, "النسخة المعدلة", false);
        Assert.DoesNotContain(_env.Platform.Systems(_env.PlatformAdmin), s => s.SystemId == copy.SystemId);
        Assert.Contains(_env.Platform.Systems(_env.PlatformAdmin), s => s.SystemId == info.SystemId);
    }

    [Fact]
    public void Versioning_snapshots_and_restores_design_only()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var v = sys.Versions.Create(admin, "قبل التعديل");
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "بيانات" });
        var d = sys.Context.CloneDesign(); DesignOps.AddTable(d, "مؤقت", "Temp"); sys.Context.SaveDesign(d, admin.UserName);
        Assert.NotEmpty(VersionService.Compare(sys.Versions.Load(v.Id), sys.Context.Design));
        sys.Versions.Restore(admin, v.Id);
        Assert.Equal(1, sys.Records.Count(admin, sys.Context.Design.Table("Customers")!));
        Assert.Null(sys.Context.Design.Table("Temp"));
    }

    [Fact]
    public void Global_search_is_permission_aware()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "مؤسسة الهدهد للتجارة" });
        var hits = sys.Search.Global(admin, "الهدهد");
        Assert.Contains(hits, h => h.TableId == t.Id);
        var role = new Domain.Security.RoleDef { Name = "بلا صلاحيات" };
        sys.Users.SaveRole(admin, role);
        sys.Users.SaveUser(admin, new Domain.Security.UserAccount { UserName = "nobody", DisplayName = "ن", RoleIds = [role.Id] }, "User@12345");
        Assert.Empty(sys.Search.Global(sys.Login("nobody", "User@12345"), "الهدهد"));
    }

    [Fact]
    public void Platform_auto_backup_runs_when_due()
    {
        var (info, sys, admin) = _env.NewSystem("نسخ تلقائي");
        _env.NewSystem("بدون نسخ تلقائي");
        var d = sys.Context.CloneDesign(); d.Settings.AutoBackupHours = 24; sys.Context.SaveDesign(d, admin.UserName);
        _env.Close(sys);
        Assert.Equal(["نسخ تلقائي"], _env.Platform.RunDueAutoBackups(_env.PlatformAdmin));
        Assert.Contains(_env.Platform.Backups(_env.PlatformAdmin, info.SystemId), b => b.Kind == "auto");
        Assert.Empty(_env.Platform.RunDueAutoBackups(_env.PlatformAdmin));
    }
}
