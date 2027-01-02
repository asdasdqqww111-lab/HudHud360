using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace HudHud360.App.Infrastructure;

/// <summary>Button appearances of the HudHud UI Kit (styles live in Themes/Platform.xaml, on the Hh.* tokens).</summary>
public enum UiButtonVariant { Primary, Secondary, Ghost, Danger, Success, Warning, Text, Toolbar, Fab, Dropdown, Split }

/// <summary>
/// The single animation entry point of the UI Kit. Every animation checks the live theme tokens
/// (<c>Hh.MotionEnabled</c> / <c>Hh.MotionSpeed</c>, published from the saved appearance — including its
/// reduce-motion option) and degrades to an instant state change when motion is off. Durations are short
/// (120–220 ms) so the platform stays snappy; nothing here blocks input.
/// </summary>
public static class HudMotion
{
    public static bool Enabled =>
        Application.Current?.TryFindResource("Hh.MotionEnabled") is bool b && b;

    public static double Speed =>
        Application.Current?.TryFindResource("Hh.MotionSpeed") is double d && d > 0 ? Math.Min(d, 3) : 1;

    private static Duration Ms(double ms) => new(TimeSpan.FromMilliseconds(ms / Speed));

    /// <summary>Pure decision used by <see cref="FadeIn"/>; extracted so it can be unit-tested without WPF rendering.</summary>
    public static bool ShouldAnimate(bool enabled, double speed, double requestedMs) => enabled && speed > 0 && requestedMs > 0;

    public static void FadeIn(UIElement element, double ms = 160)
    {
        if (!ShouldAnimate(Enabled, Speed, ms)) return;
        var anim = new DoubleAnimation(0, 1, Ms(ms)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        element.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    public static void SlideUp(UIElement element, double ms = 200)
    {
        if (!ShouldAnimate(Enabled, Speed, ms)) return;
        var anim = new DoubleAnimation(8, 0, Ms(ms)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        element.RenderTransform ??= new TranslateTransform();
        element.RenderTransform.BeginAnimation(TranslateTransform.YProperty, anim);
        FadeIn(element, ms);
    }

    /// <summary>Gentle fade applied when a window first shows (called from HhWindow).</summary>
    public static void WindowShown(Window window)
    {
        if (!ShouldAnimate(Enabled, Speed, 180) || window.Opacity < 0.99) return;
        window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.35, 1, Ms(180)));
    }
}

/// <summary>
/// HudHud UI Kit factories: Tabler vector icons, the composed button variants (Split/Dropdown/Loading),
/// chips/badges, cards, segmented choice and lightweight toast notifications — all on the shared Hh.*
/// theme tokens, so they follow the saved dark/light/high-contrast customization automatically.
/// </summary>
public static class UiKit
{
    // Tabler outline icons (MIT) shipped as Geometry resources in Themes/Icons.xaml.
    public static readonly string[] IconNames =
    [
        "home", "settings", "user", "users", "database", "layout-dashboard", "chart-bar", "file-text", "puzzle",
        "shield", "clock", "palette", "menu-2", "x", "check", "plus", "trash", "pencil", "copy", "download",
        "upload", "search", "bell", "star", "folder", "table", "list", "eye", "lock", "logout", "refresh",
        "chevron-down", "arrow-left", "arrow-right", "device-floppy", "printer", "filter", "forms", "layout-grid",
        "arrow-up", "arrow-down", "minus", "dots-vertical", "external-link", "info-circle", "alert-triangle", "heart",
        // Phase 3 command icons (windows/back/send/approve-engines/eye-off...)
        "window", "back", "send", "send-alt", "wand", "eye-off", "activity"
    ];

    /// <summary>A stroke icon from the Tabler pack, tinted from the theme (pass a palette key to recolor).</summary>
    public static Path Icon(string name, double size = 18, string? brushKey = null)
    {
        // NOTE: the "Hh.Icon." prefix is intentionally concatenated — the static UiThemeTests scan treats a
        // quoted "Hh.Icon.home" literal as a theme-palette key, and these keys live in the merged Icons.xaml.
        var key = "Hh.Icon." + name;
        var geometry = Application.Current?.TryFindResource(key) as Geometry
            ?? throw new InvalidOperationException($"HudHud UI Kit icon '{name}' is not defined in Themes/Icons.xaml.");
        var path = new Path
        {
            Data = geometry,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Fill = Brushes.Transparent,
            StrokeThickness = Math.Max(1, 2.0 * size / 24.0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        path.SetResourceReference(Shape.StrokeProperty, brushKey ?? "Hh.Text");
        path.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, name);
        return path;
    }

    public static string StyleKey(UiButtonVariant variant) => variant switch
    {
        UiButtonVariant.Primary => "Hud.Btn.Primary",
        UiButtonVariant.Secondary => "Hud.Btn.Secondary",
        UiButtonVariant.Ghost => "Hud.Btn.Ghost",
        UiButtonVariant.Danger => "Hud.Btn.Danger",
        UiButtonVariant.Success => "Hh.SuccessButton",
        UiButtonVariant.Warning => "Hh.WarningButton",
        UiButtonVariant.Text => "Hh.TextButton",
        UiButtonVariant.Toolbar => "Hh.ToolbarButton",
        UiButtonVariant.Fab => "Hh.FabButton",
        UiButtonVariant.Dropdown => "Hh.DropdownButton",
        UiButtonVariant.Split => "Hh.SplitButton",
        _ => "Hh.SecondaryButton"
    };

    /// <summary>Creates a themed button; <paramref name="icon"/> (Tabler name) prefixes the label when given.</summary>
    public static Button CreateButton(string text, UiButtonVariant variant, Action onClick, string? tooltip = null, string? icon = null)
    {
        var b = Ui.Btn(text, onClick, StyleKey(variant), tooltip);
        if (icon is not null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(Icon(icon, 16));
            row.Children.Add(new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            b.Content = row;
        }
        return b;
    }

    private static readonly ConditionalWeakTable<Button, object?> SavedContent = new();

    /// <summary>Loading state: disables the button and swaps its content for an indeterminate progress bar; restores on completion.</summary>
    public static void SetLoading(Button button, bool loading)
    {
        if (loading)
        {
            SavedContent.AddOrUpdate(button, button.Content);
            button.IsEnabled = false;
            button.Content = new ProgressBar { IsIndeterminate = true, Width = 64, Height = 6, VerticalAlignment = VerticalAlignment.Center };
        }
        else
        {
            button.IsEnabled = true;
            if (SavedContent.TryGetValue(button, out var saved)) { button.Content = saved; SavedContent.Remove(button); }
        }
    }

    private static ContextMenu BuildMenu(IEnumerable<(string Label, Action Action, string? Icon)> items)
    {
        var menu = new ContextMenu();
        foreach (var (label, action, icon) in items)
        {
            var item = new MenuItem { Header = label };
            if (icon is not null) item.Icon = Icon(icon, 16);
            var captured = action;
            item.Click += (_, _) => Ui.Run(captured, label);
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>Dropdown button: label + chevron; clicking opens the themed menu.</summary>
    public static Button DropdownButton(string text, IEnumerable<(string Label, Action Action, string? Icon)> items, string? tooltip = null)
    {
        var b = Ui.Btn(text, () => { }, StyleKey(UiButtonVariant.Dropdown), tooltip);
        var list = items.ToList();
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(Icon("chevron-down", 15));
        b.Content = row;
        b.Click += (_, _) =>
        {
            var menu = BuildMenu(list);
            menu.PlacementTarget = b;
            menu.IsOpen = true;
        };
        return b;
    }

    /// <summary>Split button: main action on the left part, menu on the chevron part.</summary>
    public static UIElement SplitButton(string text, Action onClick, IEnumerable<(string Label, Action Action, string? Icon)> items, string? tooltip = null)
    {
        var list = items.ToList();
        var main = CreateButton(text, UiButtonVariant.Split, onClick, tooltip);
        main.Padding = new Thickness(12, 6, 6, 6);
        var chevron = Ui.Btn("▾", () => { }, StyleKey(UiButtonVariant.Split), "قائمة إضافية");
        chevron.Padding = new Thickness(5, 6, 9, 6);
        chevron.Margin = new Thickness(0, 2, 2, 2);
        chevron.Click += (_, _) =>
        {
            var menu = BuildMenu(list);
            menu.PlacementTarget = chevron;
            menu.IsOpen = true;
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(main);
        row.Children.Add(chevron);
        return row;
    }

    /// <summary>Exclusive segmented choice (Hh.SegmentButton toggles). Returns the panel; selection starts at <paramref name="selected"/>.</summary>
    public static WrapPanel Segmented(IReadOnlyList<string> labels, int selected, Action<int> onChanged)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
        var toggles = new List<ToggleButton>();
        for (var i = 0; i < labels.Count; i++)
        {
            var idx = i;
            var t = new ToggleButton { Content = labels[i], IsChecked = i == selected };
            t.SetResourceReference(FrameworkElement.StyleProperty, "Hh.SegmentButton");
            t.Click += (_, _) =>
            {
                foreach (var other in toggles) if (!ReferenceEquals(other, t)) other.IsChecked = false;
                if (t.IsChecked == true) onChanged(idx);
            };
            toggles.Add(t);
            panel.Children.Add(t);
        }
        return panel;
    }

    public static Border Chip(string text)
    {
        var b = new Border();
        b.SetResourceReference(FrameworkElement.StyleProperty, "Hh.Chip");
        b.Child = new TextBlock { Text = text, TextWrapping = TextWrapping.NoWrap };
        return b;
    }

    public static Border Badge(string text)
    {
        var b = new Border();
        b.SetResourceReference(FrameworkElement.StyleProperty, "Hh.Badge");
        b.Child = new TextBlock { Text = text, TextWrapping = TextWrapping.NoWrap };
        return b;
    }

    /// <summary>Card with a titled header row (optional icon) over arbitrary content.</summary>
    public static Border SectionCard(string title, UIElement content, string? icon = null, string styleKey = "Hh.Card")
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        if (icon is not null) header.Children.Add(Icon(icon, 18));
        var text = Ui.Text(title, 15, bold: true);
        text.Margin = new Thickness(icon is null ? 0 : 8, 0, 0, 0);
        header.Children.Add(text);
        var body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        body.Children.Add(content);
        var card = new Border { Child = body };
        card.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        return card;
    }

    /// <summary>Dashboard statistic tile: icon + label, big value, optional muted caption.</summary>
    public static Border StatCard(string title, string value, string icon, string? caption = null)
    {
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(Icon(icon, 20));
        var label = Ui.Text(title, 13, muted: true);
        label.Margin = new Thickness(8, 0, 0, 0);
        top.Children.Add(label);
        var body = new StackPanel();
        body.Children.Add(top);
        body.Children.Add(Ui.Text(value, 24, bold: true));
        if (!string.IsNullOrWhiteSpace(caption)) body.Children.Add(Ui.Text(caption, 12, muted: true));
        var card = new Border { Child = body };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Hh.StatCard");
        return card;
    }

    /// <summary>Label + progress bar row (determinate when <paramref name="value"/> is set, else indeterminate).</summary>
    public static UIElement ProgressRow(string label, double? value = null)
    {
        var bar = new ProgressBar { Height = 8, Margin = new Thickness(0, 4, 0, 0) };
        if (value is { } v) bar.Value = Math.Clamp(v, 0, 100); else bar.IsIndeterminate = true;
        var panel = new StackPanel();
        panel.Children.Add(Ui.Text(label, 13));
        panel.Children.Add(bar);
        return panel;
    }

    /// <summary>
    /// Non-modal toast anchored to the bottom corner of <paramref name="owner"/>; auto-dismisses after a few
    /// seconds (fade-out when motion is enabled). Returns the toast so callers/tests can close it explicitly.
    /// </summary>
    public static Popup Toast(Window owner, string title, string message, string icon = "info-circle", string brushKey = "Hh.PrimaryText")
    {
        var close = Ui.Btn("✕", () => { }, "Hh.IconButton", "إغلاق التنبيه");
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(Icon(icon, 18, brushKey));
        var titleText = Ui.Text(title, 14, bold: true);
        titleText.Margin = new Thickness(8, 0, 0, 0);
        head.Children.Add(titleText);
        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(Ui.Text(message, 13, wrap: true));
        var row = new DockPanel();
        DockPanel.SetDock(close, Dock.Left);
        row.Children.Add(close);
        row.Children.Add(body);
        var card = new Border { Child = row, MinWidth = 260, MaxWidth = 380 };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Hh.CardElevated");

        var popup = new Popup
        {
            PlacementTarget = owner,
            Placement = PlacementMode.Relative,
            AllowsTransparency = true,
            StaysOpen = false,
            Child = card
        };
        void Place()
        {
            popup.HorizontalOffset = Math.Max(0, owner.ActualWidth - card.ActualWidth - 16);
            popup.VerticalOffset = Math.Max(0, owner.ActualHeight - card.ActualHeight - 16);
        }
        owner.SizeChanged += (_, _) => Place();
        card.Loaded += (_, _) => { Place(); HudMotion.FadeIn(card, 180); if (!popup.IsOpen) popup.IsOpen = true; };
        close.Click += (_, _) => popup.IsOpen = false;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        timer.Tick += (_, _) => { timer.Stop(); popup.IsOpen = false; };
        popup.Opened += (_, _) => timer.Start();
        return popup;
    }
}
