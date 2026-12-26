namespace HudHud360.Domain.Ui;

/// <summary>Where a panel lives inside its host. <see cref="Float"/> = detached into its own window.</summary>
public enum PanelDock { Start, End, Center, Top, Bottom, Float }

/// <summary>
/// Visibility state of a panel. These are deliberately distinct operations (UI spec, Part A):
/// <list type="bullet">
/// <item><see cref="Normal"/> - shown at its stored size.</item>
/// <item><see cref="Minimized"/> - collapsed to a thin strip with its title; one click restores it.</item>
/// <item><see cref="Maximized"/> - fills the whole host; the other panels are temporarily hidden (not closed).</item>
/// <item><see cref="Hidden"/> - temporarily hidden (Ctrl+Shift+number or the Panels menu shows it again at the same place/size).</item>
/// <item><see cref="Closed"/> - removed from the layout until re-opened from the Panels menu; its content and data are kept.</item>
/// </list>
/// </summary>
public enum PanelVisibility { Normal, Minimized, Maximized, Hidden, Closed }

/// <summary>Persisted state of one panel. Sizes are device-independent pixels (WPF units), so DPI changes do not distort them.</summary>
public sealed class PanelState
{
    public string Id { get; set; } = "";
    public PanelDock Dock { get; set; } = PanelDock.Start;
    public PanelVisibility State { get; set; } = PanelVisibility.Normal;
    /// <summary>Width (side panels) or height (top/bottom panels).</summary>
    public double Size { get; set; } = double.NaN;
    public int Order { get; set; }
    public bool Pinned { get; set; }
    /// <summary>Floating window bounds (only used while <see cref="Dock"/> is Float).</summary>
    public double FloatX { get; set; } = double.NaN;
    public double FloatY { get; set; } = double.NaN;
    public double FloatWidth { get; set; } = double.NaN;
    public double FloatHeight { get; set; } = double.NaN;
    /// <summary>Dock the panel returns to when its floating window is closed or re-docked.</summary>
    public PanelDock HomeDock { get; set; } = PanelDock.Start;
    public string? Group { get; set; }

    public PanelState Clone() => (PanelState)MemberwiseClone();
}

/// <summary>A whole layout of one surface (a window, a studio section...). Contains UI state only - never business data.</summary>
public sealed class UiLayout
{
    public const int CurrentVersion = 1;

    /// <summary>0 = written without a version (hand-made/imported); set to <see cref="CurrentVersion"/> by <see cref="LayoutRules.Migrate"/> on load.</summary>
    public int Version { get; set; }
    public string Name { get; set; } = "الافتراضي";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Panel states keyed by "host/panel" (e.g. "studio.screens/inspector").</summary>
    public Dictionary<string, PanelState> Panels { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Free numeric settings (column/row distributions, zoom, selected tab...) keyed by "host/key".</summary>
    public Dictionary<string, double> Values { get; set; } = new(StringComparer.Ordinal);

    public UiLayout Clone()
    {
        var c = (UiLayout)MemberwiseClone();
        c.Panels = Panels.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal);
        c.Values = new Dictionary<string, double>(Values, StringComparer.Ordinal);
        return c;
    }
}

/// <summary>On-disk file for one scope: the active layout, the last layout that loaded without problems, and the user's named layouts.</summary>
public sealed class LayoutFile
{
    public int Version { get; set; } = UiLayout.CurrentVersion;
    public string Scope { get; set; } = "";
    public string ActiveName { get; set; } = "الافتراضي";
    public UiLayout Current { get; set; } = new();
    public Dictionary<string, UiLayout> Named { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>Validation, repair and version migration of layouts. Pure logic - unit tested (LayoutTests).</summary>
public static class LayoutRules
{
    public const double MinPanelSize = 120, MaxPanelSize = 4000, MinFloatSize = 200, MinVisibleOnScreen = 80;
    public const int MaxNamedLayouts = 50, MaxNameLength = 60;

    /// <summary>
    /// Brings a loaded layout to <see cref="UiLayout.CurrentVersion"/>. Version 0 = a file without a version number
    /// (hand-written or imported): HomeDock is derived from Dock. Files from a NEWER version are kept and sanitised
    /// (unknown properties are ignored by the JSON reader), never rejected, so a downgrade does not lose the layout.
    /// </summary>
    public static UiLayout Migrate(UiLayout l)
    {
        if (l.Version < 1)
            foreach (var p in l.Panels.Values)
                if (p.Dock != PanelDock.Float) p.HomeDock = p.Dock;
        l.Version = UiLayout.CurrentVersion;
        return l;
    }

    /// <summary>
    /// Repairs anything that could make a panel unreachable or crash the UI: NaN/negative/huge sizes, unknown enums,
    /// floating windows outside every screen (they are pulled back into <paramref name="screen"/>), maximised duplicates.
    /// Returns the list of repairs (empty = the layout was already valid).
    /// </summary>
    public static List<string> Sanitize(UiLayout l, (double X, double Y, double W, double H)? screen = null)
    {
        var fixes = new List<string>();
        l.Panels ??= new(StringComparer.Ordinal);
        l.Values ??= new(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(l.Name)) { l.Name = "الافتراضي"; fixes.Add("اسم فارغ"); }
        foreach (var key in l.Panels.Keys.ToList())
        {
            var p = l.Panels[key];
            if (p is null || string.IsNullOrWhiteSpace(key)) { l.Panels.Remove(key); fixes.Add("لوحة بلا معرف"); continue; }
            p.Id = key;
            if (!Enum.IsDefined(p.Dock)) { p.Dock = PanelDock.Start; fixes.Add($"{key}: موضع غير معروف"); }
            if (!Enum.IsDefined(p.HomeDock) || p.HomeDock == PanelDock.Float) p.HomeDock = p.Dock == PanelDock.Float ? PanelDock.End : p.Dock;
            if (!Enum.IsDefined(p.State)) { p.State = PanelVisibility.Normal; fixes.Add($"{key}: حالة غير معروفة"); }
            if (!double.IsNaN(p.Size) && (double.IsInfinity(p.Size) || p.Size < MinPanelSize || p.Size > MaxPanelSize))
            {
                p.Size = double.IsInfinity(p.Size) || p.Size <= 0 ? double.NaN : Math.Clamp(p.Size, MinPanelSize, MaxPanelSize);
                fixes.Add($"{key}: حجم غير صالح");
            }
            if (p.Dock == PanelDock.Float)
            {
                if (!Finite(p.FloatWidth) || p.FloatWidth < MinFloatSize) { p.FloatWidth = 420; fixes.Add($"{key}: عرض النافذة العائمة"); }
                if (!Finite(p.FloatHeight) || p.FloatHeight < MinFloatSize) { p.FloatHeight = 520; fixes.Add($"{key}: ارتفاع النافذة العائمة"); }
                if (screen is { } s)
                {
                    p.FloatWidth = Math.Min(p.FloatWidth, Math.Max(MinFloatSize, s.W));
                    p.FloatHeight = Math.Min(p.FloatHeight, Math.Max(MinFloatSize, s.H));
                    var offscreen = !Finite(p.FloatX) || !Finite(p.FloatY)
                        || p.FloatX + p.FloatWidth < s.X + MinVisibleOnScreen || p.FloatX > s.X + s.W - MinVisibleOnScreen
                        || p.FloatY < s.Y || p.FloatY > s.Y + s.H - 40;
                    if (offscreen)
                    {
                        p.FloatX = s.X + (s.W - p.FloatWidth) / 2; p.FloatY = s.Y + (s.H - p.FloatHeight) / 2;
                        fixes.Add($"{key}: نافذة عائمة خارج الشاشة أعيدت إلى المنتصف");
                    }
                }
            }
        }
        // only one maximised panel per host
        foreach (var host in l.Panels.Values.Where(p => p.State == PanelVisibility.Maximized).GroupBy(p => HostOf(p.Id)))
            foreach (var extra in host.Skip(1)) { extra.State = PanelVisibility.Normal; fixes.Add($"{extra.Id}: أكثر من لوحة مكبرة"); }
        foreach (var k in l.Values.Where(v => !Finite(v.Value)).Select(v => v.Key).ToList()) { l.Values.Remove(k); fixes.Add($"{k}: قيمة غير صالحة"); }
        return fixes;
    }

    public static string HostOf(string panelKey) { var i = panelKey.LastIndexOf('/'); return i < 0 ? "" : panelKey[..i]; }

    public static string ValidateName(string? name)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) throw new ArgumentException("أدخل اسماً للتخطيط.");
        if (n.Length > MaxNameLength) throw new ArgumentException($"اسم التخطيط أطول من {MaxNameLength} حرفاً.");
        return n;
    }

    /// <summary>Merges global defaults under a scope layout: panels/values missing in <paramref name="scoped"/> come from <paramref name="global"/>.</summary>
    public static UiLayout Merge(UiLayout scoped, UiLayout? global)
    {
        var r = scoped.Clone();
        if (global is null) return r;
        foreach (var (k, v) in global.Panels) r.Panels.TryAdd(k, v.Clone());
        foreach (var (k, v) in global.Values) r.Values.TryAdd(k, v);
        return r;
    }

    private static bool Finite(double d) => !double.IsNaN(d) && !double.IsInfinity(d);
}
