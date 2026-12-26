using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using HudHud360.Domain.Ui;
using InputKey = System.Windows.Input.Key;

namespace HudHud360.App.Infrastructure.Layout;

/// <summary>
/// A flexible panel: themed title bar with state-dependent buttons (minimise / maximise-restore / pin / close + a "more"
/// menu with float, move to the other side, hide, reset...). The panel itself only renders and raises requests; the owning
/// <see cref="PanelHost"/> performs them and persists the result. Small menus/popups are NOT panels (no heavy title bar).
/// </summary>
public sealed class HhPanel : Border
{
    public string Key { get; }
    public string Title { get; }
    public string Icon { get; }
    public UIElement Body { get; }
    public PanelState State { get; internal set; }
    public bool CanClose { get; init; } = true;
    public bool CanFloat { get; init; } = true;
    internal PanelHost? Host { get; set; }
    /// <summary>Shown as a strip because the host is too narrow (responsive, not persisted - the stored state is unchanged).</summary>
    internal bool ForceStrip { get; set; }

    private readonly DockPanel _root = new();
    private readonly Border _header = new() { Padding = new Thickness(8, 3, 4, 3), Cursor = Cursors.SizeAll, Focusable = true, FocusVisualStyle = null };
    private readonly TextBlock _title = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, FontSize = 13 };
    private readonly Button _min, _max, _pin, _close, _more;
    private readonly Border _strip = new() { Cursor = Cursors.Hand, Padding = new Thickness(0, 8, 0, 8), Focusable = true };
    private readonly ContentControl _content = new() { Focusable = false };
    private Point? _press;

    public HhPanel(string key, string title, UIElement body, string icon = "▤", PanelDock dock = PanelDock.Start)
    {
        Key = key; Title = title; Body = body; Icon = icon;
        State = new PanelState { Id = key, Dock = dock, HomeDock = dock };
        Margin = new Thickness(4);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "Hh.Surface");
        SetResourceReference(BorderBrushProperty, "Hh.Border");
        AutomationProperties_SetName(this, title);

        _title.Text = $"{icon}  {title}";
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Text");
        _min = TitleButton("—", () => Host?.Minimize(this));
        _max = TitleButton("☐", () => Host?.ToggleMaximize(this));
        _pin = TitleButton("📌", () => Host?.TogglePin(this));
        _close = TitleButton("✕", () => Host?.Close(this));
        _more = TitleButton("⋯", ShowMoreMenu);
        _more.ToolTip = "المزيد: فصل، نقل، إخفاء، إعادة تعيين، التخطيطات…";

        var buttons = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in new[] { _more, _pin, _min, _max, _close }) buttons.Children.Add(b);
        // Let narrow inspectors move the action strip below the title.
        var headDock = new WrapPanel { Children = { _title, buttons } };
        _header.Child = headDock;
        _header.SetResourceReference(BackgroundProperty, "Hh.Surface2");
        _header.CornerRadius = new CornerRadius(8, 8, 0, 0);
        _header.ToolTip = "اسحب من هنا لنقل اللوحة إلى الجهة الأخرى أو خارج النافذة لفصلها. انقر مرتين للتكبير/الاستعادة.";
        _header.MouseLeftButtonDown += Header_MouseDown;
        _header.MouseMove += Header_MouseMove;
        _header.MouseLeftButtonUp += Header_MouseUp;
        _header.LostMouseCapture += (_, _) => { if (Host?.IsDragging(this) == true) Host.CancelDrag(); _press = null; };
        _header.KeyDown += Header_KeyDown;
        DockPanel.SetDock(_header, Dock.Top);

        // minimised strip: vertical title, one click restores
        var stripText = new TextBlock { Text = $"{icon}  {title}", FontWeight = FontWeights.SemiBold, FontSize = 13, LayoutTransform = new RotateTransform(90), HorizontalAlignment = HorizontalAlignment.Center };
        stripText.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Text");
        _strip.Child = stripText;
        _strip.ToolTip = $"«{title}» مصغرة - انقر للاستعادة";
        _strip.MouseLeftButtonUp += (_, e) => { Host?.Restore(this); e.Handled = true; };
        _strip.KeyDown += (_, e) => { if (e.Key is InputKey.Enter or InputKey.Space) { Host?.Restore(this); e.Handled = true; } };

        _content.Content = body;
        _root.Children.Add(_header); _root.Children.Add(_content);
        Child = _root;
        Refresh();
    }

    private static void AutomationProperties_SetName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

    private Button TitleButton(string glyph, Action click)
    {
        var b = new Button { Content = glyph, Focusable = true };
        b.SetResourceReference(StyleProperty, "Hh.IconButton");
        b.Click += (_, e) => { Ui.Run(click, "لوحة"); e.Handled = true; };
        return b;
    }

    /// <summary>Updates buttons/tooltips to the current state. Buttons that cannot act in this state are hidden or disabled with a reason - never inert.</summary>
    public void Refresh()
    {
        var floating = State.Dock == PanelDock.Float;
        var minimized = (State.State == PanelVisibility.Minimized || ForceStrip) && !floating;
        var maximized = State.State == PanelVisibility.Maximized;
        var target = minimized ? (UIElement)_strip : _root;
        if (Child != target) Child = target;
        Padding = new Thickness(0);

        _min.Visibility = floating ? Visibility.Collapsed : Visibility.Visible;
        _min.ToolTip = "تصغير إلى شريط جانبي (يمكن استعادتها بنقرة)";
        _max.Visibility = floating ? Visibility.Collapsed : Visibility.Visible;
        _max.Content = maximized ? "❐" : "☐";
        _max.ToolTip = maximized ? "استعادة الحجم السابق (Ctrl+Alt+Enter)" : "تكبير لملء مساحة العمل (Ctrl+Alt+Enter)";
        _pin.Content = State.Pinned ? "📌" : "📍";
        _pin.ToolTip = State.Pinned ? "مثبتة: لا يمكن سحبها أو إغلاقها بالخطأ - انقر لإلغاء التثبيت" : "تثبيت اللوحة لمنع النقل أو الإغلاق غير المقصود";
        _pin.SetResourceReference(Control.ForegroundProperty, State.Pinned ? "Hh.PrimaryText" : "Hh.Muted");
        _close.Visibility = CanClose ? Visibility.Visible : Visibility.Collapsed;
        _close.IsEnabled = !State.Pinned;
        _close.ToolTip = floating ? "إرجاع اللوحة إلى مكانها في النافذة" : State.Pinned ? "ألغِ التثبيت أولاً لإغلاق اللوحة" : "إغلاق اللوحة (تُعاد من شريط «اللوحات» أو قائمة ⋯ - لا تُفقد أي بيانات)";
        _close.Content = floating ? "⇲" : "✕";
        _header.Cursor = State.Pinned || floating ? Cursors.Arrow : Cursors.SizeAll;
    }

    private void ShowMoreMenu()
    {
        if (Host is null) return;
        var m = new ContextMenu { PlacementTarget = _more, Placement = PlacementMode.Bottom };
        void Item(string icon, string text, Action act, bool enabled = true, string? gesture = null, string? tip = null)
        {
            var mi = new MenuItem { Header = text, Icon = new TextBlock { Text = icon }, IsEnabled = enabled, InputGestureText = gesture ?? "", ToolTip = tip };
            mi.Click += (_, _) => Ui.Run(act, "لوحة");
            m.Items.Add(mi);
        }
        var floating = State.Dock == PanelDock.Float;
        Item(State.Pinned ? "📍" : "📌", State.Pinned ? "إلغاء التثبيت" : "تثبيت", () => Host.TogglePin(this));
        m.Items.Add(new Separator());
        if (CanFloat) Item(floating ? "⇲" : "⧉", floating ? "إرجاع إلى النافذة" : "فصل في نافذة مستقلة", () => { if (floating) Host.Redock(this); else Host.Float(this); }, !State.Pinned, tip: State.Pinned ? "ألغِ التثبيت أولاً" : null);
        if (!floating) Item("⇆", "نقل إلى الجهة الأخرى", () => Host.MoveToOtherSide(this), !State.Pinned, "Ctrl+Alt+M");
        if (!floating) Item("—", "تصغير", () => Host.Minimize(this));
        if (!floating) Item(State.State == PanelVisibility.Maximized ? "❐" : "☐", State.State == PanelVisibility.Maximized ? "استعادة" : "تكبير", () => Host.ToggleMaximize(this), gesture: "Ctrl+Alt+Enter");
        Item("◌", "إخفاء مؤقت", () => Host.Hide(this), !State.Pinned, Host.ToggleGesture(this));
        if (CanClose) Item("✕", "إغلاق", () => Host.Close(this), !State.Pinned);
        m.Items.Add(new Separator());
        Item("↺", "استعادة الحجم والموضع الافتراضيين لهذه اللوحة", () => Host.ResetPanel(this));
        Item("⟲", "إعادة تعيين تخطيط هذه الشاشة", () => Host.ResetAll());
        Item("🗂", "التخطيطات المحفوظة…", () => LayoutManagerDialog.Show(LayoutService.ScopeOf(Host)));
        m.IsOpen = true;
    }

    // ---------------- drag (title bar only; text inputs are never affected) ----------------
    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (e.ClickCount == 2) { if (State.Dock != PanelDock.Float) Host?.ToggleMaximize(this); e.Handled = true; return; }
        _header.Focus();
        if (State.Pinned || State.Dock == PanelDock.Float || Host is null) return;
        _press = e.GetPosition(this);
        _header.CaptureMouse();
        e.Handled = true;
    }

    private void Header_MouseMove(object sender, MouseEventArgs e)
    {
        if (_press is not { } p || Host is null || e.LeftButton != MouseButtonState.Pressed) return;
        var now = e.GetPosition(this);
        // a deliberate distance (3x the system drag threshold) prevents accidental moves on a simple click
        if (!Host.IsDragging(this) && (Math.Abs(now.X - p.X) > SystemParameters.MinimumHorizontalDragDistance * 3 || Math.Abs(now.Y - p.Y) > SystemParameters.MinimumVerticalDragDistance * 3))
            Host.BeginDrag(this);
        if (Host.IsDragging(this)) Host.PanelDragOver(e);
    }

    private void Header_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var dragging = Host?.IsDragging(this) == true;
        _press = null;
        if (dragging) Host!.PanelDrop(e);
        if (_header.IsMouseCaptured) _header.ReleaseMouseCapture();
        if (dragging) e.Handled = true;
    }

    private void Header_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == InputKey.Escape && Host?.IsDragging(this) == true) { Host.CancelDrag(); _press = null; if (_header.IsMouseCaptured) _header.ReleaseMouseCapture(); e.Handled = true; }
        else if (e.Key == InputKey.Apps || (e.Key == InputKey.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) { ShowMoreMenu(); e.Handled = true; }
    }

    private bool IsInsideButton(DependencyObject? d)
    {
        while (d is not null && d != _header) { if (d is ButtonBase) return true; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); }
        return false;
    }

    public void FocusHeader() => (Child == _strip ? (UIElement)_strip : _header).Focus();

    /// <summary>Removes the panel from whatever currently hosts it (grid, floating window).</summary>
    internal void Detach()
    {
        switch (Parent)
        {
            case Panel p: p.Children.Remove(this); break;
            case ContentControl c: c.Content = null; break;
            case Decorator d: d.Child = null; break;
        }
    }
}
