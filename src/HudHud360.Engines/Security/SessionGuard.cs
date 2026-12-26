using HudHud360.Core.Common;
using HudHud360.Engines.System;
using HudHud360.Security;

namespace HudHud360.Engines.Security;

public enum SessionCheckResult { Unchanged, Updated, Ended }

/// <summary>
/// Keeps a long-lived desktop session honest: re-reads the account periodically so that a deactivated/deleted user
/// or changed roles take effect without waiting for logout, and ends the session after a configurable idle period.
/// UI-independent so it can be unit tested; the desktop shell feeds it activity and a timer.
/// </summary>
public sealed class SessionGuard(SystemContext ctx, UserService users, UserSession initial, Func<DateTime>? clock = null)
{
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private DateTime _lastActivity = (clock ?? (() => DateTime.UtcNow))();
    private bool _revoked;
    private string _fingerprint = Fingerprint(initial);

    public UserSession Session { get; private set; } = initial;
    public string? EndReason { get; private set; }
    /// <summary>True when the account was deactivated/deleted (not merely idle); such a session can never be resumed.</summary>
    public bool IsRevoked => _revoked;

    /// <summary>Continues guarding a session re-issued by the platform (rights changed); the old one was revoked.</summary>
    public void Replace(UserSession fresh)
    {
        Session = fresh; _fingerprint = Fingerprint(fresh); _revoked = false; EndReason = null;
    }

    /// <summary>Call on any user input (keyboard/mouse).</summary>
    public void Touch() => _lastActivity = _now();

    /// <summary>Clears an idle-timeout end after the user proved presence (e.g. cancelled the close prompt). Never used for revoked accounts.</summary>
    public void Reset()
    {
        if (EndReason is not null && !_revoked) EndReason = null;
    }

    public SessionCheckResult Check()
    {
        if (EndReason is not null) return SessionCheckResult.Ended;
        var idle = ctx.Design.Settings.IdleLogoutMinutes;
        if (idle > 0 && _now() - _lastActivity >= TimeSpan.FromMinutes(idle))
            return End($"تم تسجيل الخروج تلقائياً بعد {idle} دقيقة دون نشاط.");
        UserSession fresh;
        try { fresh = users.Refresh(Session); }
        catch (HudHudException ex) when (ex.Category == ErrorCategory.Security) { _revoked = true; return End(ex.UserMessage); }
        var fp = Fingerprint(fresh);
        if (fp == _fingerprint) return SessionCheckResult.Unchanged;
        _fingerprint = fp;
        Session = fresh;
        return SessionCheckResult.Updated;
    }

    private SessionCheckResult End(string reason)
    {
        EndReason = reason;
        return SessionCheckResult.Ended;
    }

    // roles are stored in the system DB/design: compare the serialized effective inputs, not object identity
    private static string Fingerprint(UserSession s) =>
        Json.Serialize(new { s.User.IsActive, s.User.UserName, Roles = s.Roles.OrderBy(r => r.Id).Select(r => new { r.Id, r.Permissions }) });
}
