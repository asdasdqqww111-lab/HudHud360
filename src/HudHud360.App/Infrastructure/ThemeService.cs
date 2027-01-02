using System.Windows;
using System.Windows.Media;
using HudHud360.Domain.Ui;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// The single source of every colour in the UI. A <see cref="ThemeDef"/> (platform theme or a system's own theme) is
/// resolved into a contrast-checked <see cref="ThemePalette"/> and published as the <c>Hh.*</c> dynamic brushes that all
/// styles in <c>Themes/Platform.xaml</c> use. The WPF <see cref="SystemColors"/> keys are overridden too, so any default
/// template we did not restyle (or a third-party control) follows the theme instead of falling back to white/blue.
/// </summary>
public sealed class ThemeService
{
    // Freeze each asset once, but bind the image *key* on each window. A system
    // can have the opposite theme from the platform at the same time.
    private static Lazy<ImageSource> Artwork(string path) => new(() =>
        Ui.Load("pack://application:,,,/HudHud360;component/" + path)
        ?? throw new InvalidOperationException($"Missing brand asset: {path}"));
    private static readonly Lazy<ImageSource> FullDark = Artwork("Assets/logo-full-dark.png");
    private static readonly Lazy<ImageSource> FullLight = Artwork("Assets/logo-full.png");
    private static readonly Lazy<ImageSource> MarkDark = Artwork("Assets/mark-dark.png");
    private static readonly Lazy<ImageSource> MarkLight = Artwork("Assets/mark.png");

    public ThemeDef Current { get; private set; } = new();
    public ThemePalette Palette { get; private set; } = ThemePalette.From(new ThemeDef());

    public static Color ParseColor(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try { return (Color)ColorConverter.ConvertFromString(hex.Trim()); }
        catch (FormatException) { return fallback; }
    }

    /// <summary>Returns a frozen brush for a valid color string, or null when the text is empty/invalid.</summary>
    public static Brush? TryBrush(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        var marker = Color.FromArgb(1, 2, 3, 4);
        var c = ParseColor(hex, marker);
        if (c == marker) return null;
        var b = new SolidColorBrush(c); b.Freeze(); return b;
    }

    public static Brush Brush(string? hex, Color fallback) { var b = new SolidColorBrush(ParseColor(hex, fallback)); b.Freeze(); return b; }

    private static Color C(Rgb c) => Color.FromRgb(c.R, c.G, c.B);
    private static SolidColorBrush B(Rgb c) { var b = new SolidColorBrush(C(c)); b.Freeze(); return b; }

    public void Apply(ThemeDef t, ResourceDictionary? target = null)
    {
        var r = target ?? Application.Current.Resources;
        var p = ThemePalette.From(t);
        if (target is null) { Current = t; Palette = p; }
        foreach (var (key, c) in p.Named()) r[key] = B(c);
        // Design-token layer refresh: the Hud.Txt.* brushes come from Named() above; notify window frames now too.
        if (target is null) WindowChromeHelper.SyncAll();
        r["Hh.BrandFull"] = (p.IsDark ? FullDark : FullLight).Value;
        r["Hh.BrandMark"] = (p.IsDark ? MarkDark : MarkLight).Value;
        DesignMetrics.Apply(r, t);
        r["Hh.Font"] = Ui.InterfaceFont(t.FontFamily);
        var shadow = Color.FromArgb(0x66, 0, 0, 0);
        r["Hh.ShadowColor"] = shadow;
        // translucent gold used only for drop-zone previews in the layout engine (never behind text)
        r["Hh.DropPreview"] = new SolidColorBrush(Color.FromArgb(0x55, p.Primary.R, p.Primary.G, p.Primary.B));

        // ---- default WPF templates and third-party controls read these keys: keep them on-theme
        r[SystemColors.WindowBrushKey] = B(p.Input);
        r[SystemColors.WindowTextBrushKey] = B(p.Text);
        r[SystemColors.ControlBrushKey] = B(p.Surface);
        r[SystemColors.ControlLightBrushKey] = B(p.Surface2);
        r[SystemColors.ControlLightLightBrushKey] = B(p.Focus);
        r[SystemColors.ControlDarkBrushKey] = B(p.Border);
        r[SystemColors.ControlDarkDarkBrushKey] = B(p.InputBorder);
        r[SystemColors.ControlTextBrushKey] = B(p.Text);
        r[SystemColors.GrayTextBrushKey] = B(p.DisabledText);
        r[SystemColors.HighlightBrushKey] = B(p.SelectionBg);
        r[SystemColors.HighlightTextBrushKey] = B(p.SelectionText);
        r[SystemColors.InactiveSelectionHighlightBrushKey] = B(p.SelectionBg);
        r[SystemColors.InactiveSelectionHighlightTextBrushKey] = B(p.SelectionText);
        r[SystemColors.MenuBrushKey] = B(p.Surface);
        r[SystemColors.MenuBarBrushKey] = B(p.Surface);
        r[SystemColors.MenuTextBrushKey] = B(p.Text);
        r[SystemColors.MenuHighlightBrushKey] = B(p.SelectionBg);
        r[SystemColors.InfoBrushKey] = B(p.Surface2);
        r[SystemColors.InfoTextBrushKey] = B(p.Text);
        r[SystemColors.HotTrackBrushKey] = B(p.PrimaryText);
        r[SystemColors.ActiveBorderBrushKey] = B(p.Primary);
        r[SystemColors.InactiveBorderBrushKey] = B(p.Border);
        r[SystemColors.ScrollBarBrushKey] = B(p.Surface);
        r[SystemColors.AppWorkspaceBrushKey] = B(p.Bg);
        r[SystemColors.WindowColorKey] = C(p.Input);
        r[SystemColors.ControlColorKey] = C(p.Surface);
        r[SystemColors.ControlTextColorKey] = C(p.Text);
        r[SystemColors.HighlightColorKey] = C(p.SelectionBg);
        r[SystemColors.HighlightTextColorKey] = C(p.SelectionText);
        r[SystemColors.GrayTextColorKey] = C(p.DisabledText);
        if (p.Corrections.Count > 0)
            Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(AppHost.Log("Theme"), "تصحيح تباين السمة «{Theme}»: {Fixes}", t.Name, string.Join("؛ ", p.Corrections));
    }

    /// <summary>Black or white text brush, whichever has the higher WCAG contrast on <paramref name="background"/> (labels drawn on chart fills, colour swatches...).</summary>
    public static Brush OnColor(Brush? background)
    {
        if (background is not SolidColorBrush s) return Brushes.Black;
        var bg = new Rgb(s.Color.R, s.Color.G, s.Color.B);
        return Contrast.Ratio(Rgb.White, bg) >= Contrast.Ratio(Rgb.Black, bg) ? Brushes.White : Brushes.Black;
    }

    public void ApplyPlatform(bool dark, bool highContrast = false) =>
        Apply(highContrast ? ThemePalette.HighContrast(dark) : dark ? new ThemeDef() : PlatformLight());

    /// <summary>
    /// Applies a saved appearance customization (Appearance &amp; UI Customization screen): the colour/typography/
    /// shape tokens go through the normal contrast-checked palette, then the customization-only effects are layered
    /// on top — gradient/image background, density-scaled row heights, shadow/motion/icon/sidebar tokens.
    /// </summary>
    public void ApplyAppearance(AppearancePrefs prefs)
    {
        var def = prefs.ToThemeDef();
        Apply(def);
        var r = Application.Current.Resources;
        if (AppearanceBackgrounds.BrushFor(prefs) is { } background) r["Hh.Bg"] = background;
        if (r["Hh.RowMin"] is double rowMin)
            r["Hh.RowMin"] = Math.Max(24, rowMin * AppearancePrefs.DensityFactor(prefs.Density));
        if (!def.Shadows) r["Hh.ShadowColor"] = Color.FromArgb(0, 0, 0, 0);
        r["Hh.MotionEnabled"] = prefs.Motion && !prefs.ReduceMotion;
        r["Hh.MotionSpeed"] = Math.Clamp(prefs.MotionSpeed, 0.25, 3);
        r["Hh.IconScale"] = Math.Clamp(prefs.IconScale, 0.7, 1.8);
        r["Hh.SidebarWidth"] = Math.Clamp(prefs.SidebarWidth, 180, 420);
    }

    /// <summary>Keep user ink on custom solid fills when legible; otherwise use the nearest readable shade.</summary>
    public static Brush? Readable(Brush? ink, Brush? background)
    {
        if (background is not SolidColorBrush { Color.A: 255, Opacity: 1 } bg) return ink;
        if (ink is not SolidColorBrush { Color.A: 255, Opacity: 1 } fg) return OnColor(bg);
        var original = new Rgb(fg.Color.R, fg.Color.G, fg.Color.B);
        var corrected = Contrast.Ensure(original, Contrast.Text, new[] { new Rgb(bg.Color.R, bg.Color.G, bg.Color.B) });
        return original == corrected ? ink : B(corrected);
    }

    /// <summary>Platform light identity (definition lives in the domain so its contrast is unit tested).</summary>
    public static ThemeDef PlatformLight() => ThemePalette.PlatformLight();

    /// <summary>
    /// Popups that are not part of a window's logical tree (context menus, tooltips) resolve resources from the
    /// application only. When a window carries its own system theme, copy its brushes onto the popup when it opens so
    /// menus never show the platform colours on top of a differently themed runtime.
    /// </summary>
    public static void RegisterPopupThemeInheritance()
    {
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu), System.Windows.Controls.ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) => CopyTheme(s as FrameworkElement, (s as System.Windows.Controls.ContextMenu)?.PlacementTarget)));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ToolTip), System.Windows.Controls.ToolTip.OpenedEvent, new RoutedEventHandler((s, _) => CopyTheme(s as FrameworkElement, (s as System.Windows.Controls.ToolTip)?.PlacementTarget)));
    }

    private static void CopyTheme(FrameworkElement? popup, UIElement? target)
    {
        if (popup is null || target is null || Window.GetWindow(target) is not { } w) return;
        if (!w.Resources.Contains("Hh.Text")) return;
        foreach (var key in w.Resources.Keys)
            if (key is string s && s.StartsWith("Hh.", StringComparison.Ordinal) || key is ResourceKey) popup.Resources[key] = w.Resources[key];
    }
}
