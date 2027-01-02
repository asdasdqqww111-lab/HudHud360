using System.Windows;
using System.Windows.Threading;
using HudHud360.Core.Common;
using Microsoft.Extensions.Logging;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// Sign-in → home → sign-out cycle of the desktop application.
/// Platform administrators get the Systems Manager (building, platform resources, security centre);
/// every other account gets the end-user home with only the systems assigned to it. Which window is shown is a convenience:
/// each operation is authorized again by the services with the platform session.
/// </summary>
public static class PlatformShell
{
    private static DispatcherTimer? _guard;
    private static bool _signingOut;

    /// <summary>Shows sign-in (or the first-run setup) and opens the right home. Returns false when the user quit.</summary>
    public static bool Start()
    {
        var app = Application.Current;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SystemSessions.HookActivity();
        var s = LoginWindow.Ask();
        if (s is null) return false;
        AppHost.Session = s;
        AppHost.Log("Shell").LogInformation("دخول {User} إلى المنصة (مدير منصة: {Admin})", s.UserName, s.IsPlatformAdmin);
        // Phase 4 §7 plugin Safe Mode: two consecutive unclean boots disable suspected plugins (admin only).
        if (s.IsPlatformAdmin)
        {
            try { PluginSafeModeHost.CheckAtStartup(s); }
            catch (Exception ex) { AppHost.Log("Shell").LogWarning(ex, "تعذر فحص الوضع الآمن للإضافات"); }
        }
        // Phase 4 §7 first-run onboarding: a platform admin with zero systems gets the 3-path wizard (skippable).
        if (s.IsPlatformAdmin)
        {
            try
            {
                if (AppHost.Platform.Systems(s).Count == 0)
                    new Manager.FirstRunWizard().ShowDialog();
            }
            catch (Exception ex) { AppHost.Log("Shell").LogWarning(ex, "تعذر عرض معالج البداية — سيُفتح البيت مباشرة"); }
        }
        Window home = s.IsPlatformAdmin ? new Manager.ManagerWindow() : new Home.UserHomeWindow();
        app.MainWindow = home;
        home.Closed += (_, _) =>
        {
            if (_signingOut) return;
            EndPlatformSession("تسجيل خروج");
            app.Shutdown();
        };
        home.Show();
        StartGuard();
        return true;
    }

    /// <summary>Re-validates the platform session every 30 s (disabled account, ended sessions, idle timeout, changed password…).</summary>
    private static void StartGuard()
    {
        _guard?.Stop();
        _guard = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _guard.Tick += (_, _) =>
        {
            if (AppHost.Session is not { } me) return;
            try { AppHost.Platform.Security.Verify(me); }
            catch (HudHudException ex) when (ex.Category == ErrorCategory.Security)
            {
                SignOut(ex.Message, alreadyEnded: true);
            }
        };
        _guard.Start();
    }

    private static void EndPlatformSession(string reason)
    {
        _guard?.Stop();
        if (AppHost.Session is { } me)
        {
            try { AppHost.Platform.Security.Logout(me, reason); }
            catch (HudHudException ex) { AppHost.Log("Shell").LogWarning(ex, "تعذر تسجيل الخروج"); }
        }
        AppHost.Session = null;
    }

    /// <summary>Closes every window (unsaved forms ask first), ends the platform session and returns to the sign-in window.</summary>
    public static void SignOut(string? reason = null, bool alreadyEnded = false)
    {
        if (_signingOut) return;
        var app = Application.Current;
        var others = app.Windows.OfType<Window>().Where(w => w != app.MainWindow).ToList();
        foreach (var w in others) w.Close();
        if (!alreadyEnded && app.Windows.OfType<ISystemWindow>().Any()) return;   // the user kept a window with unsaved input open
        _signingOut = true;
        try
        {
            foreach (var w in app.Windows.OfType<Window>().ToList()) w.Close();
            SystemSessions.CloseAll();
            Data.Sqlite.SqliteDb.ReleaseAll();
            if (alreadyEnded) { _guard?.Stop(); AppHost.Session = null; }
            else EndPlatformSession("تسجيل خروج");
            if (reason is not null) Ui.Info(reason, "انتهت الجلسة");
        }
        finally { _signingOut = false; }
        if (!Start()) app.Shutdown();
    }
}
