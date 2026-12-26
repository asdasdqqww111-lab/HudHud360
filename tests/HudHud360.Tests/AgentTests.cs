using HudHud360.Engines.Platform;
using HudHud360.Engines.Workflow;

namespace HudHud360.Tests;

/// <summary>Optional local agent: consent gate, cross-process leases (no duplicate runs), run log, error isolation.</summary>
[Trait("Category", "IntegrationTests")]
public class AgentTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private void EnableAutoBackup(SystemServices sys)
    {
        var d = sys.Context.CloneDesign();
        d.Settings.AutoBackupHours = 1;
        sys.Context.SaveDesign(d, "admin");
    }

    [Fact]
    public void Agent_does_nothing_without_explicit_consent()
    {
        var (info, sys, _) = _env.NewSystem();
        EnableAutoBackup(sys);
        var agent = new LocalAgent(_env.Platform);
        var r = agent.RunCycle();
        Assert.False(r.Consented);
        Assert.Equal(0, r.JobsRun);
        Assert.DoesNotContain(_env.Platform.Backups(_env.PlatformAdmin, info.SystemId), b => b.Kind == "auto");
        Assert.Empty(_env.Platform.Jobs.Runs());
    }

    [Fact]
    public void With_consent_agent_backs_up_ticks_workflows_checks_integrity_and_logs_runs()
    {
        var (info, sys, _) = _env.NewSystem();
        EnableAutoBackup(sys);
        _env.Platform.SetSetting(_env.PlatformAdmin, LocalAgent.ConsentKey, "1");
        var r = new LocalAgent(_env.Platform).RunCycle();
        Assert.True(r.Consented);
        Assert.Equal(0, r.Failures);
        Assert.Single(_env.Platform.Backups(_env.PlatformAdmin, info.SystemId), b => b.Kind == "auto");
        var runs = _env.Platform.Jobs.Runs();
        Assert.Contains(runs, x => x.Job == LocalAgent.BackupJob && x.Status == "نجاح");
        Assert.Contains(runs, x => x.Job == LocalAgent.WorkflowJob(info.SystemId) && x.Status == "نجاح");
        Assert.Contains(runs, x => x.Job == LocalAgent.IntegrityJob(info.SystemId));
        // second cycle: backup no longer due → no second backup (no duplicates)
        new LocalAgent(_env.Platform).RunCycle();
        Assert.Single(_env.Platform.Backups(_env.PlatformAdmin, info.SystemId), b => b.Kind == "auto");
        Assert.Null(_env.Platform.Jobs.CurrentOwner(LocalAgent.BackupJob)); // leases released
    }

    [Fact]
    public void Lease_is_exclusive_until_released_or_expired()
    {
        var jobs = _env.Platform.Jobs;
        Assert.True(jobs.TryAcquire("j", "A", TimeSpan.FromMinutes(5)));
        Assert.False(jobs.TryAcquire("j", "B", TimeSpan.FromMinutes(5)));
        Assert.True(jobs.TryAcquire("j", "A", TimeSpan.FromMinutes(5))); // renew own lease
        jobs.Release("j", "B"); // not the owner → no effect
        Assert.Equal("A", jobs.CurrentOwner("j"));
        jobs.Release("j", "A");
        Assert.True(jobs.TryAcquire("j", "B", TimeSpan.FromMilliseconds(1)));
        Thread.Sleep(20);
        Assert.True(jobs.TryAcquire("j", "C", TimeSpan.FromMinutes(1))); // expired lease can be taken over (crashed owner)
    }

    [Fact]
    public void Concurrent_contenders_get_exactly_one_lease()
    {
        var jobs = _env.Platform.Jobs;
        var winners = 0;
        Parallel.For(0, 16, i => { if (jobs.TryAcquire("race", "owner" + i, TimeSpan.FromMinutes(1))) Interlocked.Increment(ref winners); });
        Assert.Equal(1, winners);
    }

    [Fact]
    public void Agent_skips_jobs_held_by_the_desktop_app_and_app_scheduler_skips_jobs_held_by_agent()
    {
        var (info, sys, _) = _env.NewSystem();
        EnableAutoBackup(sys);
        _env.Platform.SetSetting(_env.PlatformAdmin, LocalAgent.ConsentKey, "1");
        var jobs = _env.Platform.Jobs;
        Assert.True(jobs.TryAcquire(LocalAgent.BackupJob, "app-1", TimeSpan.FromMinutes(5)));
        var r = new LocalAgent(_env.Platform).RunCycle();
        Assert.True(r.JobsSkippedLocked >= 1);
        Assert.DoesNotContain(_env.Platform.Backups(_env.PlatformAdmin, info.SystemId), b => b.Kind == "auto");

        var job = LocalAgent.WorkflowJob(info.SystemId);
        Assert.True(jobs.TryAcquire(job, "agent-1", TimeSpan.FromMinutes(5)));
        using var sched = new AutomationScheduler(sys, TimeSpan.FromHours(1), () => jobs.TryAcquire(job, "app-2", TimeSpan.FromMinutes(5)), () => jobs.Release(job, "app-2"));
        Assert.Equal(0, sched.TickSafe());
        Assert.Equal(1, sched.SkippedLocked);
        jobs.Release(job, "agent-1");
        sched.TickSafe();
        Assert.Equal(1, sched.SkippedLocked);
        Assert.Null(jobs.CurrentOwner(job));
    }

    [Fact]
    public void A_failing_job_is_logged_and_does_not_stop_other_jobs()
    {
        var (bad, badSys, _) = _env.NewSystem("نظام تالف");
        var (good, goodSys, _) = _env.NewSystem("نظام سليم");
        EnableAutoBackup(goodSys);
        _env.Close(badSys);
        Data.Sqlite.SqliteDb.ReleaseAll();
        Directory.Delete(bad.StoragePath, true); // simulate a missing/damaged system folder
        _env.Platform.SetSetting(_env.PlatformAdmin, LocalAgent.ConsentKey, "1");
        var r = new LocalAgent(_env.Platform).RunCycle();
        Assert.True(r.Failures >= 1);
        Assert.Contains(_env.Platform.Jobs.Runs(), x => x.SystemId == bad.SystemId && x.Status == "فشل");
        Assert.Contains(_env.Platform.Jobs.Runs(), x => x.Job == LocalAgent.WorkflowJob(good.SystemId) && x.Status == "نجاح");
    }
}
