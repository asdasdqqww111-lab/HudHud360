using System.Threading;
using System.Windows;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Ui;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using HudHud360.Core.Common;

namespace HudHud360.App;

public partial class App : Application
{
    private Mutex? _single;
    private IdleLockService? _idleLock;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Infrastructure.UiLanguage.Register();
        DispatcherUnhandledException += OnDispatcherError;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => LogFatal(a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { LogFatal(a.Exception); a.SetObserved(); };

        _single = new Mutex(true, @"Local\HudHud360.SingleInstance", out var isNew);
        if (!isNew)
        {
            Ui.Info($"{Brand.Name} يعمل بالفعل. استخدم النافذة المفتوحة.", Brand.Name);
            Shutdown(); return;
        }

        try
        {
            AppHost.Build();
            // No third-party licensed controls are used (see docs/Syncfusion-Pilot-Plan.md §10),
            // so startup performs no license registration and needs no key.
            var theme = AppHost.Services.GetRequiredService<ThemeService>();
            // a saved appearance customization (from the Settings screen) wins over the legacy dark/light setting;
            // any problem reading it falls back to the legacy behaviour — appearance must never block startup.
            AppearancePrefs? appearance = null;
            try { appearance = AppearanceStore.LoadIfExists(AppHost.Paths.Root); }
            catch (Exception ex) { AppHost.Log("App").LogWarning(ex, "تعذر قراءة تخصيص المظهر المحفوظ — سيُستخدم المظهر الافتراضي"); }
            var dark = appearance?.IsDarkEffective ?? AppHost.Platform.GetSetting("theme") != "light";
            new SplashScreen(dark ? "Assets/splash.png" : "Assets/splash-light.png").Show(autoClose: true);
            if (appearance is not null) theme.ApplyAppearance(appearance);
            else theme.ApplyPlatform(dark, AppHost.Platform.GetSetting("highContrast") switch
            {
                "1" => true, "0" => false, _ => SystemParameters.HighContrast
            });
            ThemeService.RegisterPopupThemeInheritance();
            // Phase 4: idle auto-lock host (per-system timeouts; no-op until a system sets IdleLockMinutes).
            _idleLock = new IdleLockService();
            _idleLock.Start();
            WindowChromeHelper.Register();
            AppHost.Log("App").LogInformation("بدء تشغيل هدهد ٣٦٠ {Version} (محمول: {Portable}) في {Root}", typeof(App).Assembly.GetName().Version, AppHost.IsPortable, AppHost.Paths.Root);
        }
        catch (Exception ex)
        {
            Ui.Error($"تعذر بدء تشغيل {Brand.Name}:\n" + ex.Message, "خطأ في التشغيل");
            Shutdown(1); return;
        }

        // 1.3: sessions left open by a crash are closed in the platform log, then sign-in (or the secure first-run setup)
        try { AppHost.Platform.Security.EndStaleSessions(); }
        catch (Core.Common.HudHudException ex) { AppHost.Log("App").LogWarning(ex, "تعذر إغلاق الجلسات القديمة"); }
        // reproducible startup metric: process start -> first rendered frame of the first window (sign-in) (see docs/Performance-Report.md)
        LoginWindow.FirstRendered += () =>
        {
            using var proc = global::System.Diagnostics.Process.GetCurrentProcess();
            var ms = (DateTime.Now - proc.StartTime).TotalMilliseconds;
            AppHost.Log("App").LogInformation("زمن البدء حتى ظهور نافذة الدخول: {StartupMs:F0} م.ث، ذاكرة العملية: {WorkingSetMb:F0} م.ب",
                ms, proc.WorkingSet64 / 1048576.0);
        };
        if (!PlatformShell.Start()) Shutdown();
    }

    private void OnDispatcherError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorHandler.Handle(e.Exception, "Dispatcher");
        e.Handled = true;
    }

    private static void LogFatal(Exception? ex)
    {
        if (ex is null || AppHost.Services is null) return;
        AppHost.Log("App").LogCritical(ex, "خطأ غير معالج");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        PluginSafeModeHost.RecordCleanShutdown(); // clean exit resets the plugin Safe-Mode boot counter
        if (AppHost.Paths is not null) Infrastructure.Layout.LayoutService.Flush(); // pending layout autosave (UI state only)
        SystemSessions.CloseAll();
        Data.Sqlite.SqliteDb.ReleaseAll();
        if (AppHost.Services is IDisposable d) d.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
