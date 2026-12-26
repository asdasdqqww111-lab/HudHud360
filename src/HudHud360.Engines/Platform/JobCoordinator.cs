using Dapper;
using HudHud360.Data.Sqlite;

namespace HudHud360.Engines.Platform;

public sealed record JobRun(long Id, string StartedAt, string Job, string? SystemId, string Owner, string Status, string? Message, long DurationMs);

/// <summary>
/// Cross-process coordination through HudHud360.Platform.db: an atomic lease per job (so the desktop app and the optional
/// local agent never run the same scheduled job at the same time) and a persistent run log.
/// </summary>
public sealed class JobCoordinator(string platformDbPath)
{
    private readonly SqliteDb _db = new(platformDbPath);

    /// <summary>A unique owner id for this process/component, e.g. "agent@PC:1234:ab12".</summary>
    public static string NewOwner(string component) => $"{component}@{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..6]}";

    /// <summary>Takes or renews the lease when it is free, expired, or already ours. Atomic (single UPSERT statement).</summary>
    public bool TryAcquire(string job, string owner, TimeSpan ttl)
    {
        var now = DateTime.UtcNow;
        using var c = _db.Open();
        var changed = c.Execute("""
            INSERT INTO job_leases(Job, Owner, ExpiresAt) VALUES (@job, @owner, @exp)
            ON CONFLICT(Job) DO UPDATE SET Owner = excluded.Owner, ExpiresAt = excluded.ExpiresAt
            WHERE job_leases.ExpiresAt < @now OR job_leases.Owner = @owner
            """, new { job, owner, exp = now.Add(ttl).ToString("o"), now = now.ToString("o") });
        return changed == 1;
    }

    public void Release(string job, string owner)
    {
        using var c = _db.Open();
        c.Execute("DELETE FROM job_leases WHERE Job = @job AND Owner = @owner", new { job, owner });
    }

    public string? CurrentOwner(string job)
    {
        using var c = _db.Open();
        return c.ExecuteScalar<string?>("SELECT Owner FROM job_leases WHERE Job = @job AND ExpiresAt >= @now", new { job, now = DateTime.UtcNow.ToString("o") });
    }

    public void LogRun(string job, string? systemId, string owner, string status, string? message, DateTime startedUtc)
    {
        using var c = _db.Open();
        c.Execute("INSERT INTO job_runs(StartedAt, Job, SystemId, Owner, Status, Message, DurationMs) VALUES (@s, @job, @sid, @owner, @status, @msg, @d)",
            new { s = startedUtc.ToString("o"), job, sid = systemId, owner, status, msg = message is { Length: > 2000 } ? message[..2000] : message, d = (long)(DateTime.UtcNow - startedUtc).TotalMilliseconds });
        // bounded log: keep the most recent 5000 runs
        c.Execute("DELETE FROM job_runs WHERE Id <= (SELECT Id FROM job_runs ORDER BY Id DESC LIMIT 1 OFFSET 5000)");
    }

    public List<JobRun> Runs(int limit = 200)
    {
        using var c = _db.Open();
        return c.Query<JobRun>("SELECT Id, StartedAt, Job, SystemId, Owner, Status, Message, DurationMs FROM job_runs ORDER BY Id DESC LIMIT @limit", new { limit }).ToList();
    }
}
