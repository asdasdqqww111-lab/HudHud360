using HudHud360.Core.Common;
using Microsoft.Extensions.Logging;

namespace HudHud360.Engines.Platform;

public sealed record AgentCycleResult(bool Consented, int JobsRun, int JobsSkippedLocked, int Failures);

/// <summary>
/// Work performed by the optional HudHud 360 local agent (Windows service) — or by tests. Does nothing unless the user gave
/// consent in the System Manager (platform setting <see cref="ConsentKey"/>). Never opens network connections.
/// Jobs: due automatic backups, workflow scheduler ticks per system, daily integrity check. Every job takes a lease first
/// (no duplicate runs with the desktop app or another agent) and is recorded in job_runs.
/// </summary>
public sealed class LocalAgent(PlatformService platform, ILogger? log = null, string? owner = null)
{
    public const string ConsentKey = "agent.consent";
    public const string BackupJob = "auto-backup";
    public static string WorkflowJob(string systemId) => "workflow-tick:" + systemId;
    public static string IntegrityJob(string systemId) => "integrity:" + systemId;

    public string Owner { get; } = owner ?? JobCoordinator.NewOwner("agent");
    private JobCoordinator Jobs => platform.Jobs;

    public bool HasConsent => platform.GetSetting(ConsentKey) == "1";

    public AgentCycleResult RunCycle(CancellationToken ct = default)
    {
        if (!HasConsent) return new AgentCycleResult(false, 0, 0, 0);
        int run = 0, locked = 0, failed = 0;
        void Job(string job, string? systemId, TimeSpan ttl, Func<string?> work)
        {
            if (ct.IsCancellationRequested) return;
            if (!Jobs.TryAcquire(job, Owner, ttl)) { locked++; return; }
            var started = DateTime.UtcNow;
            try
            {
                var msg = work();
                Jobs.LogRun(job, systemId, Owner, "نجاح", msg, started);
                run++;
            }
            catch (Exception ex) when (ex is HudHudException or IOException or UnauthorizedAccessException or InvalidOperationException
                                           or Microsoft.Data.Sqlite.SqliteException or global::System.Security.Cryptography.CryptographicException)
            {
                failed++;
                log?.LogError(ex, "Agent job {Job} failed", job);
                Jobs.LogRun(job, systemId, Owner, "فشل", ex.Message, started);
                platform.LogEvent("Error", "الخدمة المحلية", $"فشل «{job}»: {ex.Message}", systemId);
            }
            finally { Jobs.Release(job, Owner); }
        }

        Job(BackupJob, null, TimeSpan.FromMinutes(30), () =>
        {
            var done = platform.RunDueAutoBackupsCore();
            return done.Count == 0 ? "لا توجد نسخ مستحقة" : "نسخ: " + string.Join("، ", done);
        });
        foreach (var s in platform.SystemsCore())
        {
            if (ct.IsCancellationRequested) break;
            Job(WorkflowJob(s.SystemId), s.SystemId, TimeSpan.FromMinutes(5), () =>
            {
                using var sys = platform.OpenCore(s.SystemId);
                return $"تمت معالجة {sys.Workflows.Tick()} عنصر";
            });
            var last = s.IntegrityCheckedAt;
            if (last is null || DateTime.UtcNow - last.Value > TimeSpan.FromHours(24))
                Job(IntegrityJob(s.SystemId), s.SystemId, TimeSpan.FromMinutes(30), () =>
                {
                    var r = platform.CheckIntegrityCore(s.SystemId);
                    if (r.Ok) return r.Status;
                    platform.Notify("سلامة البيانات", "مشكلة في سلامة نظام", $"{s.Name}: {string.Join("؛ ", r.Problems)}", true, s.SystemId);
                    throw new HudHudException(ErrorCategory.Integrity, string.Join("؛ ", r.Problems));
                });
        }
        return new AgentCycleResult(true, run, locked, failed);
    }
}
