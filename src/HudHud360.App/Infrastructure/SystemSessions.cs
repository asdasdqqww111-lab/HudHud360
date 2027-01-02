using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using HudHud360.Engines;
using HudHud360.Engines.Workflow;
using HudHud360.Reporting;
using HudHud360.Security;
using Microsoft.Extensions.Logging;

namespace HudHud360.App.Infrastructure;

/// <summary>An opened system: one SystemServices + automation scheduler shared by all its Runtime/Studio windows.</summary>
public sealed class SystemSession : IDisposable
{
    public SystemServices Sys { get; }
    public UserSession User { get; set; }
    public AutomationScheduler Scheduler { get; }
    /// <summary>Re-validates the account every 30 s (deactivation / role changes) and enforces the idle logout setting.</summary>
    public Engines.Security.SessionGuard Guard { get; }
    internal DispatcherTimer? GuardTimer;
    public string SystemId => Sys.Context.Info.SystemId;
    internal int RefCount;

    internal SystemSession(SystemServices sys, UserSession user)
    {
        Sys = sys; User = user;
        Guard = new Engines.Security.SessionGuard(sys.Context, sys.Users, user);
        // same lease as the optional local agent: a job never runs in two processes at once
        var jobs = AppHost.Platform.Jobs;
        var job = Engines.Platform.LocalAgent.WorkflowJob(sys.Context.Info.SystemId);
        var owner = Engines.Platform.JobCoordinator.NewOwner("app");
        Scheduler = new AutomationScheduler(sys, TimeSpan.FromSeconds(60),
            acquire: () => jobs.TryAcquire(job, owner, TimeSpan.FromMinutes(5)), release: () => jobs.Release(job, owner));
    }

    public void Dispose()
    {
        GuardTimer?.Stop();
        Scheduler.Dispose();
        Sys.Dispose();
    }
}

/// <summary>Opens/closes systems, enforces a single shared engine instance per system and releases it when its last window closes.</summary>
public static class SystemSessions
{
    private static readonly Dictionary<string, SystemSession> Open = [];

    public static bool IsOpen(string systemId) => Open.ContainsKey(systemId);

    /// <summary>Sessions currently held open (idle-lock host enumerates these; snapshot copy).</summary>
    public static IReadOnlyList<SystemSession> ActiveSessions() => Open.Values.ToList();

    /// <summary>
    /// Opens the system for the signed-in platform account and attaches the window. The platform checks the assignment
    /// (administrators: every system) and issues the in-system session with exactly the assigned roles — there is no second,
    /// per-system login. Returns null when access is refused (the reason is shown and logged).
    /// </summary>
    public static SystemSession? Acquire(string systemId, Window? forWindow = null)
    {
        if (!Open.TryGetValue(systemId, out var session))
        {
            SystemServices? sys = null;
            UserSession user;
            try
            {
                sys = AppHost.Platform.Open(AppHost.S, systemId, new ExportService(() => sys!));
                user = AppHost.Platform.Security.IssueSystemSession(AppHost.S, sys);
            }
            catch (Core.Common.HudHudException ex)
            {
                sys?.Dispose();
                ErrorHandler.Handle(ex, "فتح نظام");
                return null;
            }
            session = new SystemSession(sys, user);
            Open[systemId] = session;
            StartGuard(session);
            AppHost.Log("Sessions").LogInformation("فتح النظام {Id} بواسطة {User}", systemId, user.UserName);
        }
        session.RefCount++;
        if (forWindow is not null) forWindow.Closed += (_, _) => Release(session);
        return session;
    }

    private static bool _inputHooked;
    private static bool _accessHooked;
    private static DateTime _lastPlatformTouch;

    /// <summary>Applies assignment/role changes made by the platform (or by a system manager) to open windows at once.</summary>
    private static void OnAccessChanged(Engines.Security.AccessChange c)
    {
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) { d.BeginInvoke(() => OnAccessChanged(c)); return; }
        if (AppHost.Session is not { } me || me.AccountId != c.AccountId) return;
        foreach (var s in Open.Values.Where(x => c.SystemId is null || x.SystemId == c.SystemId).ToList())
        {
            if (c.CanReissue)
            {
                try
                {
                    var fresh = AppHost.Platform.Security.IssueSystemSession(me, s.Sys);
                    s.Guard.Replace(fresh);
                    s.User = fresh;     // views read SystemSession.User per call, so new rights apply immediately
                    AppHost.Log("Sessions").LogInformation("أعيد إصدار جلسة {User} في النظام {Id}: {Reason}", fresh.UserName, s.SystemId, c.Reason);
                    continue;
                }
                catch (Core.Common.HudHudException ex) when (ex.Category is Core.Common.ErrorCategory.Permission or Core.Common.ErrorCategory.Security or Core.Common.ErrorCategory.NotFound)
                {
                    AppHost.Log("Sessions").LogWarning("تعذر إعادة إصدار الجلسة: {Message}", ex.Message);
                }
            }
            EndSession(s, c.Reason, revoked: true);
        }
    }

    private static void StartGuard(SystemSession session)
    {
        if (!_accessHooked) { _accessHooked = true; AppHost.Platform.Security.AccessChanged += OnAccessChanged; }
        HookActivity();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        session.GuardTimer = timer;
        timer.Tick += (_, _) => CheckGuard(session);
        timer.Start();
    }

    /// <summary>Records platform-session activity (throttled; the idle timeout of the platform session counts from here).</summary>
    internal static void HookActivity()
    {
        if (!_inputHooked)
        {
            _inputHooked = true;
            // keyboard / mouse clicks / wheel anywhere in the app count as activity for every open system (and for the platform session)
            InputManager.Current.PreProcessInput += (_, e) =>
            {
                if (e.StagingItem.Input is KeyboardEventArgs or MouseButtonEventArgs or MouseWheelEventArgs or TouchEventArgs)
                {
                    foreach (var s in Open.Values) s.Guard.Touch();
                    TouchPlatform();
                }
            };
        }
    }

    public static void TouchPlatform()
    {
        if (AppHost.Session is not { } me || DateTime.UtcNow - _lastPlatformTouch < TimeSpan.FromSeconds(20)) return;
        _lastPlatformTouch = DateTime.UtcNow;
        AppHost.Platform.Security.Touch(me);
    }

    private static void EndSession(SystemSession session, string reason, bool revoked)
    {
        session.GuardTimer?.Stop();
        if (revoked) { session.User.Revoke(reason); }
        AppHost.Log("Sessions").LogWarning("إنهاء جلسة {User} في النظام {Id}: {Reason}", session.User.UserName, session.SystemId, reason);
        if (CloseWindowsOf(session.SystemId)) { Ui.Info(reason, "انتهت الجلسة"); return; }
        Ui.Info(reason + "\nلم يعد بإمكانك حفظ أي تغيير؛ أغلق النوافذ المتبقية.", "انتهت الجلسة");
    }

    private static void CheckGuard(SystemSession session)
    {
        if (!Open.ContainsKey(session.SystemId)) { session.GuardTimer?.Stop(); return; }
        // the platform decides first: account disabled, assignment withdrawn/expired, sessions ended, idle platform session…
        if (AppHost.Session is not { } me) { EndSession(session, "تم تسجيل الخروج.", revoked: true); return; }
        if (AppHost.Platform.Security.CheckSystemSession(me, session.SystemId, session.User) is { } why) { EndSession(session, why, revoked: true); return; }
        switch (session.Guard.Check())
        {
            case Engines.Security.SessionCheckResult.Updated:
                session.User = session.Guard.Session;   // views read SystemSession.User per call, so new rights apply immediately
                AppHost.Log("Sessions").LogInformation("تحديث صلاحيات الجلسة للمستخدم {User} في النظام {Id}", session.User.UserName, session.SystemId);
                break;
            case Engines.Security.SessionCheckResult.Ended:
                session.GuardTimer?.Stop();
                var reason = session.Guard.EndReason ?? "انتهت الجلسة.";
                var revoked = session.Guard.IsRevoked;
                if (revoked) session.User.Revoke(reason); // every engine call is now denied
                AppHost.Log("Sessions").LogWarning("إنهاء جلسة {User} في النظام {Id}: {Reason}", session.User.UserName, session.SystemId, reason);
                // normal close path: windows with unsaved forms ask first, so an idle logout never silently discards input
                if (CloseWindowsOf(session.SystemId)) { Ui.Info(reason, "انتهت الجلسة"); return; }
                if (revoked) { Ui.Info(reason + "\nلم يعد بإمكانك حفظ أي تغيير؛ أغلق النوافذ المتبقية.", "انتهت الجلسة"); return; }
                // the user cancelled the close (so they are present): start a fresh idle period
                session.Guard.Touch();
                session.Guard.Reset();
                session.GuardTimer?.Start();
                break;
        }
    }

    /// <summary>Holds a reference for the lifetime of a window (released when it closes).
    /// Callers that Acquire temporarily must Release afterwards; the window keeps the system open.</summary>
    public static void Attach(SystemSession s, Window w)
    {
        s.RefCount++;
        var released = false;
        w.Closed += (_, _) => { if (released) return; released = true; Release(s); };
    }

    public static void Release(SystemSession s)
    {
        if (--s.RefCount > 0) return;
        if (!Open.Remove(s.SystemId)) return;
        s.Dispose();
        Data.Sqlite.SqliteDb.ReleaseAll();
        AppHost.Log("Sessions").LogInformation("إغلاق النظام {Id}", s.SystemId);
    }

    /// <summary>Closes all windows of a system (needed before restore/delete).</summary>
    public static bool CloseWindowsOf(string systemId)
    {
        if (!Open.ContainsKey(systemId)) return true;
        foreach (var w in Application.Current.Windows.OfType<ISystemWindow>().Where(w => w.SystemId == systemId).ToList())
            ((Window)w).Close();
        return !Open.ContainsKey(systemId);
    }

    public static void CloseAll()
    {
        foreach (var s in Open.Values.ToList()) s.Dispose();
        Open.Clear();
    }
}

public interface ISystemWindow { string SystemId { get; } }
