using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Search;
using HudHud360.Engines.Security;
using HudHud360.Reporting;
using HudHud360.Security;

namespace HudHud360.Tests;

/// <summary>
/// RBAC and restricted operation (1.3, spec §16). Every test drives the services/engines directly — no UI — as a platform
/// user, an operational system manager or the platform administrator, and checks that the refusal happens in the service
/// layer, is logged, and leaves designs and data untouched.
/// </summary>
[Trait("Category", "SecurityTests")]
public class RbacTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private PlatformSecurityService Sec => _env.Platform.Security;
    private PlatformSession Admin => _env.PlatformAdmin;

    /// <summary>System A with a Customers table, a "clerk" role (view/add/edit customers, no search/filter/export/attach) and a user assigned to it.</summary>
    private sealed record Fixture(SystemInfo Info, SystemServices Sys, UserSession SysAdmin, TableDef Customers, RoleDef Clerk, PlatformSession User, UserSession UserInSystem);

    private int _fixtures;

    private Fixture Setup(TablePermission clerkRights = TablePermission.View | TablePermission.Add | TablePermission.Edit, Action<TableAccess>? configure = null)
    {
        _fixtures++;
        var (info, sys, admin) = _env.NewSystem(_fixtures == 1 ? "نظام أ" : $"نظام أ{_fixtures}");
        var t = TestEnv.AddCustomers(sys, admin);
        var clerk = Role(sys, admin, "موظف إدخال", p =>
        {
            var ta = new TableAccess { Permissions = clerkRights };
            configure?.Invoke(ta);
            p.Tables[t.Id] = ta;
        });
        var user = _env.NewPlatformUser(_fixtures == 1 ? "ali" : $"ali{_fixtures}");
        Sec.Assign(Admin, user.AccountId, info.SystemId, [clerk.Id]);
        return new Fixture(info, sys, admin, t, clerk, user, Sec.IssueSystemSession(user, sys));
    }

    private static RoleDef Role(SystemServices sys, UserSession by, string name, Action<PermissionSet> cfg)
    {
        var r = new RoleDef { Name = name };
        r.Permissions.FormatVersion = PermissionSet.CurrentFormat;   // new-format role: rights exactly as configured
        cfg(r.Permissions);
        sys.Users.SaveRole(by, r);
        return r;
    }

    private bool DeniedLogged(PlatformSession who, string action) =>
        Sec.SecurityLog(Admin, result: "مرفوض").Any(e => e.AccountId == who.AccountId && e.Action.Contains(action, StringComparison.Ordinal));

    // ------------------------------------------------------------------ 1–4: building is reserved to the platform administrator

    [Fact]
    public void T01_User_cannot_create_copy_import_or_delete_systems_and_attempts_are_logged()
    {
        var f = Setup();
        var u = f.User;
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.CreateSystem(u, new NewSystemRequest { Name = "نظام المستخدم" }));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.CopySystem(u, f.Info.SystemId, "نسخة"));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.DeleteSystem(u, f.Info.SystemId, f.Info.Name));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.ImportPackage(u, Path.Combine(_env.Root, "x.hh360")));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.ExportPackage(u, f.Info.SystemId, Path.Combine(_env.Root, "y.hh360"), includeData: true));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.UpdateInfo(u, f.Info.SystemId, "اسم آخر", null, "#000000", null));
        Assert.Single(_env.Platform.Systems(Admin));
        Assert.True(DeniedLogged(u, "إنشاء نظام"));
        Assert.True(DeniedLogged(u, "استنساخ نظام"));
    }

    [Fact]
    public void T02_User_cannot_open_template_block_or_plugin_libraries()
    {
        var u = Setup().User;
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.CustomTemplates(u));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.PluginTemplates(u));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.LibraryBlocks(u));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Plugins(u));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.InstallPlugin(u, "manifest.json"));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.DesignForTemplate(u, null));
        Assert.True(DeniedLogged(u, "مكتبة الكتل"));
    }

    [Fact]
    public void T03_User_cannot_read_audit_settings_users_or_security_policy()
    {
        var u = Setup().User;
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Events(u));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.SetSetting(u, "theme", "light"));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Backups(u));
        Assert.Throws<PermissionDeniedException>(() => Sec.SecurityLog(u));
        Assert.Throws<PermissionDeniedException>(() => Sec.VerifySecurityLog(u));
        Assert.Throws<PermissionDeniedException>(() => Sec.Accounts(u));
        Assert.Throws<PermissionDeniedException>(() => Sec.Sessions(u));
        Assert.Throws<PermissionDeniedException>(() => Sec.SetPolicy(u, new PlatformSecurityPolicy { MinPasswordLength = 8 }));
        Assert.Throws<PermissionDeniedException>(() => Sec.CreateAccount(u, new PlatformAccount { UserName = "evil", IsPlatformAdmin = true }, "Evil@12345"));
        Assert.Null(_env.Platform.GetSetting("theme"));
    }

    [Fact]
    public void T04_User_cannot_change_the_design_even_with_a_role_that_claims_design_or_administrator()
    {
        var (info, sys, admin) = _env.NewSystem("نظام التصميم");
        TestEnv.AddCustomers(sys, admin);
        // a platform administrator may store such a role, but it never grants design to anyone else
        var fake = Role(sys, admin, "مصمم مزيف", p => { p.IsAdministrator = true; p.System = SystemPermission.All; });
        var user = _env.NewPlatformUser("designer");
        Sec.Assign(Admin, user.AccountId, info.SystemId, [fake.Id]);
        var us = Sec.IssueSystemSession(user, sys);
        Assert.True(us.IsAdmin);                                  // administrator *inside* the system…
        Assert.False(us.Has(SystemPermission.Design));             // …but never the platform-reserved rights
        Assert.False(us.Has(SystemPermission.Restore));
        var before = Json.Serialize(sys.Context.Design, false);
        var d = sys.Context.CloneDesign();
        Engines.Design.DesignOps.AddTable(d, "جدول خفي", "Hidden");
        Assert.Throws<PermissionDeniedException>(() => sys.Context.SaveDesign(d, us));
        Assert.Equal(before, Json.Serialize(sys.Context.Design, false));
        Assert.True(admin.Has(SystemPermission.Design));           // the platform administrator still can
    }

    // ------------------------------------------------------------------ 5–8: identity, assignment, tampering

    [Fact]
    public void T05_Direct_service_calls_need_a_live_platform_session()
    {
        var f = Setup();
        Assert.Throws<HudHudException>(() => Sec.DemandAdmin(null, "اختبار"));
        Sec.Logout(f.User);
        var ex = Assert.ThrowsAny<HudHudException>(() => _env.Platform.Systems(f.User));
        Assert.Equal(ErrorCategory.Security, ex.Category);
        // the open in-system session died with the platform session
        Assert.True(f.UserInSystem.IsRevoked);
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Records.List(f.UserInSystem, new RecordQuery { Table = f.Customers }));
    }

    [Fact]
    public void T06_Studio_entry_point_is_refused_for_users_even_when_called_directly()
    {
        var f = Setup();
        // StudioWindow's constructor and the Runtime "design mode" both call Demand(Design); the engines call it again on save
        Assert.Throws<PermissionDeniedException>(() => f.UserInSystem.Demand(SystemPermission.Design));
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Context.SaveDesign(f.Sys.Context.CloneDesign(), f.UserInSystem));
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Versions.Restore(f.UserInSystem, 1));
    }

    [Fact]
    public void T07_Unassigned_system_is_invisible_and_cannot_be_opened()
    {
        var f = Setup();
        var (infoB, sysB, _) = _env.NewSystem("نظام ب");
        Assert.Equal([f.Info.SystemId], _env.Platform.Systems(f.User).Select(s => s.SystemId));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Open(f.User, infoB.SystemId));
        Assert.Throws<PermissionDeniedException>(() => Sec.IssueSystemSession(f.User, sysB));
        Assert.True(DeniedLogged(f.User, "فتح نظام"));
    }

    [Fact]
    public void T08_Tampered_system_ids_are_resolved_and_refused()
    {
        var f = Setup();
        var (infoB, _, _) = _env.NewSystem("نظام ب");
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Get(f.User, infoB.SystemId));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Size(f.User, infoB.SystemId));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Backup(f.User, infoB.SystemId));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Open(f.User, "../" + f.Info.SystemId));
        Assert.Throws<PermissionDeniedException>(() => Sec.AssignmentsOf(f.User, Admin.AccountId));
        Assert.Throws<PermissionDeniedException>(() => Sec.SystemRoles(f.User, f.Info.SystemId));
    }

    // ------------------------------------------------------------------ 9–14: data-level rights

    [Fact]
    public void T09_Export_and_print_need_their_rights()
    {
        var f = Setup();
        Assert.Throws<PermissionDeniedException>(() => ReportDataBuilder.ForTable(f.Sys, f.UserInSystem, f.Customers, null, null));
        var withExport = Setup(TablePermission.View | TablePermission.Export);
        Assert.NotNull(ReportDataBuilder.ForTable(withExport.Sys, withExport.UserInSystem, withExport.Customers, null, null));
    }

    [Fact]
    public void T10_Hidden_and_secret_fields_are_removed_before_results_are_returned()
    {
        var f = Setup(TablePermission.View | TablePermission.Search, ta => ta.Fields["placeholder"] = FieldAccess.Edit);
        var pin = f.Customers.Field("Pin")!; var bal = f.Customers.Field("Balance")!;
        var role = f.Sys.Users.FindRole(f.Clerk.Id)!;
        role.Permissions.Tables[f.Customers.Id].Fields[pin.Id] = FieldAccess.Hidden;
        role.Permissions.Tables[f.Customers.Id].Fields[bal.Id] = FieldAccess.Hidden;
        f.Sys.Users.SaveRole(f.SysAdmin, role);
        var id = f.Sys.Records.Save(f.SysAdmin, f.Customers, null, new Dictionary<string, object?> { ["Name"] = "سري", ["Pin"] = "4321", ["Balance"] = 999m }).Id;
        var us = Sec.IssueSystemSession(f.User, f.Sys);
        var row = f.Sys.Records.Get(us, f.Customers, id)!;
        Assert.False(row.ContainsKey("Pin") && row["Pin"] is not null);
        Assert.False(row.ContainsKey("Balance") && row["Balance"] is not null);
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Records.RevealSecret(us, f.Customers, id, pin.Id));
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Records.Aggregate(us, f.Customers, AggregateKind.Sum, bal.Id, null, null, null));
    }

    [Fact]
    public void T11_Search_never_matches_inside_hidden_fields_and_needs_the_search_right()
    {
        var f = Setup(TablePermission.View | TablePermission.Search);
        var phone = f.Customers.Field("Phone")!;
        var role = f.Sys.Users.FindRole(f.Clerk.Id)!;
        role.Permissions.Tables[f.Customers.Id].Fields[phone.Id] = FieldAccess.Hidden;
        f.Sys.Users.SaveRole(f.SysAdmin, role);
        f.Sys.Records.Save(f.SysAdmin, f.Customers, null, new Dictionary<string, object?> { ["Name"] = "عميل عادي", ["Phone"] = "777123456" });
        var us = Sec.IssueSystemSession(f.User, f.Sys);
        Assert.Empty(f.Sys.Records.List(us, new RecordQuery { Table = f.Customers, SearchText = "777123" }).Rows);   // existence not revealed
        Assert.Single(f.Sys.Records.List(us, new RecordQuery { Table = f.Customers, SearchText = "عادي" }).Rows);
        Assert.Single(f.Sys.Records.List(f.SysAdmin, new RecordQuery { Table = f.Customers, SearchText = "777123" }).Rows);

        var noSearch = Setup(TablePermission.View);
        Assert.Throws<PermissionDeniedException>(() => noSearch.Sys.Records.List(noSearch.UserInSystem, new RecordQuery { Table = noSearch.Customers, SearchText = "x" }));
        Assert.Empty(noSearch.Sys.Search.Global(noSearch.UserInSystem, "عميل"));
    }

    [Fact]
    public void T12_User_filters_need_the_filter_right_and_cannot_probe_hidden_fields()
    {
        var f = Setup(TablePermission.View);
        var probe = ConditionNode.Compare("Name", CompareOp.Contains, "a");
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Records.List(f.UserInSystem, new RecordQuery { Table = f.Customers, UserFilter = probe }));

        var g = Setup(TablePermission.View | TablePermission.Filter);
        var pin = g.Customers.Field("Pin")!;
        var role = g.Sys.Users.FindRole(g.Clerk.Id)!;
        role.Permissions.Tables[g.Customers.Id].Fields[pin.Id] = FieldAccess.Hidden;
        g.Sys.Users.SaveRole(g.SysAdmin, role);
        var us = Sec.IssueSystemSession(g.User, g.Sys);
        Assert.Empty(g.Sys.Records.List(us, new RecordQuery { Table = g.Customers, UserFilter = probe }).Rows);
        Assert.Throws<PermissionDeniedException>(() => g.Sys.Records.List(us, new RecordQuery { Table = g.Customers, UserFilter = ConditionNode.Compare("Pin", CompareOp.Equals, "1111") }));
    }

    [Fact]
    public void T13_Attachments_follow_the_attach_right_and_the_record_scope()
    {
        var f = Setup(TablePermission.View | TablePermission.Add | TablePermission.Edit | TablePermission.Attach, ta => ta.Scope = RecordScope.Own);
        var file = Path.Combine(_env.Root, "عقد.pdf");
        File.WriteAllText(file, "%PDF-1.4 test");
        var others = f.Sys.Records.Save(f.SysAdmin, f.Customers, null, new Dictionary<string, object?> { ["Name"] = "ليس لي" }).Id;
        var mine = f.Sys.Records.Save(f.UserInSystem, f.Customers, null, new Dictionary<string, object?> { ["Name"] = "لي" }).Id;
        var foreign = f.Sys.Attachments.Add(f.SysAdmin, file, f.Customers.Id, others);
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Attachments.Open(f.UserInSystem, foreign.Id));          // record outside the user's scope
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Attachments.ForRecord(f.UserInSystem, f.Customers.Id, others));
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Attachments.Add(f.UserInSystem, file, f.Customers.Id, others));
        Assert.DoesNotContain(f.Sys.Attachments.Search(f.UserInSystem, "عقد"), a => a.Id == foreign.Id);
        var own = f.Sys.Attachments.Add(f.UserInSystem, file, f.Customers.Id, mine);
        Assert.True(File.Exists(f.Sys.Attachments.Open(f.UserInSystem, own.Id)));

        var noAttach = Setup(TablePermission.View | TablePermission.Add | TablePermission.Edit);
        var rid = noAttach.Sys.Records.Save(noAttach.UserInSystem, noAttach.Customers, null, new Dictionary<string, object?> { ["Name"] = "س" }).Id;
        Assert.Throws<PermissionDeniedException>(() => noAttach.Sys.Attachments.Add(noAttach.UserInSystem, file, noAttach.Customers.Id, rid));
    }

    [Fact]
    public void T14_Saving_an_attachment_copy_needs_the_export_right()
    {
        var f = Setup(TablePermission.View | TablePermission.Attach | TablePermission.Add);
        var file = Path.Combine(_env.Root, "صورة.png");
        File.WriteAllBytes(file, [137, 80, 78, 71]);
        var rid = f.Sys.Records.Save(f.UserInSystem, f.Customers, null, new Dictionary<string, object?> { ["Name"] = "س" }).Id;
        var a = f.Sys.Attachments.Add(f.UserInSystem, file, f.Customers.Id, rid);
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Attachments.ExportTo(f.UserInSystem, a.Id, Path.Combine(_env.Root, "out.png")));
        Assert.False(File.Exists(Path.Combine(_env.Root, "out.png")));
    }

    // ------------------------------------------------------------------ 15–17: no privilege escalation

    private (Fixture F, PlatformSession Manager, UserSession ManagerInSystem, RoleDef ManagerRole) WithOperationalManager()
    {
        var f = Setup();
        var mgrRole = Role(f.Sys, f.SysAdmin, "مدير تشغيلي", p =>
        {
            p.System = SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.ViewAudit;
            p.Tables[f.Customers.Id] = new TableAccess { Permissions = TablePermission.View | TablePermission.Search | TablePermission.Filter | TablePermission.Add | TablePermission.Edit };
        });
        var mgr = _env.NewPlatformUser("manager");
        Sec.Assign(Admin, mgr.AccountId, f.Info.SystemId, [mgrRole.Id]);
        return (f, mgr, Sec.IssueSystemSession(mgr, f.Sys), mgrRole);
    }

    [Fact]
    public void T15_Operational_manager_cannot_grant_a_role_above_his_own_rights()
    {
        var (f, mgr, mgrIn, _) = WithOperationalManager();
        var adminRole = f.Sys.Users.Roles().First(r => r.BuiltIn && r.Permissions.IsAdministrator);
        Assert.Throws<PermissionDeniedException>(() => Sec.SetSystemRoles(mgr, f.Info.SystemId, f.User.AccountId, [adminRole.Id]));
        var bigger = new RoleDef { Name = "أعلى", Permissions = { FormatVersion = PermissionSet.CurrentFormat } };
        bigger.Permissions.Tables[f.Customers.Id] = new TableAccess { Permissions = TablePermission.All };
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Users.SaveRole(mgrIn, bigger));
        var reserved = new RoleDef { Name = "مصمم", Permissions = { FormatVersion = PermissionSet.CurrentFormat, System = SystemPermission.Run | SystemPermission.Design } };
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Users.SaveRole(mgrIn, reserved));
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Users.SaveRole(mgrIn, new RoleDef { Name = "مسؤول", Permissions = { IsAdministrator = true } }));
        // within his rights: allowed (a narrower role) and applied to the user immediately
        var narrow = Role(f.Sys, mgrIn, "قراءة فقط", p => p.Tables[f.Customers.Id] = new TableAccess { Permissions = TablePermission.View });
        Sec.SetSystemRoles(mgr, f.Info.SystemId, f.User.AccountId, [narrow.Id]);
        Assert.True(f.UserInSystem.IsRevoked);   // old rights are gone at once; the UI re-issues a session with the new role
        var fresh = Sec.IssueSystemSession(f.User, f.Sys);
        Assert.False(fresh.Can(f.Customers.Id, TablePermission.Add));
    }

    [Fact]
    public void T16_Nobody_can_raise_their_own_rights_or_touch_a_platform_administrator()
    {
        var (f, mgr, _, mgrRole) = WithOperationalManager();
        Assert.Throws<PermissionDeniedException>(() => Sec.SetSystemRoles(mgr, f.Info.SystemId, mgr.AccountId, [mgrRole.Id, f.Clerk.Id]));
        Assert.Throws<PermissionDeniedException>(() => Sec.SetSystemAccess(mgr, f.Info.SystemId, mgr.AccountId, true));
        Sec.Assign(Admin, Admin.AccountId, f.Info.SystemId, []);
        Assert.Throws<PermissionDeniedException>(() => Sec.SetSystemRoles(mgr, f.Info.SystemId, Admin.AccountId, [f.Clerk.Id]));
        Assert.Throws<PermissionDeniedException>(() => Sec.Assign(mgr, mgr.AccountId, f.Info.SystemId, [mgrRole.Id]));
        Assert.Throws<PermissionDeniedException>(() => Sec.UpdateAccount(mgr, new PlatformAccount { Id = mgr.AccountId, UserName = "manager", IsPlatformAdmin = true }));
        Assert.False(Sec.IsAdmin(mgr));
        Assert.True(DeniedLogged(mgr, "تغيير أدوار مستخدم في نظام"));
    }

    [Fact]
    public void T17_Local_user_accounts_inside_a_system_cannot_be_used_to_escalate()
    {
        var (f, _, mgrIn, _) = WithOperationalManager();
        // creating local accounts / resetting passwords inside a system is a platform-administrator operation
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Users.SaveUser(mgrIn, new UserAccount { UserName = "backdoor", RoleIds = [] }, "Door@12345"));
        var profile = f.Sys.Users.FindUser(f.User.AccountId)!;
        Assert.Throws<HudHudException>(() => f.Sys.Users.ResetPassword(f.SysAdmin, profile.Id, "Reset@12345", true));   // platform profile: managed by the platform
        Assert.ThrowsAny<HudHudException>(() => f.Sys.Login("ali", "User@12345"));                                       // platform accounts never sign in locally
    }

    // ------------------------------------------------------------------ 18–20: immediate revocation

    [Fact]
    public void T18_Disabling_an_account_ends_its_sessions_immediately_and_keeps_its_history()
    {
        var f = Setup();
        Sec.SetActive(Admin, f.User.AccountId, false);
        Assert.True(f.UserInSystem.IsRevoked);
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Records.List(f.UserInSystem, new RecordQuery { Table = f.Customers }));
        Assert.Equal(ErrorCategory.Security, Assert.ThrowsAny<HudHudException>(() => Sec.Verify(f.User)).Category);
        Assert.ThrowsAny<HudHudException>(() => Sec.Login("ali", "User@12345"));
        Assert.Contains(Sec.Accounts(Admin), a => a.UserName == "ali" && !a.IsActive);               // disabled, not deleted
        Assert.Contains(Sec.SecurityLog(Admin), e => e.Action == "تعطيل مستخدم" && e.Target == "ali");
    }

    [Fact]
    public void T19_Withdrawn_or_not_yet_valid_assignments_close_access_at_once()
    {
        var f = Setup();
        var x = Sec.AssignmentsOf(Admin, f.User.AccountId).Single();
        Sec.SetAssignmentActive(Admin, x.Id, false);
        Assert.True(f.UserInSystem.IsRevoked);
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Open(f.User, f.Info.SystemId));
        Assert.Empty(_env.Platform.Systems(f.User));
        Sec.Assign(Admin, f.User.AccountId, f.Info.SystemId, [f.Clerk.Id], validFrom: DateTime.UtcNow.AddDays(1));
        Assert.Throws<PermissionDeniedException>(() => Sec.IssueSystemSession(f.User, f.Sys));
        Sec.Assign(Admin, f.User.AccountId, f.Info.SystemId, [f.Clerk.Id]);
        Assert.NotNull(Sec.IssueSystemSession(f.User, f.Sys));
    }

    [Fact]
    public void T20_Ending_sessions_or_resetting_a_password_signs_the_account_out_everywhere()
    {
        var f = Setup();
        Sec.EndSessions(Admin, f.User.AccountId);
        Assert.True(f.UserInSystem.IsRevoked);
        Assert.ThrowsAny<HudHudException>(() => Sec.Verify(f.User));
        var again = Sec.Login("ali", "User@12345");
        Sec.ResetPassword(Admin, f.User.AccountId, "Temp@54321");
        Assert.ThrowsAny<HudHudException>(() => Sec.Verify(again));
        var temp = Sec.Login("ali", "Temp@54321");
        Assert.True(temp.MustChangePassword);
        Assert.Throws<HudHudException>(() => _env.Platform.Systems(temp));          // forced change first
        Sec.ChangeOwnPassword(temp, "Temp@54321", "Mine@54321x");
        Assert.Single(_env.Platform.Systems(temp));
    }

    // ------------------------------------------------------------------ 21–23: no bypass through actions/reports/queries, files, audit

    [Fact]
    public async Task T21_Actions_reports_and_queries_cannot_bypass_table_rights()
    {
        var f = Setup(TablePermission.View);
        var step = new ActionStep { Type = ActionType.Add, StopOnError = true };
        step.Params["Field"] = "Name"; step.Params["Value"] = "من إجراء";
        var res = await f.Sys.Actions.ExecuteAsync([step], new ActionContext { Session = f.UserInSystem, Table = f.Customers });
        Assert.False(res.Success);
        Assert.Equal(0, f.Sys.Records.Count(f.SysAdmin, f.Customers));

        var d = f.Sys.Context.CloneDesign();
        var secret = Engines.Design.DesignOps.AddTable(d, "الرواتب", "Salaries");
        f.Sys.Context.SaveDesign(d, f.SysAdmin);
        var salaries = f.Sys.Context.Design.Table("Salaries")!;
        Assert.Throws<PermissionDeniedException>(() => ReportDataBuilder.Build(f.Sys, f.UserInSystem, new ReportDef { Id = "r1", Title = "رواتب", TableId = salaries.Id }));
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Search.Run(f.UserInSystem, new VisualQuery { TableId = salaries.Id }));
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Records.Count(f.UserInSystem, salaries));
        Assert.NotNull(secret);
    }

    [Fact]
    public void T22_Files_of_other_systems_cannot_be_reached_through_backup_restore_or_packages()
    {
        var f = Setup();
        var (infoB, _, _) = _env.NewSystem("نظام ب");
        var bk = _env.Platform.Backup(Admin, infoB.SystemId);
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Restore(f.User, f.Info.SystemId, bk.Path));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.RestoreAsNew(f.User, bk.Path, "سرقة"));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.VerifyBackup(f.User, bk.Path));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.ExportPackage(f.User, infoB.SystemId, Path.Combine(_env.Root, "b.hh360"), true));
        // a user whose role grants Backup may back up *his* system only
        var bkRole = Role(f.Sys, f.SysAdmin, "نسخ", p => p.System = SystemPermission.Run | SystemPermission.Backup);
        Sec.Assign(Admin, f.User.AccountId, f.Info.SystemId, [f.Clerk.Id, bkRole.Id]);
        Assert.NotNull(_env.Platform.Backup(f.User, f.Info.SystemId));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Backup(f.User, infoB.SystemId));
    }

    [Fact]
    public void T23_Security_log_is_append_only_and_tampering_is_detected()
    {
        var f = Setup();
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.CreateSystem(f.User, new NewSystemRequest { Name = "x" }));
        Assert.True(Sec.VerifySecurityLog(Admin).Intact);
        using (var c = new Data.Sqlite.SqliteDb(_env.Platform.Paths.PlatformDb).Open())
        {
            Assert.ThrowsAny<Exception>(() => c.Execute("UPDATE security_audit SET result = 'نجاح' WHERE result = 'مرفوض'"));
            Assert.ThrowsAny<Exception>(() => c.Execute("DELETE FROM security_audit"));
            c.Execute("DROP TRIGGER trg_security_audit_no_update");   // someone with file access edits the log by hand…
            c.Execute("UPDATE security_audit SET result = 'نجاح' WHERE result = 'مرفوض'");
        }
        var v = Sec.VerifySecurityLog(Admin);
        Assert.False(v.Intact);                                          // …and the hash chain shows it
        Assert.NotNull(v.BrokenAt);
    }

    // ------------------------------------------------------------------ 24–26: what each kind of account gets

    [Fact]
    public void T24_User_home_receives_only_assigned_systems_and_their_notifications()
    {
        var f = Setup();
        var (infoB, _, _) = _env.NewSystem("نظام ب");
        _env.Platform.Notify("نظام", "إشعار أ", systemId: f.Info.SystemId);
        _env.Platform.Notify("نظام", "إشعار ب", systemId: infoB.SystemId);
        _env.Platform.Notify("منصة", "إشعار إداري");
        Assert.False(Sec.IsAdmin(f.User));                                  // → the shell opens the user home, never the manager
        Assert.Equal(["إشعار أ"], _env.Platform.PlatformNotifications(f.User).Select(n => n.Title));
        Assert.Equal([f.Info.SystemId], Sec.AccessibleSystemIds(f.User)!);
        Assert.Null(Sec.AccessibleSystemIds(Admin));
        var me = Sec.Me(f.User);
        Assert.Equal("", me.PasswordHash);                                   // no secrets leave the service
        Assert.All(Sec.Accounts(Admin), a => Assert.Equal("", a.PasswordHash));
    }

    [Fact]
    public void T25_Platform_administrator_can_do_everything_without_a_system_assignment()
    {
        var (info, sys, admin) = _env.NewSystem("نظام المدير");
        Assert.True(admin.IsPlatformAdmin);
        Assert.True(admin.Has(SystemPermission.Design) && admin.Has(SystemPermission.Restore));
        var copy = _env.Platform.CopySystem(Admin, info.SystemId, "نسخة المدير");
        var bk = _env.Platform.Backup(Admin, info.SystemId);
        Assert.True(_env.Platform.VerifyBackup(Admin, bk.Path).Ok);
        Assert.NotNull(_env.Platform.CustomTemplates(Admin));
        Assert.NotNull(_env.Platform.LibraryBlocks(Admin));
        Assert.NotNull(_env.Platform.Plugins(Admin));
        Assert.NotNull(_env.Platform.Events(Admin));
        var acc = Sec.CreateAccount(Admin, new PlatformAccount { UserName = "sara" }, "Sara@12345");
        var role = sys.Users.Roles().First();
        Sec.Assign(Admin, acc.Id, copy.SystemId, [role.Id]);
        Assert.Single(Sec.AssignmentsForSystem(Admin, copy.SystemId));
        Assert.True(Sec.VerifySecurityLog(Admin).Intact);
        Assert.Contains(Sec.SecurityLog(Admin), e => e.Action == "استنساخ نظام");
        Assert.Contains(Sec.SecurityLog(Admin), e => e.Action == "تخصيص نظام لمستخدم" && e.Target == "sara");
    }

    [Fact]
    public void T26_Operational_manager_is_confined_to_his_own_system()
    {
        var (f, mgr, mgrIn, _) = WithOperationalManager();
        var (infoB, sysB, adminB) = _env.NewSystem("نظام ب");
        var clerkB = Role(sysB, adminB, "موظف ب", p => p.Tables.Clear());
        var other = _env.NewPlatformUser("omar");
        Sec.Assign(Admin, other.AccountId, infoB.SystemId, [clerkB.Id]);
        Assert.Throws<PermissionDeniedException>(() => Sec.SetSystemRoles(mgr, infoB.SystemId, other.AccountId, [clerkB.Id]));
        Assert.Throws<PermissionDeniedException>(() => Sec.AssignmentsForSystem(mgr, infoB.SystemId));
        Assert.Throws<PermissionDeniedException>(() => _env.Platform.Backup(mgr, f.Info.SystemId));    // no Backup in his role
        Assert.False(mgrIn.Has(SystemPermission.Restore) || mgrIn.Has(SystemPermission.Design));
        Assert.Equal(2, Sec.AssignmentsForSystem(mgr, f.Info.SystemId).Count);                        // his own system: allowed
        Sec.SetSystemAccess(mgr, f.Info.SystemId, f.User.AccountId, false);                            // suspend a user of his system
        Assert.True(f.UserInSystem.IsRevoked);
    }

    // ------------------------------------------------------------------ authentication

    [Fact]
    public void T27_First_run_setup_happens_once_and_there_is_no_default_account()
    {
        using var fresh = new FreshPlatform();
        Assert.True(fresh.P.Security.NeedsSetup);
        Assert.ThrowsAny<HudHudException>(() => fresh.P.Security.Login("admin", "admin"));
        Assert.ThrowsAny<HudHudException>(() => fresh.P.Security.SetupFirstAdmin("boss", "", "short"));    // password policy applies
        var s = fresh.P.Security.SetupFirstAdmin("boss", "المالك", "Boss@12345");
        Assert.True(s.IsPlatformAdmin);
        Assert.Throws<HudHudException>(() => fresh.P.Security.SetupFirstAdmin("second", "", "Second@12345"));
        Assert.False(fresh.P.Security.NeedsSetup);
    }

    [Fact]
    public void T28_Lockout_generic_errors_and_reauthentication_for_sensitive_operations()
    {
        Setup();
        for (var i = 0; i < 5; i++)
        {
            var ex = Assert.ThrowsAny<HudHudException>(() => Sec.Login("ali", "wrong-password"));
            Assert.DoesNotContain("ali", ex.Message);
        }
        Assert.Contains("مقفل", Assert.ThrowsAny<HudHudException>(() => Sec.Login("ali", "User@12345")).Message);
        Assert.Equal("اسم المستخدم أو كلمة المرور غير صحيحة.", Assert.ThrowsAny<HudHudException>(() => Sec.Login("nobody", "x")).Message);                                            // unknown user: same generic message
        var admin2 = _env.NewPlatformUser("admin2", admin: true);
        Assert.Throws<ReauthenticationRequiredException>(() => Sec.SetPolicy(admin2, new PlatformSecurityPolicy()));
        Sec.Reauthenticate(admin2, "User@12345");
        Sec.SetPolicy(admin2, new PlatformSecurityPolicy { MinPasswordLength = 10 });
        Assert.Equal(10, Sec.Policy.MinPasswordLength);
        Assert.DoesNotContain(Sec.SecurityLog(Admin), e => (e.Details ?? "").Contains("User@12345"));      // never a password in the log
    }

    [Fact]
    public void T29_Last_platform_administrator_cannot_be_removed_or_disabled()
    {
        Assert.Throws<HudHudException>(() => Sec.UpdateAccount(Admin, new PlatformAccount { Id = Admin.AccountId, UserName = TestEnv.OwnerName, IsPlatformAdmin = false }));
        Assert.Throws<HudHudException>(() => Sec.SetActive(Admin, Admin.AccountId, false));
        Assert.True(Sec.IsAdmin(Admin));
    }

    [Fact]
    public void T30_Legacy_roles_keep_their_behaviour_after_upgrade()
    {
        var p = new PermissionSet();
        p.Tables["t"] = new TableAccess { Permissions = TablePermission.View | TablePermission.Edit };
        p.UpgradeFormat();
        Assert.True(p.Tables["t"].Permissions.HasFlag(TablePermission.Search | TablePermission.Filter | TablePermission.Attach));
        Assert.Equal(PermissionSet.CurrentFormat, p.FormatVersion);
        var q = new PermissionSet { FormatVersion = PermissionSet.CurrentFormat };
        q.Tables["t"] = new TableAccess { Permissions = TablePermission.View };
        q.UpgradeFormat();
        Assert.Equal(TablePermission.View, q.Tables["t"].Permissions);                                    // new-format roles are left exactly as set
    }

    // ------------------------------------------------------------------ 31–34: role lifecycle and export paths (1.3)

    [Fact]
    public void T31_Disabled_role_grants_nothing_and_applies_to_open_sessions_at_once()
    {
        var f = Setup(TablePermission.View | TablePermission.Search);
        var live = f.UserInSystem;
        Assert.NotNull(f.Sys.Records.List(live, new RecordQuery { Table = f.Customers }));
        var role = f.Sys.Users.FindRole(f.Clerk.Id)!;
        role.Disabled = true;
        f.Sys.Users.SaveRole(f.SysAdmin, role);
        Assert.True(live.IsRevoked);                                       // the open session is cut immediately
        var fresh = Sec.IssueSystemSession(f.User, f.Sys);                 // re-issued with the new (empty) rights
        Assert.Throws<PermissionDeniedException>(() => f.Sys.Records.List(fresh, new RecordQuery { Table = f.Customers }));
        Assert.Contains(" (معطل)", f.Sys.Users.FindRole(f.Clerk.Id)!.ToString(), StringComparison.Ordinal);

        role.Disabled = false;                                              // re-enabling restores exactly the previous rights
        f.Sys.Users.SaveRole(f.SysAdmin, role);
        Assert.True(fresh.IsRevoked);
        Assert.NotNull(f.Sys.Records.List(Sec.IssueSystemSession(f.User, f.Sys), new RecordQuery { Table = f.Customers }));
    }

    [Fact]
    public void T32_Built_in_administrator_role_cannot_be_disabled_or_downgraded()
    {
        var f = Setup();
        var adminRole = f.Sys.Users.EnsureBuiltInRoles();
        var copy = f.Sys.Users.FindRole(adminRole.Id)!;
        copy.Disabled = true;
        var ex = Assert.ThrowsAny<HudHudException>(() => f.Sys.Users.SaveRole(f.SysAdmin, copy));
        Assert.Equal(ErrorCategory.Conflict, ex.Category);
        var demoted = f.Sys.Users.FindRole(adminRole.Id)!;
        demoted.Permissions.IsAdministrator = false;
        Assert.ThrowsAny<HudHudException>(() => f.Sys.Users.SaveRole(f.SysAdmin, demoted));
        Assert.False(f.Sys.Users.FindRole(adminRole.Id)!.Disabled);
    }

    [Fact]
    public void T33_Editing_a_role_re_issues_open_sessions_with_the_new_rights()
    {
        var f = Setup(TablePermission.View);
        var live = f.UserInSystem;
        var other = Setup(TablePermission.View);                            // a session in another system is untouched
        var role = f.Sys.Users.FindRole(f.Clerk.Id)!;
        role.Permissions.Tables[f.Customers.Id].Permissions |= TablePermission.Export;
        f.Sys.Users.SaveRole(f.SysAdmin, role);
        Assert.True(live.IsRevoked);
        Assert.False(other.UserInSystem.IsRevoked);
        Assert.NotNull(ReportDataBuilder.ForTable(f.Sys, Sec.IssueSystemSession(f.User, f.Sys), f.Customers, null, null));
    }

    [Fact]
    public void T34_Exported_and_printed_data_obey_the_filter_right_and_hidden_fields()
    {
        var f = Setup(TablePermission.View | TablePermission.Export);
        var probe = ConditionNode.Compare("Name", CompareOp.Contains, "a");
        Assert.Throws<PermissionDeniedException>(() => ReportDataBuilder.ForTable(f.Sys, f.UserInSystem, f.Customers, null, null, probe));

        var g = Setup(TablePermission.View | TablePermission.Export | TablePermission.Filter);
        var pin = g.Customers.Field("Pin")!;
        var role = g.Sys.Users.FindRole(g.Clerk.Id)!;
        role.Permissions.Tables[g.Customers.Id].Fields[pin.Id] = FieldAccess.Hidden;
        g.Sys.Users.SaveRole(g.SysAdmin, role);
        g.Sys.Records.Save(g.SysAdmin, g.Customers, null, new Dictionary<string, object?> { ["Name"] = "علي", ["Pin"] = "1111" });
        var us = Sec.IssueSystemSession(g.User, g.Sys);
        var pinProbe = ConditionNode.Compare("Pin", CompareOp.Equals, "1111");
        Assert.Throws<PermissionDeniedException>(() => ReportDataBuilder.ForTable(g.Sys, us, g.Customers, null, null, pinProbe));
        var path = Path.Combine(Path.GetTempPath(), $"hh-export-{Guid.NewGuid():N}.csv");
        Assert.Throws<PermissionDeniedException>(() => g.Sys.Exporter!.ExportTable(us, g.Customers, "csv", path, userFilter: pinProbe));
        var data = ReportDataBuilder.ForTable(g.Sys, us, g.Customers, null, null, ConditionNode.Compare("Name", CompareOp.Contains, "علي"));
        Assert.DoesNotContain(data.Columns, c => c.Path == "Pin");
        Assert.Single(data.Groups[0].Rows);
    }

    [Fact]
    public void T35_New_systems_have_no_local_password_accounts_and_are_reached_only_through_the_platform()
    {
        var info = _env.Platform.CreateSystem(Admin, new NewSystemRequest { Name = "نظام بلا حسابات محلية" });
        var (sys, adminInSystem) = _env.Open(info.SystemId);
        Assert.True(adminInSystem.IsPlatformAdmin);
        Assert.DoesNotContain(sys.Users.Users(), u => !string.IsNullOrEmpty(u.PasswordHash) && u.PasswordHash != "!platform-account");
        Assert.Contains(sys.Users.Roles(), r => r.BuiltIn && r.Permissions.IsAdministrator);
        var stranger = _env.NewPlatformUser("stranger35");                  // not assigned: cannot see or open it
        Assert.DoesNotContain(_env.Platform.Systems(stranger), x => x.SystemId == info.SystemId);
        Assert.ThrowsAny<HudHudException>(() => _env.Open(info.SystemId, stranger));
    }

    /// <summary>A second, empty platform root (first-run state).</summary>
    private sealed class FreshPlatform : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "hh360tests", Guid.NewGuid().ToString("N"));
        public PlatformService P { get; }
        public FreshPlatform()
        {
            Directory.CreateDirectory(_root);
            P = new PlatformService(new PlatformPaths(_root), new KeyFileProtector(Path.Combine(_root, "keys", "k.key")));
        }
        public void Dispose()
        {
            Data.Sqlite.SqliteDb.ReleaseAll();
            try { Directory.Delete(_root, true); }
            catch (IOException ex) { Console.Error.WriteLine(ex.Message); }
        }
    }
}
