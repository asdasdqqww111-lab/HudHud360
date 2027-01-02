using HudHud360.Core.Common;

namespace HudHud360.Engines.Platform;

/// <summary>
/// Plugin host-version compatibility (Phase 4): a manifest declares MinAppVersion (existing) and optionally
/// MaxAppVersion (additive). Versions compare as dotted numerics ("1.10.0" &gt; "1.9.0"); unparseable treated as 0.
/// Comparison is inclusive on both ends.
/// </summary>
public static class PluginCompatibility
{
    public static int CompareVersions(string? a, string? b)
    {
        var pa = Parse(a); var pb = Parse(b);
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var diff = (i < pa.Length ? pa[i] : 0).CompareTo(i < pb.Length ? pb[i] : 0);
            if (diff != 0) return diff;
        }
        return 0;
    }

    private static int[] Parse(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return [];
        return v.Split('.', '-').Select(p => int.TryParse(p.Trim(), out var n) ? n : 0).ToArray();
    }

    /// <summary>True when <paramref name="hostVersion"/> lies within [MinAppVersion, MaxAppVersion] (empty Max = unbounded).</summary>
    public static bool IsCompatible(PluginManifest manifest, string hostVersion)
    {
        if (CompareVersions(hostVersion, manifest.MinAppVersion) < 0) return false;
        if (!string.IsNullOrWhiteSpace(manifest.MaxAppVersion) && CompareVersions(hostVersion, manifest.MaxAppVersion) > 0) return false;
        return true;
    }

    public static string Explain(PluginManifest manifest, string hostVersion) =>
        IsCompatible(manifest, hostVersion)
            ? "متوافق"
            : $"غير متوافق: الإضافة تتطلب تطبيقاً بين {manifest.MinAppVersion} و {(string.IsNullOrWhiteSpace(manifest.MaxAppVersion) ? "أحدث" : manifest.MaxAppVersion)} بينما هذا التطبيق {hostVersion}.";
}

/// <summary>
/// Crash-flag safe mode (Phase 4): the host records a boot attempt at startup and a clean-shutdown mark on exit.
/// Two consecutive attempts without a clean mark mean the last boots likely crashed — the next boot enters
/// Safe Mode (code plugins disabled, data untouched) and names the plugins that were enabled.
 /// State lives in one small JSON file under the app folder; corrupt state degrades to "unknown" (never crashes).
/// </summary>
public sealed class PluginSafeModeTracker
{
    public const int FailuresForSafeMode = 2;

    public sealed class State
    {
        public int ConsecutiveUncleanBoots { get; set; }
        public List<string> LastBootedPluginIds { get; set; } = [];
        public bool SafeModeAcknowledged { get; set; }
        public string? UpdatedAt { get; set; }
    }

    private readonly string _stateFile;
    private readonly Func<DateTime> _clock;

    public PluginSafeModeTracker(string stateFile, Func<DateTime>? clock = null)
    {
        _stateFile = stateFile;
        _clock = clock ?? (() => DateTime.Now);
    }

    private State Load()
    {
        try
        {
            return File.Exists(_stateFile)
                ? Json.Deserialize<State>(File.ReadAllText(_stateFile)) ?? new State()
                : new State();
        }
        catch { return new State(); }
    }

    private void Save(State s)
    {
        s.UpdatedAt = _clock().ToString("yyyy-MM-dd HH:mm:ss");
        var dir = Path.GetDirectoryName(Path.GetFullPath(_stateFile));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(_stateFile, Json.Serialize(s));
    }

    /// <summary>Call at boot BEFORE loading plugins. Returns true when Safe Mode should be active for this boot.
    /// Each call also records the attempt (a boot that never reaches <see cref="RecordCleanShutdown"/> counts).</summary>
    public bool BeginBoot(IEnumerable<string> enabledPluginIds)
    {
        var s = Load();
        var safe = s.ConsecutiveUncleanBoots >= FailuresForSafeMode && !s.SafeModeAcknowledged;
        s.ConsecutiveUncleanBoots++;
        s.LastBootedPluginIds = enabledPluginIds?.ToList() ?? [];
        Save(s);
        return safe;
    }

    /// <summary>Call on clean exit: resets the consecutive-failure counter.</summary>
    public void RecordCleanShutdown()
    {
        var s = Load();
        s.ConsecutiveUncleanBoots = 0;
        Save(s);
    }

    /// <summary>After the user reviews Safe Mode (and optionally disables the suspected plugin), acknowledge it so
    /// the very next boot is normal again; the counter restarts from this boot.</summary>
    public void AcknowledgeSafeMode()
    {
        var s = Load();
        s.SafeModeAcknowledged = true;
        s.ConsecutiveUncleanBoots = 0;
        Save(s);
    }

    public bool IsSafeModePending => Load().ConsecutiveUncleanBoots >= FailuresForSafeMode && !Load().SafeModeAcknowledged;
    public IReadOnlyList<string> SuspectedPluginIds => Load().LastBootedPluginIds;
}
