using HudHud360.Engines.Logging;
using HudHud360.Engines.Platform;
using HudHud360.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HudHud360.Agent;

/// <summary>
/// Optional HudHud 360 local agent (Windows service "HudHud360Agent"). Installed only when the user ticks the option in
/// the installer, and does nothing until consent is also given in the System Manager. No network access of any kind.
///   HudHud360.Agent.exe --data "C:\Users\me\AppData\Local\HudHud360"   (service / console)
///   HudHud360.Agent.exe --data "..." --once                             (one cycle, then exit; for diagnostics)
/// </summary>
public static class Program
{
    public const string ServiceName = "HudHud360Agent";

    public static int Main(string[] args)
    {
        var data = Arg(args, "--data") ?? PlatformPaths.DefaultInstalledRoot();
        if (!File.Exists(Path.Combine(data, "HudHud360.Platform.db")))
        {
            Console.Error.WriteLine($"{HudHud360.Core.Common.Brand.Name}: data folder not found or not initialised: {data}");
            return 2;
        }
        var paths = new PlatformPaths(data);
        var minutes = int.TryParse(Arg(args, "--interval-minutes"), out var m) ? Math.Clamp(m, 1, 24 * 60) : 5;

        var builder = Host.CreateApplicationBuilder(args);
        builder.Logging.ClearProviders().AddProvider(new FileLoggerProvider(paths.Logs, LogLevel.Information, "agent"));
        builder.Services.AddWindowsService(o => o.ServiceName = ServiceName);
        builder.Services.AddSingleton(paths);
        builder.Services.AddSingleton(sp => new PlatformService(paths, SecretProtectorFactory.Create(paths.KeyFile), sp.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton(new AgentOptions(TimeSpan.FromMinutes(minutes), args.Contains("--once")));
        builder.Services.AddHostedService<AgentWorker>();
        builder.Build().Run();
        return 0;
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

public sealed record AgentOptions(TimeSpan Interval, bool Once);

public sealed class AgentWorker(PlatformService platform, AgentOptions options, ILogger<AgentWorker> log, IHostApplicationLifetime life) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var agent = new LocalAgent(platform, log);
        log.LogInformation("هدهد ٣٦٠ agent started as {Owner}, interval {Interval}", agent.Owner, options.Interval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var r = await Task.Run(() => agent.RunCycle(stoppingToken), stoppingToken).ConfigureAwait(false);
                if (!r.Consented) log.LogInformation("No user consent (Manager → Settings → local agent). Idle.");
                else log.LogInformation("Cycle: {Run} run, {Locked} skipped (lease held elsewhere), {Failed} failed", r.JobsRun, r.JobsSkippedLocked, r.Failures);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            // a failing cycle must never stop the service; each job already logs its own failure
            catch (Exception ex) when (ex is not OutOfMemoryException) { log.LogError(ex, "Agent cycle failed"); }
            if (options.Once) { life.StopApplication(); break; }
            try { await Task.Delay(options.Interval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
        log.LogInformation("هدهد ٣٦٠ agent stopped");
    }
}
