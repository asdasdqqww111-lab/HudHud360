namespace HudHud360.Core.Common;

/// <summary>Local performance classification against the Phase 4 budgets (measurement only, never sent anywhere).</summary>
public enum PerfVerdict { WithinBudget, OverBudget }

/// <summary>One locally measured operation duration.</summary>
public sealed record PerfSample(string Name, double Milliseconds, PerfVerdict Verdict, DateTime At);

/// <summary>
/// Lightweight local-only timing (Phase 4): Stopwatch measurements recorded in memory (and optionally appended
/// to a local log file by the host). Budgets: app startup &lt; 2000ms, form open &lt; 150ms, table open &lt; 250ms.
/// Nothing leaves the device; there is deliberately no network surface here.
/// </summary>
public sealed class PerfTelemetry
{
    public static readonly IReadOnlyDictionary<string, double> Budgets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
    {
        ["startup"] = 2000,
        ["form-open"] = 150,
        ["table-open"] = 250,
        ["screen-open"] = 250,
    };

    private readonly List<PerfSample> _samples = [];
    private readonly Func<DateTime> _clock;

    public PerfTelemetry(Func<DateTime>? clock = null) => _clock = clock ?? (() => DateTime.Now);

    public IReadOnlyList<PerfSample> Samples => _samples;

    public PerfSample Record(string name, double milliseconds)
    {
        var budget = Budgets.TryGetValue(name, out var b) ? b : double.MaxValue;
        var sample = new PerfSample(name, milliseconds, milliseconds <= budget ? PerfVerdict.WithinBudget : PerfVerdict.OverBudget, _clock());
        _samples.Add(sample);
        return sample;
    }

    /// <summary>Times <paramref name="work"/> with a Stopwatch and records it under <paramref name="name"/>.</summary>
    public T Measure<T>(string name, Func<T> work)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try { return work(); }
        finally { sw.Stop(); Record(name, sw.Elapsed.TotalMilliseconds); }
    }

    public void Measure(string name, Action work) => Measure<object?>(name, () => { work(); return null; });

    /// <summary>Slowest samples first (for a diagnostics view); newest first within equal durations.</summary>
    public IEnumerable<PerfSample> Slowest(int max = 10) =>
        _samples.OrderByDescending(s => s.Milliseconds).ThenByDescending(s => s.At).Take(max);

    public IEnumerable<PerfSample> OverBudget() => _samples.Where(s => s.Verdict == PerfVerdict.OverBudget);
}

/// <summary>
/// Idle-lock decision (Phase 4), kept pure so it is unit-testable without timers or P/Invoke.
/// The App supplies real last-input timestamps (keyboard/mouse activity); this decides lock vs stay open.
/// </summary>
public static class IdleLockPolicy
{
    /// <summary>Allowed timeout choices offered in settings (0 = disabled).</summary>
    public static readonly int[] AllowedMinutes = [0, 5, 15, 30];

    public static bool IsAllowed(int minutes) => AllowedMinutes.Contains(minutes);

    public static bool ShouldLock(DateTime now, DateTime lastInputAt, int timeoutMinutes) =>
        timeoutMinutes > 0 && now - lastInputAt >= TimeSpan.FromMinutes(timeoutMinutes);
}
