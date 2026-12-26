using ClosedXML.Excel;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Security;
using HudHud360.Reporting.Layout;
using HudHud360.Security;

namespace HudHud360.Tests;

/// <summary>Report permissions (spec §25): enforced before any data is read, for every output; design levels Global / System / Personal.</summary>
[Trait("Category", "SecurityTests")]
public class ReportSecurityTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();
    private PlatformSecurityService Sec => _env.Platform.Security;
    private int _n;

    private sealed record Fx(SystemInfo Info, SystemServices Sys, UserSession Admin, TableDef T, RoleDef Role, PlatformSession User, UserSession Us, ReportLibrary Lib, ReportGenerator Gen);

    private Fx Setup(TablePermission rights, SystemPermission system = SystemPermission.Run, Action<TableAccess, TableDef>? cfg = null, int rows = 6)
    {
        _n++;
        var (info, sys, admin) = _env.NewSystem($"نظام صلاحيات التقارير {_n}");
        var t = TestEnv.AddCustomers(sys, admin);
        for (var i = 1; i <= rows; i++)
            sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = $"عميل {i:D4}", ["Balance"] = 1000m + i, ["Status"] = "نشط", ["Pin"] = $"PIN{i:D4}" });
        var role = new RoleDef { Name = "مستخدم تقارير" };
        role.Permissions.FormatVersion = PermissionSet.CurrentFormat;
        role.Permissions.System = system;
        var ta = new TableAccess { Permissions = rights };
        cfg?.Invoke(ta, t);
        role.Permissions.Tables[t.Id] = ta;
        sys.Users.SaveRole(admin, role);
        var user = _env.NewPlatformUser($"rep{_n}");
        Sec.Assign(_env.PlatformAdmin, user.AccountId, info.SystemId, [role.Id]);
        var lib = new ReportLibrary(sys, _env.Platform.Paths.PlatformDb);
        return new Fx(info, sys, admin, t, role, user, Sec.IssueSystemSession(user, sys), lib, new ReportGenerator(sys, lib));
    }

    private UserSession SecondUser(Fx f, string name)
    {
        var u = _env.NewPlatformUser(name);
        Sec.Assign(_env.PlatformAdmin, u.AccountId, f.Info.SystemId, [f.Role.Id]);
        return Sec.IssueSystemSession(u, f.Sys);
    }

    private static ReportDesignDoc Doc(TableDef t, DesignScope scope = DesignScope.System, string name = "تقرير الأرصدة")
    {
        var l = ReportTemplates.Build("administrative", t, name);
        l.AllElements.First(e => e.Kind == ElementKind.Table).Table!.Columns.Add(new TableColumnSpec { Path = "Pin", Header = "الرقم السري" });
        return new ReportDesignDoc { Name = name, Scope = scope, TableId = t.Id, Layout = l };
    }

    [Fact]
    public void P01_Hidden_and_secret_fields_never_reach_any_output()
    {
        var f = Setup(TablePermission.View | TablePermission.Print | TablePermission.Export, cfg: (ta, t) => ta.Fields[t.Field("Balance")!.Id] = FieldAccess.Hidden);
        var d = Doc(f.T);
        var r = f.Gen.Layout(f.Us, new GenerateRequest { Design = d });
        var text = string.Join("\n", r.AllText);
        Assert.Contains("عميل 0001", text);
        Assert.DoesNotContain("1,001", text);
        Assert.DoesNotContain("1001", text);
        Assert.DoesNotContain("PIN0001", text);
        Assert.Contains(r.Warnings, w => w.Kind == WarningKind.HiddenField);
        var x = f.Gen.Export(f.Us, new GenerateRequest { Design = d, Purpose = OutputPurpose.Xlsx }, Path.Combine(_env.Root, "h.xlsx"));
        using (var wb = new XLWorkbook(x))
        {
            Assert.DoesNotContain(wb.Worksheets.First().CellsUsed(), c => c.GetString() is "الرصيد" or "1001" || c.GetString().StartsWith("PIN", StringComparison.Ordinal));
        }
        var csv = File.ReadAllText(f.Gen.Export(f.Us, new GenerateRequest { Design = d, Purpose = OutputPurpose.Csv }, Path.Combine(_env.Root, "h.csv")));
        Assert.DoesNotContain("1001", csv);
        Assert.DoesNotContain("PIN", csv);
        // even the administrator gets masked secret values in reports
        var ra = f.Gen.Layout(f.Admin, new GenerateRequest { Design = d });
        Assert.DoesNotContain("PIN0001", string.Join("\n", ra.AllText));
    }

    [Fact]
    public void P02_Record_scope_limits_rows_before_generation()
    {
        var f = Setup(TablePermission.View | TablePermission.Add | TablePermission.Print, cfg: (ta, _) => ta.Scope = RecordScope.Own);
        f.Sys.Records.Save(f.Us, f.T, null, new Dictionary<string, object?> { ["Name"] = "سجلي 1", ["Balance"] = 5m });
        f.Sys.Records.Save(f.Us, f.T, null, new Dictionary<string, object?> { ["Name"] = "سجلي 2", ["Balance"] = 7m });
        var r = f.Gen.Layout(f.Us, new GenerateRequest { Design = Doc(f.T) });
        Assert.Equal(2, r.RowCount);
        Assert.DoesNotContain(r.AllText, x => x.StartsWith("عميل ", StringComparison.Ordinal));
        Assert.Contains(r.AllText, x => x.Contains("12.00", StringComparison.Ordinal));        // totals only over permitted rows
    }

    [Fact]
    public void P03_Export_is_blocked_before_generation_while_preview_and_print_follow_their_rights()
    {
        var f = Setup(TablePermission.View | TablePermission.Print);
        var d = Doc(f.T);
        Assert.True(f.Gen.Layout(f.Us, new GenerateRequest { Design = d, Purpose = OutputPurpose.Preview }).RowCount > 0);
        Assert.True(f.Gen.Layout(f.Us, new GenerateRequest { Design = d, Purpose = OutputPurpose.Print }).RowCount > 0);
        foreach (var (purpose, file) in new[] { (OutputPurpose.Pdf, "b.pdf"), (OutputPurpose.Xlsx, "b.xlsx"), (OutputPurpose.Csv, "b.csv") })
        {
            Assert.Throws<PermissionDeniedException>(() => f.Gen.Export(f.Us, new GenerateRequest { Design = d, Purpose = purpose }, Path.Combine(_env.Root, file)));
            Assert.False(File.Exists(Path.Combine(_env.Root, file)));
        }
        var viewOnly = Setup(TablePermission.View);
        Assert.Throws<PermissionDeniedException>(() => viewOnly.Gen.Layout(viewOnly.Us, new GenerateRequest { Design = Doc(viewOnly.T) }));
        Assert.Throws<PermissionDeniedException>(() => viewOnly.Gen.Layout(viewOnly.Us, new GenerateRequest { Design = Doc(viewOnly.T), Purpose = OutputPurpose.Print }));
        var noView = Setup(TablePermission.None);
        Assert.Throws<PermissionDeniedException>(() => noView.Gen.Layout(noView.Us, new GenerateRequest { Design = Doc(noView.T) }));
        // the design canvas never reads records, and a user without View on the table sees no fields
        Assert.DoesNotContain(noView.Gen.DesignView(noView.Admin, Doc(noView.T)).AllText, x => x.StartsWith("عميل ", StringComparison.Ordinal));
    }

    [Fact]
    public void P04_Personal_designs_are_private_and_editing_a_system_design_makes_a_personal_copy()
    {
        var f = Setup(TablePermission.View | TablePermission.Print, SystemPermission.Run | SystemPermission.DesignReports);
        var other = SecondUser(f, "rep_other");
        var mine = f.Lib.Save(f.Us, Doc(f.T, DesignScope.Personal, "تصميمي"));
        Assert.Equal(DesignScope.Personal, mine.Scope);
        Assert.Contains(f.Lib.List(f.Us), d => d.Id == mine.Id);
        Assert.DoesNotContain(f.Lib.List(other), d => d.Id == mine.Id);
        Assert.Throws<PermissionDeniedException>(() => f.Lib.Get(other, mine.Id));
        Assert.Throws<PermissionDeniedException>(() => f.Lib.Delete(other, mine.Id));
        Assert.Throws<PermissionDeniedException>(() => f.Gen.Layout(other, new GenerateRequest { Design = mine }));
        // system design: the user may run it, editing it saves a personal copy and never changes the original
        var sys = f.Lib.Save(f.Admin, Doc(f.T, DesignScope.System, "تصميم النظام"));
        var edited = f.Lib.Get(f.Us, sys.Id)!;
        edited.Layout.Title = "عنواني";
        var copy = f.Lib.Save(f.Us, edited);
        Assert.NotEqual(sys.Id, copy.Id);
        Assert.Equal(DesignScope.Personal, copy.Scope);
        Assert.EndsWith("(نسختي)", copy.Name);
        var original = f.Lib.Get(f.Admin, sys.Id)!;
        Assert.Equal(1, original.Version);
        Assert.NotEqual("عنواني", original.Layout.Title);
        Assert.Throws<PermissionDeniedException>(() => f.Lib.Save(f.Us, Doc(f.T, DesignScope.System, "جديد")));
        Assert.Throws<PermissionDeniedException>(() => f.Lib.Delete(f.Us, sys.Id));
        Assert.Throws<PermissionDeniedException>(() => f.Lib.SetTemplateVisible(f.Us, "official", false));
        Assert.Throws<PermissionDeniedException>(() => f.Lib.SetOrganization(f.Us, "جهة أخرى"));
        // personal default does not affect other users
        f.Lib.SetDefault(f.Us, copy.Id);
        Assert.Equal(copy.Id, f.Lib.DefaultFor(f.Us, f.T.Id)?.Id);
        Assert.NotEqual(copy.Id, f.Lib.DefaultFor(other, f.T.Id)?.Id);
    }

    [Fact]
    public void P05_Users_without_report_design_rights_cannot_create_designs_and_managers_can_publish_system_designs()
    {
        var plain = Setup(TablePermission.View | TablePermission.Print);
        Assert.False(ReportLibrary.CanDesignPersonal(plain.Us));
        Assert.Throws<PermissionDeniedException>(() => plain.Lib.Save(plain.Us, Doc(plain.T, DesignScope.Personal)));
        Assert.Throws<PermissionDeniedException>(() => plain.Lib.AddResource(plain.Us, [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10], "x.png"));
        var manager = Setup(TablePermission.View | TablePermission.Print, SystemPermission.Run | SystemPermission.ManageReports);
        var d = manager.Lib.Save(manager.Us, Doc(manager.T, DesignScope.System, "منشور"));
        Assert.Equal(DesignScope.System, d.Scope);
        manager.Lib.SetTemplateVisible(manager.Us, "archive", false);
        Assert.Contains("archive", manager.Lib.HiddenTemplates());
        Assert.False(ReportLibrary.CanManageGlobal(manager.Us));
    }

    [Fact]
    public void P06_Global_templates_are_managed_by_the_platform_admin_data_neutral_and_shared_explicitly()
    {
        var f = Setup(TablePermission.View | TablePermission.Print, SystemPermission.Run | SystemPermission.DesignReports | SystemPermission.ManageReports);
        var other = SecondUser(f, "rep_g2");
        var g = new ReportDesignDoc { Name = "قالب الجهة", Scope = DesignScope.Global, TableId = f.T.Id, Layout = ReportTemplates.Build("official", f.T) };
        Assert.Throws<PermissionDeniedException>(() => f.Lib.SaveGlobal(f.Us, g));
        var saved = f.Lib.SaveGlobal(f.Admin, g);
        Assert.Null(saved.TableId);
        Assert.Null(saved.Layout.Data.TableId);
        Assert.DoesNotContain(f.Lib.GlobalTemplates(f.Us), x => x.Id == saved.Id);       // not shared yet
        Assert.Throws<PermissionDeniedException>(() => f.Lib.ShareGlobal(f.Us, saved.Id, ["*"]));
        f.Lib.ShareGlobal(f.Admin, saved.Id, [f.User.AccountId]);
        Assert.Contains(f.Lib.GlobalTemplates(f.Us), x => x.Id == saved.Id);
        Assert.DoesNotContain(f.Lib.GlobalTemplates(other), x => x.Id == saved.Id);
        var used = f.Lib.UseTemplate(f.Us, saved.Id, f.T.Id, DesignScope.Personal);
        Assert.Equal(DesignScope.Personal, used.Scope);
        Assert.Equal(f.T.Id, used.Layout.Data.TableId);
        Assert.True(f.Gen.Layout(f.Us, new GenerateRequest { Design = used }).RowCount > 0);
        // editing the global template as a user produces a personal copy; the template keeps its version
        var tpl = f.Lib.GlobalTemplates(f.Us).First(x => x.Id == saved.Id);
        tpl.Layout.Title = "تعديل المستخدم";
        var copy = f.Lib.Save(f.Us, tpl);
        Assert.Equal(DesignScope.Personal, copy.Scope);
        var after = f.Lib.GlobalTemplates(f.Admin).First(x => x.Id == saved.Id);
        Assert.Equal(2, after.Version);                       // 1 = save, 2 = share (admin), untouched by the user
        Assert.NotEqual("تعديل المستخدم", after.Layout.Title);
    }

    [Fact]
    public void P07_Personal_design_filters_are_user_filters_and_cannot_use_hidden_fields()
    {
        var f = Setup(TablePermission.View | TablePermission.Print, SystemPermission.Run | SystemPermission.DesignReports, (ta, t) => ta.Fields[t.Field("Balance")!.Id] = FieldAccess.Hidden);
        var d = Doc(f.T, DesignScope.Personal, "تحقق");
        d.Layout.Data.Filter = Domain.Logic.ConditionNode.Compare("Balance", Domain.Logic.CompareOp.GreaterThan, "1003");
        d.Layout.Data.Groups = [new GroupLevel { Path = "Balance" }];
        var saved = f.Lib.Save(f.Us, d);
        // using a hidden field in a user-authored filter would turn the report into an oracle for the hidden values
        var ex = Record.Exception(() => f.Gen.Layout(f.Us, new GenerateRequest { Design = saved }));
        Assert.True(ex is PermissionDeniedException or HudHudException, ex?.GetType().Name ?? "no exception");
        // the same filter in a system design (authored by an administrator) applies, but grouping by the hidden field is dropped
        var sysDesign = f.Lib.Save(f.Admin, new ReportDesignDoc { Name = "نظام", Scope = DesignScope.System, TableId = f.T.Id, Layout = d.Layout });
        var r = f.Gen.Layout(f.Us, new GenerateRequest { Design = sysDesign });
        Assert.Equal(3, r.RowCount);
        Assert.Contains(r.Warnings, w => w.Message.Contains("التجميع", StringComparison.Ordinal));
    }

    [Fact]
    public void P08_Revoked_session_and_report_run_denial_stop_generation()
    {
        var f = Setup(TablePermission.View | TablePermission.Print);
        var d = Doc(f.T);
        d.Layout.Data.ReportId = "rep-restricted";
        f.Role.Permissions.Reports["rep-restricted"] = false;
        f.Sys.Users.SaveRole(f.Admin, f.Role);
        var us = Sec.IssueSystemSession(f.User, f.Sys);
        Assert.Throws<PermissionDeniedException>(() => f.Gen.Layout(us, new GenerateRequest { Design = d }));
        var fresh = Sec.IssueSystemSession(f.User, f.Sys);
        Assert.True(f.Gen.Layout(fresh, new GenerateRequest { Design = Doc(f.T) }).RowCount > 0);
        Sec.Logout(f.User);
        Assert.True(fresh.IsRevoked);
        Assert.Throws<PermissionDeniedException>(() => f.Gen.Layout(fresh, new GenerateRequest { Design = Doc(f.T) }));
    }

    [Fact]
    public void P09_Print_preferences_are_private_to_each_user()
    {
        var f = Setup(TablePermission.View | TablePermission.Print);
        var d = f.Lib.Save(f.Admin, Doc(f.T));
        f.Lib.SavePrintPrefs(f.Us, d.Id, new PrintPreferences { PrinterName = "طابعة المحاسبة", Copies = 4 });
        var other = SecondUser(f, $"rep{_n}b");
        var mine = f.Lib.PrintPrefs(f.Us, d.Id);
        var theirs = f.Lib.PrintPrefs(other, d.Id);
        Assert.Equal(("طابعة المحاسبة", 4), (mine.PrinterName, mine.Copies));
        Assert.Null(theirs.PrinterName);
        Assert.Equal(1, theirs.Copies);
    }
}

