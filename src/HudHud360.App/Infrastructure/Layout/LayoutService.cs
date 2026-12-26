using System.IO;
using System.Windows;
using System.Windows.Threading;
using HudHud360.Core.Ui;
using Microsoft.Extensions.Logging;

namespace HudHud360.App.Infrastructure.Layout;

/// <summary>Windows that own a layout scope ("studio-{id}", "runtime-{id}", "manager"). Panels find their scope through their window.</summary>
public interface ILayoutScope
{
    string LayoutScope { get; }
}

/// <summary>
/// Application-wide access to the <see cref="LayoutStore"/> with debounced autosave. Layout files live in {Root}/Layouts,
/// apart from system databases (closing panels or switching layouts never touches business data).
/// </summary>
public static class LayoutService
{
    private static LayoutStore? _store;
    private static DispatcherTimer? _timer;
    private static readonly HashSet<string> Dirty = new(StringComparer.Ordinal);

    public static LayoutStore Store => _store ??= new LayoutStore(Path.Combine(AppHost.Paths.Root, "Layouts"), AppHost.Log("Layout"));

    /// <summary>Raised (with the scope) after a named layout was switched/imported/reset so every host re-applies its state.</summary>
    public static event Action<string>? LayoutReplaced;

    public static string ScopeOf(DependencyObject? d)
    {
        var w = d is null ? null : Window.GetWindow(d);
        return w is ILayoutScope s ? s.LayoutScope : LayoutStore.GlobalScope;
    }

    /// <summary>Schedules an autosave of a scope (1.5 s debounce so dragging a splitter does not write on every pixel).</summary>
    public static void MarkDirty(string scope)
    {
        lock (Dirty) Dirty.Add(scope);
        if (Application.Current?.Dispatcher is not { } disp) return;
        disp.BeginInvoke(() =>
        {
            _timer ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => Flush(), disp) { IsEnabled = false };
            _timer.Stop(); _timer.Start();
        });
    }

    /// <summary>Writes every pending scope. Called by the timer, when windows close and at application exit.</summary>
    public static void Flush()
    {
        _timer?.Stop();
        string[] scopes;
        lock (Dirty) { scopes = [.. Dirty]; Dirty.Clear(); }
        foreach (var s in scopes)
        {
            try { Store.Save(s); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a failed layout write must never disturb the user's work: keep it pending and log it
                lock (Dirty) Dirty.Add(s);
                AppHost.Log("Layout").LogWarning(ex, "Could not save layout {Scope}", s);
            }
        }
    }

    public static void RaiseReplaced(string scope)
    {
        MarkDirty(scope);
        LayoutReplaced?.Invoke(scope);
    }

    /// <summary>Shows (once per scope and session) the repairs made while loading a damaged layout file.</summary>
    public static void ReportProblems(string scope)
    {
        var key = LayoutStore.SafeScope(scope);
        if (!Store.Problems.Remove(key, out var problems) || problems.Count == 0) return;
        var serious = problems.Where(p => p.Contains("تالف", StringComparison.Ordinal) || p.Contains("استُعيد", StringComparison.Ordinal)).ToList();
        if (serious.Count > 0)
            Application.Current?.Dispatcher.BeginInvoke(() => Ui.Info("تم إصلاح تخطيط الواجهة تلقائياً (لم تتأثر أي بيانات):\n• " + string.Join("\n• ", serious.Take(5)), "تخطيط الواجهة"));
    }

    /// <summary>The visible desktop area (all monitors) in WPF units - used to pull floating windows back on screen.</summary>
    public static (double X, double Y, double W, double H) VirtualScreen() =>
        (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
}
