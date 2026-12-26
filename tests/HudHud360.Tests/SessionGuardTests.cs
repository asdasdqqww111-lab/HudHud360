using HudHud360.Domain.Security;
using HudHud360.Engines.Security;
using HudHud360.Engines.System;
using HudHud360.Security;
using Xunit;

namespace HudHud360.Tests;

[Trait("Category", "SecurityTests")]
public sealed class SessionGuardTests : IDisposable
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
    public void Open_session_picks_up_role_changes_and_ends_when_account_is_deactivated()
    {
        var (_, sys, admin) = _env.NewSystem();
        var role = new RoleDef { Name = "موظف" };
        var u = CreateUser(sys, admin, "emp", role);
        var guard = new SessionGuard(sys.Context, sys.Users, u);
        Assert.Equal(SessionCheckResult.Unchanged, guard.Check());
        Assert.True(guard.Session.CanRunAction(UserSession.ActionKeys.QueryRun));

        // admin revokes a right while the user's window is open
        var r = sys.Users.FindRole(role.Id)!;
        r.Permissions.Actions[UserSession.ActionKeys.QueryRun] = false;
        sys.Users.SaveRole(admin, r);
        Assert.Equal(SessionCheckResult.Updated, guard.Check());
        Assert.False(guard.Session.CanRunAction(UserSession.ActionKeys.QueryRun));
        Assert.Equal(SessionCheckResult.Unchanged, guard.Check());

        sys.Users.SetActive(admin, u.User.Id, false);
        Assert.Equal(SessionCheckResult.Ended, guard.Check());
        Assert.Contains("تعطيل", guard.EndReason);
        Assert.Equal(SessionCheckResult.Ended, guard.Check()); // stays ended
        Assert.True(guard.IsRevoked);
        guard.Reset(); // presence cannot resurrect a revoked account
        Assert.Equal(SessionCheckResult.Ended, guard.Check());
    }

    [Fact]
    public void Idle_session_is_logged_out_after_the_configured_minutes_and_activity_resets_the_timer()
    {
        var (_, sys, admin) = _env.NewSystem();
        var now = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        var d = sys.Context.Design;
        d.Settings.IdleLogoutMinutes = 10;
        sys.Context.SaveDesign(d, admin.UserName);
        var guard = new SessionGuard(sys.Context, sys.Users, admin, () => now);

        now = now.AddMinutes(9);
        Assert.NotEqual(SessionCheckResult.Ended, guard.Check());
        guard.Touch();
        now = now.AddMinutes(9);
        Assert.NotEqual(SessionCheckResult.Ended, guard.Check()); // activity reset the timer
        now = now.AddMinutes(1);
        Assert.Equal(SessionCheckResult.Ended, guard.Check());
        Assert.Contains("10", guard.EndReason);
        Assert.False(guard.IsRevoked);
        guard.Touch(); guard.Reset(); // user cancelled the close prompt: idle period restarts
        Assert.NotEqual(SessionCheckResult.Ended, guard.Check());

        // 0 disables idle logout
        d = sys.Context.Design;
        d.Settings.IdleLogoutMinutes = 0;
        sys.Context.SaveDesign(d, admin.UserName);
        var g2 = new SessionGuard(sys.Context, sys.Users, admin, () => now);
        now = now.AddDays(3);
        Assert.NotEqual(SessionCheckResult.Ended, g2.Check());
    }
}
