using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// Synchronizes the native Windows title bar / frame of every window with the active platform theme (Phase 2):
/// dark-mode immersive colours (DWMWA_USE_IMMERSIVE_DARK_MODE), caption text, caption/border colours and the
/// frame colour are set from the live Hh.* palette, and <see cref="SyncAll"/> re-applies them after every theme
/// switch and on each window's SourceInitialized. Also owns the <c>ResizeMode</c> policy: every window may resize
/// freely, with a grip only where it helps (<see cref="HhWindow"/> dialogs keep their existing grip policy).
/// All P/Invokes are best-effort: any failure (older Windows, headless test hosts without a handle) leaves the
/// previous chrome untouched instead of crashing the UI.
/// </summary>
public static class WindowChromeHelper
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 34;
    private const int DWMWA_TEXT_COLOR = 35;
    private const int DWMWA_BORDER_COLOR = 36;
    private const int DWMWA_FRAME_COLOR = 37;
    // Build 17763-19044 used attribute 19 for immersive dark mode.
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_ALT = 19;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private static readonly List<WeakReference<Window>> OpenWindows = [];
    private static bool _registered;

    /// <summary>Starts tracking: syncs windows that already exist; future windows are tracked by
    /// <see cref="Track"/> (called from every HhWindow constructor) and synced on SourceInitialized.</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        // NOTE: Window.SourceInitializedEvent (the static routed-event field) is not available on all
        // WPF builds, so tracking hooks the instance SourceInitialized event inside Track() instead.
        if (Application.Current is not null)
            foreach (Window w in Application.Current.Windows) Track(w);
    }

    /// <summary>Tracks a window and syncs its chrome as soon as its handle exists (now or on SourceInitialized).</summary>
    public static void Track(Window window)
    {
        OpenWindows.RemoveAll(w => !w.TryGetTarget(out _));
        if (OpenWindows.All(w => !w.TryGetTarget(out var t) || t != window))
        {
            OpenWindows.Add(new WeakReference<Window>(window));
            window.SourceInitialized += OnWindowSourceInitialized;
        }
        Sync(window); // no-op while the handle does not exist yet; the event above syncs it later
    }

    private static void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is Window w) Sync(w);
    }

    /// <summary>Re-applies the current theme to the frame of every tracked window (call after each theme switch).</summary>
    public static void SyncAll()
    {
        OpenWindows.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var weak in OpenWindows)
            if (weak.TryGetTarget(out var w)) Sync(w);
    }

    /// <summary>Syncs one window's native chrome with the current application theme resources.</summary>
    public static void Sync(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var dark = IsDarkTheme();
            var immersive = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref immersive, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_ALT, ref immersive, sizeof(int));
            var caption = ColorRef(ResColor("Hh.Bg", dark ? new Color { A = 255, R = 12, G = 14, B = 18 } : new Color { A = 255, R = 243, G = 244, B = 246 }));
            var text = ColorRef(ResColor("Hh.Text", dark ? new Color { A = 255, R = 245, G = 245, B = 245 } : new Color { A = 255, R = 27, G = 29, B = 33 }));
            var border = ColorRef(ResColor("Hud.Txt.BorderSubtle", dark ? new Color { A = 255, R = 69, G = 74, B = 85 } : new Color { A = 255, R = 213, G = 216, B = 221 }));
            _ = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DWMWA_FRAME_COLOR, ref caption, sizeof(int));
        }
        catch (Exception) { /* chrome sync must never block a window */ }
    }

    private static bool IsDarkTheme()
    {
        var res = Application.Current?.Resources;
        if (res is not null)
        {
            if (res["Hh.Bg"] is SolidColorBrush { Color.A: 255 } bg)
                return RelativeLuminance(bg.Color) < 0.5;
            if (res["Hud.Txt.BgCanvas"] is SolidColorBrush { Color.A: 255 } canvas)
                return RelativeLuminance(canvas.Color) < 0.5;
        }
        return true; // platform default identity is dark
    }

    private static Color ResColor(string key, Color fallback)
    {
        var res = Application.Current?.Resources;
        if (res is not null && res[key] is SolidColorBrush { Color.A: 255 } brush) return brush.Color;
        if (res is not null && res[key] is Brush b) return b.ToString() == "#FF000000" ? fallback : fallback;
        return fallback;
    }

    private static double RelativeLuminance(Color c)
    {
        double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);
}
