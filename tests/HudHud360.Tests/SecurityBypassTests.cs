using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Blocks;
using HudHud360.Security;

namespace HudHud360.Tests;

/// <summary>Attempts to bypass permissions by calling the engines directly (no UI) as a restricted user.</summary>
[Trait("Category", "SecurityTests")]
public class SecurityBypassTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private static UserSession CreateUser(SystemServices sys, UserSession admin, string name, params RoleDef[] roles)
    {
        foreach (var r in roles) sys.Users.SaveRole(admin, r);
        sys.Users.SaveUser(admin, new UserAccount { UserName = name, DisplayName = name, RoleIds = roles.Select(r => r.Id).ToList() }, "User@12345");
        return sys.Login(name, "User@12345");
    }

    private static ActionStep Step(ActionType t, params (string K, string V)[] p)
    {
        var s = new ActionStep { Type = t, StopOnError = false };
        foreach (var (k, v) in p) s.Params[k] = v;
        return s;
    }

    [Fact]
    public async Task Denied_action_type_cannot_run_even_with_table_permission_and_is_audited()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "عميل" }).Id;
        var role = new RoleDef { Name = "محرر بلا حذف بالأزرار" };
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.All };
        role.Permissions.Actions[UserSession.ActionKeys.Type(ActionType.Delete)] = false;
        var u = CreateUser(sys, admin, "editor", role);

        var res = await sys.Actions.ExecuteAsync([Step(ActionType.Delete), Step(ActionType.ShowMessage, ("Message", "بعد الحذف"))],
            new ActionContext { Session = u, Table = t, RecordId = id });
        Assert.False(res.Success);
        Assert.True(res.PermissionDenied);
        Assert.Single(res.Log); // StopOnError=false must not let execution continue after a permission denial
        Assert.NotNull(sys.Records.Get(admin, t, id));
        Assert.Contains(sys.Audit.Query(new Engines.System.AuditFilter { Limit = 50 }, admin), e => e.Operation == "رفض صلاحية إجراء" && e.UserName == "editor");
    }

    [Fact]
    public async Task Denied_button_key_blocks_the_whole_sequence()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var role = new RoleDef { Name = "مقيد" };
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.All };
        var key = UserSession.ActionKeys.Component("screen1", "btnApprove");
        role.Permissions.Actions[key] = false;
        var u = CreateUser(sys, admin, "limited", role);
        var res = await sys.Actions.ExecuteAsync([Step(ActionType.Add, ("Field", "Name"), ("Value", "x"))], new ActionContext { Session = u, Table = t, ComponentKey = key });
        Assert.True(res.PermissionDenied);
        Assert.Equal(0, sys.Records.Count(admin, t));
        // the same steps from another button are allowed
        var ok = await sys.Actions.ExecuteAsync([Step(ActionType.Add, ("Field", "Name"), ("Value", "y"))], new ActionContext { Session = u, Table = t, ComponentKey = "ui:screen1/btnOther" });
        Assert.True(ok.Success, ok.Error);
        Assert.Equal(1, sys.Records.Count(admin, t));
    }

    [Fact]
    public async Task Action_engine_cannot_be_used_to_exceed_table_permissions()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أصلي", ["Balance"] = 5 }).Id;
        var role = new RoleDef { Name = "مشاهد" };
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View };
        var viewer = CreateUser(sys, admin, "viewer", role);
        var res = await sys.Actions.ExecuteAsync(
            [Step(ActionType.Add, ("Field", "Name"), ("Value", "مُدخل")), Step(ActionType.SetField, ("Field", "Name"), ("Value", "معدل")), Step(ActionType.Delete)],
            new ActionContext { Session = viewer, Table = t, RecordId = id });
        Assert.All(res.Log, l => Assert.False(l.Success));
        Assert.Equal(1, sys.Records.Count(admin, t));
        Assert.Equal("أصلي", sys.Records.Get(admin, t, id)!["Name"]);
    }

    [Fact]
    public void Read_only_and_hidden_fields_cannot_be_written_or_read_directly()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "س", ["Balance"] = 10 }).Id;
        var role = new RoleDef { Name = "محدود الحقول" };
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View | TablePermission.Edit, Fields = { [t.Field("Balance")!.Id] = FieldAccess.ReadOnly } };
        var u = CreateUser(sys, admin, "fielduser", role);
        sys.Records.Save(u, t, id, new Dictionary<string, object?> { ["Name"] = "ص", ["Balance"] = 999 });
        var row = sys.Records.Get(admin, t, id)!;
        Assert.Equal("ص", row["Name"]);
        Assert.Equal(10m, Convert.ToDecimal(row["Balance"]));

        role.Permissions.Tables[t.Id].Fields[t.Field("Balance")!.Id] = FieldAccess.Hidden;
        sys.Users.SaveRole(admin, role);
        var u2 = sys.Users.Refresh(u);
        Assert.False(sys.Records.Get(u2, t, id)!.TryGetValue("Balance", out var v) && v is not null);
        Assert.DoesNotContain(sys.Records.List(u2, new RecordQuery { Table = t, SearchText = "10" }).Rows, r => r.TryGetValue("Balance", out var b) && b is not null);
    }

    [Fact]
    public void Record_scope_cannot_be_bypassed_by_guessing_ids()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var adminRec = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "سري" }).Id;
        var role = new RoleDef { Name = "مندوب" };
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.All, Scope = RecordScope.Own };
        var rep = CreateUser(sys, admin, "rep", role);
        Assert.Null(sys.Records.Get(rep, t, adminRec));
        Assert.ThrowsAny<HudHudException>(() => sys.Records.Save(rep, t, adminRec, new Dictionary<string, object?> { ["Name"] = "مخترق" }));
        Assert.ThrowsAny<HudHudException>(() => sys.Records.Delete(rep, t, adminRec));
        Assert.Equal("سري", sys.Records.Get(admin, t, adminRec)!["Name"]);
    }

    [Fact]
    public void Role_merge_denies_only_when_every_role_denies()
    {
        var a = new RoleDef { Name = "A" }; a.Permissions.Screens["s1"] = false; a.Permissions.Actions["type:Delete"] = false;
        var b = new RoleDef { Name = "B" };
        var both = new UserSession(new UserAccount { UserName = "x" }, [a, b]);
        Assert.True(both.CanSeeScreen("s1"));
        Assert.True(both.CanRunAction("type:Delete"));
        var c = new RoleDef { Name = "C" }; c.Permissions.Screens["s1"] = false;
        var denied = new UserSession(new UserAccount { UserName = "y" }, [a, c]);
        Assert.False(denied.CanSeeScreen("s1"));
        Assert.True(denied.CanRunAction("type:Delete")); // C does not deny it
        Assert.False(new UserSession(new UserAccount { UserName = "z" }, [a]).CanRunAction("type:Delete"));
    }

    [Fact]
    public async Task Workflow_and_block_graph_permissions_are_enforced_in_engines()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var design = sys.Context.CloneDesign();
        var wf = new WorkflowDef { Name = "يدوي", Enabled = true, Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.Manual, TableId = t.Id } };
        var g = new BlockGraph { Name = "مخطط" };
        g.Nodes.Add(new BlockNode { BlockId = "auto.start" });
        design.Workflows.Add(wf); design.BlockGraphs.Add(g);
        sys.Context.SaveDesign(design, "admin");
        var role = new RoleDef { Name = "بلا أتمتة" };
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.All };
        role.Permissions.Actions[UserSession.ActionKeys.Workflow(wf.Id)] = false;
        role.Permissions.Actions[UserSession.ActionKeys.Graph(g.Id)] = false;
        var u = CreateUser(sys, admin, "noauto", role);
        Assert.Throws<PermissionDeniedException>(() => sys.Workflows.StartManual(wf, t, null, u));
        var run = await sys.Blocks.RunAsync(g, new BlockRunContext { Session = u });
        Assert.False(run.Success);
        Assert.Contains("صلاحية", run.Error);
        Assert.True((await sys.Blocks.RunAsync(g, new BlockRunContext { Session = admin })).Success);
    }

    [Fact]
    public void Lockout_expires_after_LockoutMinutes_and_blocks_correct_password_meanwhile()
    {
        var (_, sys, admin) = _env.NewSystem();
        var u = CreateUser(sys, admin, "locky", new RoleDef { Name = "ع" });
        for (var i = 0; i < 5; i++) Assert.ThrowsAny<HudHudException>(() => sys.Login("locky", "wrong-password"));
        var ex = Assert.ThrowsAny<HudHudException>(() => sys.Login("locky", "User@12345")); // correct password still refused while locked
        Assert.Contains("مقفل", ex.Message);
        // simulate the clock passing LockoutMinutes by moving LockedUntil into the past in the stored row
        using (var c = sys.Context.Db.Open())
        {
            var json = Dapper.SqlMapper.QuerySingle<string>(c, "SELECT json FROM _hh_users WHERE user_name = 'locky'");
            var acc = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            Assert.NotNull(acc["lockedUntil"]);
            acc["lockedUntil"] = DateTime.UtcNow.AddMinutes(-1).ToString("O");
            Dapper.SqlMapper.Execute(c, "UPDATE _hh_users SET json = @j WHERE user_name = 'locky'", new { j = acc.ToJsonString() });
        }
        Assert.Equal("locky", sys.Login("locky", "User@12345").UserName);
    }

    [Fact]
    public void Weak_passwords_are_rejected_by_the_service_layer()
    {
        var (_, sys, admin) = _env.NewSystem();
        Assert.ThrowsAny<HudHudException>(() => sys.Users.SaveUser(admin, new UserAccount { UserName = "weak", DisplayName = "w" }, "123"));
        Assert.ThrowsAny<HudHudException>(() => sys.Users.SaveUser(admin, new UserAccount { UserName = "weak2", DisplayName = "w" }, ""));
    }

    [Fact]
    public void Non_admin_cannot_manage_users_or_roles_directly()
    {
        var (_, sys, admin) = _env.NewSystem();
        var u = CreateUser(sys, admin, "plain", new RoleDef { Name = "عادي" });
        Assert.ThrowsAny<HudHudException>(() => sys.Users.SaveRole(u, new RoleDef { Name = "مدير مزيف", Permissions = new PermissionSet { IsAdministrator = true } }));
        Assert.ThrowsAny<HudHudException>(() => sys.Users.SaveUser(u, new UserAccount { UserName = "evil", DisplayName = "e" }, "Evil@12345"));
        Assert.ThrowsAny<HudHudException>(() => sys.Login("evil", "Evil@12345"));
    }

    [Fact]
    public void Deactivated_or_deleted_user_session_is_rejected_on_refresh()
    {
        var (_, sys, admin) = _env.NewSystem();
        var role = new RoleDef { Name = "عادي" };
        var u = CreateUser(sys, admin, "temp", role);
        sys.Users.SetActive(admin, u.User.Id, false);
        Assert.ThrowsAny<HudHudException>(() => sys.Users.Refresh(u));
        Assert.ThrowsAny<HudHudException>(() => sys.Login("temp", "User@12345"));
    }
}
