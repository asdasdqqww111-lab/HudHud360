using System.IO;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Security;
using HudHud360.Security;
using Microsoft.Extensions.DependencyInjection;
using HudHud360.Engines.Logging;
using Microsoft.Extensions.Logging;

namespace HudHud360.App.Infrastructure;

/// <summary>Composition root. Portable mode is enabled by a "portable.flag" file next to the executable (data stays beside the app).</summary>
public static class AppHost
{
    public static IServiceProvider Services { get; private set; } = null!;
    public static PlatformPaths Paths { get; private set; } = null!;
    public static bool IsPortable { get; private set; }
    public static PlatformService Platform => Services.GetRequiredService<PlatformService>();
    public static ILogger Log(string category) => Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);

    /// <summary>The signed-in platform account (null before sign-in / after sign-out).</summary>
    public static PlatformSession? Session { get; set; }

    /// <summary>The current platform session; throws a security error when nobody is signed in.</summary>
    public static PlatformSession S => Session ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Security, "يجب تسجيل الدخول أولاً.");

    /// <summary>UI convenience only (what to show). Every operation is still authorized by the services.</summary>
    public static bool IsAdmin => Session is { IsPlatformAdmin: true };

    /// <summary>Asks the signed-in administrator to confirm the password for a sensitive operation.</summary>
    public static bool Reauthenticate(string operation)
    {
        if (Session is null) return false;
        while (true)
        {
            var pw = Ui.PromptPassword("تأكيد الهوية", $"العملية «{operation}» حساسة. أدخل كلمة مرورك للمتابعة:");
            if (pw is null) return false;
            try { Platform.Security.Reauthenticate(Session, pw); return true; }
            catch (Core.Common.HudHudException ex) when (ex.Category == Core.Common.ErrorCategory.Security)
            {
                Ui.Error(ex.Message, "تأكيد الهوية");
                if (ex.Message.StartsWith("انتهت الجلسة", StringComparison.Ordinal)) return false;
            }
        }
    }

    public static void Build()
    {
        var exeDir = AppContext.BaseDirectory;
        IsPortable = File.Exists(Path.Combine(exeDir, "portable.flag"));
        Paths = new PlatformPaths(IsPortable ? PlatformPaths.DefaultPortableRoot(exeDir) : PlatformPaths.DefaultInstalledRoot());
        Paths.EnsureCreated();

        var sc = new ServiceCollection();
        sc.AddLogging(b => b.ClearProviders().SetMinimumLevel(LogLevel.Information).AddProvider(new FileLoggerProvider(Paths.Logs)));
        sc.AddSingleton(Paths);
        sc.AddSingleton<ISecretProtector>(_ => SecretProtectorFactory.Create(Paths.KeyFile));
        sc.AddSingleton(sp => new PlatformService(sp.GetRequiredService<PlatformPaths>(), sp.GetRequiredService<ISecretProtector>(), sp.GetRequiredService<ILoggerFactory>()));
        sc.AddSingleton<ThemeService>();
        sc.AddSingleton<Manager.ManagerViewModel>();
        Services = sc.BuildServiceProvider();
    }
}
