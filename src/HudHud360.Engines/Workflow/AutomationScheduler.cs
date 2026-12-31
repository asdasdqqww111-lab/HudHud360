using Microsoft.Extensions.Logging;

namespace HudHud360.Engines.Workflow;

/// <summary>
/// Local in-process scheduler: periodically resumes delayed workflow runs, fires schedule/date triggers and overdue-task
/// notifications. Runs while the system is open in HudHud 360; when the user has opted into the optional local agent
/// (HudHud360Agent Windows service), the agent runs the same ticks while the app is closed. A DB lease (workflow-tick:{id})
/// guarantees that a tick never runs in both processes at once. No network activity.
/// </summary>
public sealed class AutomationScheduler : IDisposable
{
    private readonly SystemServices _sys;
    private readonly Timer _timer;
    private int _running;
    public DateTime? LastTick { get; private set; }
    public string? LastError { get; private set; }
    /// <summary>Cycles skipped because another process (e.g. the local agent) held the lease.</summary>
    public int SkippedLocked { get; private set; }
    public event Action<int>? Ticked;

    private readonly Func<bool>? _acquire;
    private readonly Action? _release;
    private volatile bool _disposed;

    /// <param name="acquire">Optional cross-process lease (see JobCoordinator); when it returns false another process runs the job.</param>
    public AutomationScheduler(SystemServices sys, TimeSpan? interval = null, Func<bool>? acquire = null, Action? release = null)
    {
        _sys = sys; _acquire = acquire; _release = release;
        var every = interval ?? TimeSpan.FromSeconds(30);
        _timer = new Timer(_ => TickSafe(), null, TimeSpan.FromSeconds(5), every);
    }

    /// <summary>Runs one scheduler cycle now (also used by tests). Re-entrant calls are ignored.</summary>
    public int TickSafe()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return 0;
        var leased = false;
        try
        {
            if (_disposed) return 0; // disposal won the race: never touch the (released) system
            if (_acquire is not null && !(leased = _acquire())) { SkippedLocked++; return 0; }
            var n = _sys.Workflows.Tick();
            LastTick = DateTime.Now; LastError = null;
            Ticked?.Invoke(n);
            return n;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _sys.Context.Logger.LogError(ex, "فشل دورة المجدول المحلي");
            return 0;
        }
        finally
        {
            if (leased) _release?.Invoke();
            Interlocked.Exchange(ref _running, 0);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        // Let a tick that already started finish BEFORE the caller releases the system engine,
        // so it can never invoke a disposed engine (bounded wait; ticks are short).
        for (var i = 0; i < 2000 && Volatile.Read(ref _running) == 1; i++) Thread.Sleep(2);
    }
}
