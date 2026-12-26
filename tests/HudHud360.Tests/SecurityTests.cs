using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Domain.Security;
using HudHud360.Security;

namespace HudHud360.Tests;

[Trait("Category", "SecurityTests")]
public class PermissionTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private static UserSession CreateUser(SystemServices sys, UserSession admin, string name, RoleDef role)
    {
        sys.Users.SaveRole(admin, role);
        sys.Users.SaveUser(admin, new UserAccount { UserName = name, DisplayName = name, RoleIds = [role.Id] }, "User@12345");
        return sys.Login(name, "User@12345");
    }

    [Fact]
    public void Table_and_field_permissions_are_enforced_in_the_service_layer()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "س", ["Balance"] = 10 });
        var role = new RoleDef { Name = "مشاهد" };
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View, Fields = { [t.Field("Balance")!.Id] = FieldAccess.Hidden } };
        var viewer = CreateUser(sys, admin, "viewer", role);
        var rows = sys.Records.List(viewer, new RecordQuery { Table = t }).Rows;
        Assert.Single(rows);
        Assert.False(rows[0].ContainsKey("Balance") && rows[0]["Balance"] is not null);
        Assert.Throws<PermissionDeniedException>(() => sys.Records.Save(viewer, t, null, new Dictionary<string, object?> { ["Name"] = "x" }));
        Assert.Throws<PermissionDeniedException>(() => sys.Records.Delete(viewer, t, 1));
        Assert.Throws<PermissionDeniedException>(() => viewer.Demand(SystemPermission.Design));
    }

    [Fact]
    public void Record_scope_own_limits_visible_rows()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "سجل المسؤول" });
        var role = new RoleDef { Name = "مندوب" };
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View | TablePermission.Add | TablePermission.Edit, Scope = RecordScope.Own };
        var rep = CreateUser(sys, admin, "rep", role);
        sys.Records.Save(rep, t, null, new Dictionary<string, object?> { ["Name"] = "سجل المندوب" });
        var rows = sys.Records.List(rep, new RecordQuery { Table = t }).Rows;
        Assert.Single(rows);
        Assert.Equal("سجل المندوب", rows[0]["Name"]);
        Assert.Equal(2, sys.Records.Count(admin, t));
    }

    [Fact]
    public void Login_lockout_after_failed_attempts()
    {
        var (_, sys, _) = _env.NewSystem();
        for (var i = 0; i < 5; i++) Assert.ThrowsAny<HudHudException>(() => sys.Login("admin", "wrong-password"));
        // Correct password is rejected while the account is locked.
        Assert.ThrowsAny<HudHudException>(() => sys.Login("admin", TestEnv.AdminPassword));
    }
}
