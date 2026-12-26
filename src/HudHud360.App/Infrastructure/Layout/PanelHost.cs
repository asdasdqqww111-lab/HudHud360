using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HudHud360.Domain.Ui;

namespace HudHud360.App.Infrastructure.Layout;

/// <summary>
/// Docking host for a work area: [start panel] | center | [end panel] (start = right side in Arabic RTL, left in English LTR).
/// Supports resizing with splitters (mouse and keyboard), minimise to a strip, maximise/restore, hide, close/reopen,
/// pin, moving a panel to the other side by dragging its title bar (with a drop preview), detaching into a floating
/// window and docking back. Every change is persisted per scope through <see cref="LayoutService"/>; the center
/// (the editor) can never be closed, so content is never lost and controls stay reachable at small sizes.
/// </summary>
public sealed class PanelHost : Grid
{
    public const double StripWidth = 38, MinCenterWidth = 240, SplitterWidth = 6;
    public string HostKey { get; }
    private readonly List<HhPanel> _panels = [];
    private readonly Dictionary<HhPanel, double> _defaultSize = [];
    private readonly UIElement _center;
    private readonly DockPanel _centerWrap = new();
    private readonly WrapPanel _restoreBar = new() { Margin = new Thickness(4, 2, 4, 0) };
    private readonly ColumnDefinition _cStart = new(), _sStart = new(), _cCenter = new(), _sEnd = new(), _cEnd = new();
    private readonly GridSplitter _splitStart, _splitEnd;
    private readonly Grid _overlay = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Border _zoneStart = new(), _zoneEnd = new();
    private readonly TextBlock _dragHint = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(10, 6, 10, 6), FontWeight = FontWeights.SemiBold };
    private readonly Dictionary<HhPanel, FloatingPanelWindow> _floating = [];
    private HhPanel? _dragging;
    private PanelDock? _dropTarget;
    private bool _loaded, _compact, _hostClosing, _closingHooked;
    private string _scope = Core.Ui.LayoutStore.GlobalScope;

    public PanelHost(string hostKey, UIElement center)
    {
        HostKey = hostKey;
        _center = center;
        foreach (var c in new[] { _cStart, _sStart, _cCenter, _sEnd, _cEnd }) ColumnDefinitions.Add(c);
        _cCenter.Width = new GridLength(1, GridUnitType.Star);
        _cCenter.MinWidth = 120;
        _splitStart = Splitter(1, _cStart);
        _splitEnd = Splitter(3, _cEnd);

        DockPanel.SetDock(_restoreBar, Dock.Top);
        _centerWrap.Children.Add(_restoreBar);
        _centerWrap.Children.Add(center);
        SetColumn(_centerWrap, 2);
        Children.Add(_centerWrap);

        foreach (var z in new[] { _zoneStart, _zoneEnd })
        {
            z.SetResourceReference(Border.BackgroundProperty, "Hh.DropPreview");
            z.SetResourceReference(Border.BorderBrushProperty, "Hh.Primary");
            z.BorderThickness = new Thickness(2); z.CornerRadius = new CornerRadius(8); z.Margin = new Thickness(4); z.Visibility = Visibility.Collapsed;
        }
        _dragHint.SetResourceReference(TextBlock.BackgroundProperty, "Hh.Surface2");
        _dragHint.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Text");
        _overlay.ColumnDefinitions.Add(new ColumnDefinition()); _overlay.ColumnDefinitions.Add(new ColumnDefinition());
        SetColumn(_zoneEnd, 1);
        _overlay.Children.Add(_zoneStart); _overlay.Children.Add(_zoneEnd); _overlay.Children.Add(_dragHint);
        SetColumnSpan(_dragHint, 2);
        SetColumnSpan(_overlay, 5); SetZIndex(_overlay, 100);
        Children.Add(_overlay);

        Loaded += OnLoaded;
        Unloaded += (_, _) => { LayoutService.LayoutReplaced -= OnReplaced; LayoutService.Flush(); };
        SizeChanged += (_, e) => { if (e.WidthChanged) Apply(); };
        PreviewKeyDown += OnKeys;
    }

    /// <summary>Adds a side panel. <paramref name="defaultSize"/> is used until the user resizes it.</summary>
    public HhPanel Add(HhPanel panel, double defaultSize)
    {
        panel.Host = this;
        _panels.Add(panel);
        _defaultSize[panel] = defaultSize;
        return panel;
    }

    public IReadOnlyList<HhPanel> Panels => _panels;

    private GridSplitter Splitter(int column, ColumnDefinition sized)
    {
        var s = new GridSplitter { Width = SplitterWidth, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ResizeDirection = GridResizeDirection.Columns, KeyboardIncrement = 16, Margin = new Thickness(0, 8, 0, 8), Cursor = Cursors.SizeWE };
        System.Windows.Automation.AutomationProperties.SetName(s, "فاصل تغيير حجم اللوحة");
        SetColumn(s, column);
        s.DragCompleted += (_, _) => PersistWidths();
        s.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right) PersistWidths(); };
        s.MouseDoubleClick += (_, _) => { var p = PanelIn(column == 1 ? PanelDock.Start : PanelDock.End); if (p is not null) ResetPanel(p); };
        Children.Add(s);
        return s;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LayoutService.LayoutReplaced -= OnReplaced;
        LayoutService.LayoutReplaced += OnReplaced;
        if (Window.GetWindow(this) is { } hostWindow && !_closingHooked)
        {
            _closingHooked = true;
            hostWindow.Closing += (_, a) => _hostClosing = !a.Cancel;
            hostWindow.Activated += (_, _) => _hostClosing = false;
        }
        if (_loaded) { Apply(); return; }
        _loaded = true;
        _scope = LayoutService.ScopeOf(this);
        LoadStates();
        LayoutService.ReportProblems(_scope);
        foreach (var p in _panels.Where(p => p.State.Dock == PanelDock.Float).ToList()) Float(p, restoring: true);
        Apply();
    }

    private void OnReplaced(string scope)
    {
        if (Core.Ui.LayoutStore.SafeScope(scope) != Core.Ui.LayoutStore.SafeScope(_scope)) return;
        foreach (var w in _floating.Values.ToList()) w.CloseWithoutRedock();
        _floating.Clear();
        LoadStates();
        foreach (var p in _panels.Where(p => p.State.Dock == PanelDock.Float).ToList()) Float(p, restoring: true);
        Apply();
    }

    private string KeyOf(HhPanel p) => $"{HostKey}/{p.Key}";

    private void LoadStates()
    {
        foreach (var p in _panels)
        {
            var stored = LayoutService.Store.GetPanel(_scope, KeyOf(p));
            var s = stored ?? new PanelState { Dock = p.State.HomeDock == PanelDock.Float ? PanelDock.Start : p.State.HomeDock, HomeDock = p.State.HomeDock };
            if (stored is null) { s.Dock = DefaultDock(p); s.HomeDock = s.Dock; }
            s.Id = KeyOf(p);
            if (s.Dock is not (PanelDock.Start or PanelDock.End or PanelDock.Float)) s.Dock = DefaultDock(p);
            p.State = s;
        }
        // two panels must not share a side: the later one moves to the free side
        var start = _panels.Where(p => p.State.Dock == PanelDock.Start).ToList();
        var end = _panels.Where(p => p.State.Dock == PanelDock.End).ToList();
        if (start.Count > 1 && end.Count == 0) start[1].State.Dock = PanelDock.End;
        if (end.Count > 1 && start.Count == 0) end[1].State.Dock = PanelDock.Start;
    }

    private PanelDock DefaultDock(HhPanel p) => _defaultDocks.TryGetValue(p, out var d) ? d : p.State.HomeDock;
    private readonly Dictionary<HhPanel, PanelDock> _defaultDocks = [];

    /// <summary>Records the designer's default side for a panel (used by "reset").</summary>
    public HhPanel Add(HhPanel panel, double defaultSize, PanelDock dock)
    {
        _defaultDocks[panel] = dock;
        panel.State.Dock = dock; panel.State.HomeDock = dock;
        return Add(panel, defaultSize);
    }

    private HhPanel? PanelIn(PanelDock side) => _panels.FirstOrDefault(p => p.State.Dock == side);

    private void Save(HhPanel p)
    {
        LayoutService.Store.SetPanel(_scope, p.State);
        LayoutService.MarkDirty(_scope);
    }

    /// <summary>Re-applies all panel states to the grid (columns, splitters, strips, restore bar).</summary>
    public void Apply()
    {
        if (!_loaded) return;
        var maximized = _panels.FirstOrDefault(p => p.State.State == PanelVisibility.Maximized && p.State.Dock is PanelDock.Start or PanelDock.End);
        var avail = ActualWidth > 0 ? ActualWidth : 1200;
        // responsive: on narrow hosts side panels collapse to strips (not persisted) so the editor and every control stay reachable
        _compact = avail < MinCenterWidth + 2 * LayoutRules.MinPanelSize + 40;
        ApplySide(PanelDock.Start, _cStart, _sStart, _splitStart, maximized, avail);
        ApplySide(PanelDock.End, _cEnd, _sEnd, _splitEnd, maximized, avail);
        _centerWrap.Visibility = maximized is null ? Visibility.Visible : Visibility.Collapsed;
        _cCenter.Width = maximized is null ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        _cCenter.MinWidth = maximized is null ? 120 : 0;
        foreach (var p in _panels) p.Refresh();
        BuildRestoreBar();
    }

    private void ApplySide(PanelDock side, ColumnDefinition col, ColumnDefinition splitCol, GridSplitter splitter, HhPanel? maximized, double avail)
    {
        var p = PanelIn(side);
        foreach (var other in _panels.Where(x => x != p && x.Parent == this && GetColumn(x) == (side == PanelDock.Start ? 0 : 4))) Children.Remove(other);
        if (p is not null && p.Parent is not null && p.Parent != this) p.Detach();
        if (p is not null && p.Parent is null) Children.Add(p);
        if (p is not null) { SetColumn(p, side == PanelDock.Start ? 0 : 4); p.ForceStrip = false; }

        col.MinWidth = 0; col.MaxWidth = double.PositiveInfinity;
        splitCol.Width = new GridLength(0); splitter.Visibility = Visibility.Collapsed;
        if (p is null || p.State.State is PanelVisibility.Hidden or PanelVisibility.Closed || (maximized is not null && maximized != p))
        {
            col.Width = new GridLength(0);
            if (p is not null) p.Visibility = Visibility.Collapsed;
            return;
        }
        p.Visibility = Visibility.Visible;
        if (maximized == p) { col.Width = new GridLength(1, GridUnitType.Star); return; }
        if (p.State.State == PanelVisibility.Minimized || _compact)
        {
            col.Width = new GridLength(StripWidth);
            p.ForceStrip = _compact;
            return;
        }
        var stored = double.IsNaN(p.State.Size) ? _defaultSize[p] : p.State.Size;
        var otherSide = PanelIn(side == PanelDock.Start ? PanelDock.End : PanelDock.Start);
        var otherVisible = otherSide is not null && otherSide.State.State is PanelVisibility.Normal;
        var maxW = Math.Max(LayoutRules.MinPanelSize, (avail - MinCenterWidth - 2 * SplitterWidth) / (otherVisible ? 2 : 1));
        col.Width = new GridLength(Math.Clamp(stored, LayoutRules.MinPanelSize, maxW));
        col.MinWidth = LayoutRules.MinPanelSize; col.MaxWidth = maxW;
        splitCol.Width = new GridLength(SplitterWidth); splitter.Visibility = Visibility.Visible;
    }

    private void PersistWidths()
    {
        foreach (var (side, col) in new[] { (PanelDock.Start, _cStart), (PanelDock.End, _cEnd) })
            if (PanelIn(side) is { State.State: PanelVisibility.Normal } p && col.ActualWidth >= LayoutRules.MinPanelSize) { p.State.Size = Math.Round(col.ActualWidth); Save(p); }
    }

    private void BuildRestoreBar()
    {
        _restoreBar.Children.Clear();
        foreach (var p in _panels.Where(p => p.State.State is PanelVisibility.Hidden or PanelVisibility.Closed))
        {
            var closed = p.State.State == PanelVisibility.Closed;
            var b = Ui.Btn((closed ? "↺ إعادة فتح «" : "◌ إظهار «") + p.Title + "»", () => Restore(p), tooltip: closed ? "اللوحة مغلقة - إعادة فتحها في مكانها وحجمها السابقين" : $"اللوحة مخفية مؤقتاً ({ToggleGesture(p)})");
            b.Padding = new Thickness(8, 2, 8, 2); b.MinHeight = 26; b.Margin = new Thickness(0, 0, 4, 2);
            _restoreBar.Children.Add(b);
        }
        _restoreBar.Visibility = _restoreBar.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------- operations (all persisted) ----------------
    public void Minimize(HhPanel p) { p.State.State = PanelVisibility.Minimized; Save(p); Apply(); }

    public void Restore(HhPanel p)
    {
        if (p.State.Dock == PanelDock.Float && _floating.TryGetValue(p, out var w)) { w.Activate(); return; }
        if (_compact) { ShowCompactPopup(p); return; }
        foreach (var o in _panels.Where(o => o.State.State == PanelVisibility.Maximized)) o.State.State = PanelVisibility.Normal;
        p.State.State = PanelVisibility.Normal;
        Save(p); Apply(); p.FocusHeader();
    }

    public void ToggleMaximize(HhPanel p)
    {
        if (p.State.Dock == PanelDock.Float) return;
        var max = p.State.State != PanelVisibility.Maximized;
        foreach (var o in _panels.Where(o => o.State.State == PanelVisibility.Maximized)) o.State.State = PanelVisibility.Normal;
        p.State.State = max ? PanelVisibility.Maximized : PanelVisibility.Normal;
        Save(p); Apply();
    }

    public void Hide(HhPanel p)
    {
        if (p.State.Pinned) return;
        if (p.State.Dock == PanelDock.Float) Redock(p);
        p.State.State = PanelVisibility.Hidden; Save(p); Apply();
    }

    public void Close(HhPanel p)
    {
        if (p.State.Dock == PanelDock.Float) { Redock(p); return; }
        if (p.State.Pinned || !p.CanClose) return;
        p.State.State = PanelVisibility.Closed; Save(p); Apply();
    }

    public void TogglePin(HhPanel p) { p.State.Pinned = !p.State.Pinned; Save(p); Apply(); }

    public void MoveToOtherSide(HhPanel p)
    {
        if (p.State.Pinned || p.State.Dock == PanelDock.Float) return;
        MoveTo(p, p.State.Dock == PanelDock.Start ? PanelDock.End : PanelDock.Start);
    }

    private void MoveTo(HhPanel p, PanelDock side)
    {
        if (p.State.Dock == side) return;
        var occupant = PanelIn(side);
        if (occupant is not null && occupant != p)
        {
            occupant.State.Dock = p.State.Dock == PanelDock.Float ? (side == PanelDock.Start ? PanelDock.End : PanelDock.Start) : p.State.Dock;
            occupant.State.HomeDock = occupant.State.Dock;
            Save(occupant);
        }
        p.State.Dock = side; p.State.HomeDock = side;
        if (p.State.State is PanelVisibility.Hidden or PanelVisibility.Closed) p.State.State = PanelVisibility.Normal;
        Save(p); Apply();
    }

    public void ResetPanel(HhPanel p)
    {
        if (p.State.Dock == PanelDock.Float && _floating.TryGetValue(p, out var w)) { _floating.Remove(p); w.CloseWithoutRedock(); }
        var dock = DefaultDock(p);
        var occupant = PanelIn(dock);
        if (occupant is not null && occupant != p) { occupant.State.Dock = dock == PanelDock.Start ? PanelDock.End : PanelDock.Start; occupant.State.HomeDock = occupant.State.Dock; Save(occupant); }
        p.State = new PanelState { Id = KeyOf(p), Dock = dock, HomeDock = dock };
        Save(p); Apply();
    }

    public void ResetAll()
    {
        if (!Ui.Confirm("إعادة تخطيط هذه الشاشة إلى الوضع الافتراضي؟ (لا تتأثر أي بيانات)", "إعادة تعيين التخطيط")) return;
        foreach (var w in _floating.Values.ToList()) w.CloseWithoutRedock();
        _floating.Clear();
        LayoutService.Store.ResetHost(_scope, HostKey);
        LayoutService.MarkDirty(_scope);
        foreach (var p in _panels) p.State = new PanelState { Id = KeyOf(p), Dock = DefaultDock(p), HomeDock = DefaultDock(p) };
        Apply();
    }

    public string ToggleGesture(HhPanel p) => DefaultDock(p) == PanelDock.Start ? "Ctrl+Alt+[" : "Ctrl+Alt+]";

    /// <summary>Hide/show a side panel from the keyboard (Ctrl+Alt+[ / ]), maximise/restore the focused one (Ctrl+Alt+Enter), move it (Ctrl+Alt+M).</summary>
    private void OnKeys(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Alt)) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        HhPanel? focused = _panels.FirstOrDefault(p => p.IsKeyboardFocusWithin);
        switch (key)
        {
            case Key.OemOpenBrackets or Key.OemCloseBrackets:
                var p = _panels.FirstOrDefault(x => DefaultDock(x) == (key == Key.OemOpenBrackets ? PanelDock.Start : PanelDock.End));
                if (p is null) return;
                if (p.State.State is PanelVisibility.Hidden or PanelVisibility.Closed or PanelVisibility.Minimized) Restore(p); else Hide(p);
                e.Handled = true; break;
            case Key.Enter when focused is not null: ToggleMaximize(focused); e.Handled = true; break;
            case Key.M when focused is not null: MoveToOtherSide(focused); e.Handled = true; break;
        }
    }

    // ---------------- compact (narrow window) ----------------
    private void ShowCompactPopup(HhPanel p)
    {
        // narrow window: show the panel content in a floating window instead of squeezing the editor below its minimum width
        Float(p);
    }

    // ---------------- drag & drop between sides / out to a floating window ----------------
    public bool IsDragging(HhPanel p) => _dragging == p;

    public void BeginDrag(HhPanel p)
    {
        _dragging = p; _dropTarget = null;
        _overlay.Visibility = Visibility.Visible;
        _dragHint.Text = "أفلت على جهة لنقل اللوحة إليها، أو خارج النافذة لفصلها - Esc للإلغاء";
    }

    public void PanelDragOver(MouseEventArgs e)
    {
        if (_dragging is null) return;
        var pos = e.GetPosition(this);
        var outside = pos.X < -40 || pos.Y < -40 || pos.X > ActualWidth + 40 || pos.Y > ActualHeight + 40;
        _dropTarget = outside ? (_dragging.CanFloat ? PanelDock.Float : null) : pos.X < ActualWidth / 2 ? PanelDock.Start : PanelDock.End;
        _zoneStart.Visibility = _dropTarget == PanelDock.Start ? Visibility.Visible : Visibility.Collapsed;
        _zoneEnd.Visibility = _dropTarget == PanelDock.End ? Visibility.Visible : Visibility.Collapsed;
        _dragHint.Text = _dropTarget switch
        {
            PanelDock.Float => "أفلت لفصل اللوحة في نافذة مستقلة",
            PanelDock.Start or PanelDock.End when _dropTarget == _dragging.State.Dock => "الموضع الحالي - أفلت للإبقاء",
            PanelDock.Start or PanelDock.End => "أفلت لنقل اللوحة إلى هذه الجهة",
            _ => "لا يمكن الإفلات هنا",
        };
    }

    public void PanelDrop(MouseEventArgs e)
    {
        var p = _dragging; var target = _dropTarget;
        EndDrag();
        if (p is null || target is null) return;
        if (target == PanelDock.Float)
        {
            var screen = PointToScreen(e.GetPosition(this));
            var src = PresentationSource.FromVisual(this);
            var dip = src?.CompositionTarget?.TransformFromDevice.Transform(screen) ?? screen;
            p.State.FloatX = dip.X - 60; p.State.FloatY = dip.Y - 16;
            Float(p);
        }
        else MoveTo(p, target.Value);
    }

    public void CancelDrag() => EndDrag();

    private void EndDrag()
    {
        _dragging = null; _dropTarget = null;
        _overlay.Visibility = Visibility.Collapsed;
        _zoneStart.Visibility = _zoneEnd.Visibility = Visibility.Collapsed;
    }

    // ---------------- floating windows ----------------
    public void Float(HhPanel p) => Float(p, restoring: false);

    private void Float(HhPanel p, bool restoring)
    {
        if (!p.CanFloat || _floating.ContainsKey(p)) return;
        if (!restoring && p.State.Dock != PanelDock.Float) p.State.HomeDock = p.State.Dock;
        p.ForceStrip = false;
        p.State.Dock = PanelDock.Float;
        if (p.State.State is PanelVisibility.Minimized or PanelVisibility.Maximized or PanelVisibility.Hidden or PanelVisibility.Closed) p.State.State = PanelVisibility.Normal;
        if (double.IsNaN(p.State.FloatWidth)) p.State.FloatWidth = Math.Max(360, double.IsNaN(p.State.Size) ? _defaultSize[p] + 40 : p.State.Size + 40);
        if (double.IsNaN(p.State.FloatHeight)) p.State.FloatHeight = Math.Max(420, Math.Min(ActualHeight, 720));
        var tmp = new UiLayout { Panels = { [p.State.Id] = p.State } };
        LayoutRules.Sanitize(tmp, LayoutService.VirtualScreen());
        p.Detach();
        var w = new FloatingPanelWindow(this, p, _scope);
        _floating[p] = w;
        Save(p);
        Apply();
        w.Show();
    }

    /// <summary>Returns a floating panel to its home side (also called when its window is closed - the panel and its content are kept).</summary>
    public void Redock(HhPanel p)
    {
        if (_floating.Remove(p, out var w)) w.CloseWithoutRedock();
        var home = p.State.HomeDock is PanelDock.Start or PanelDock.End ? p.State.HomeDock : DefaultDock(p);
        var occupant = PanelIn(home);
        if (occupant is not null && occupant != p) home = home == PanelDock.Start ? PanelDock.End : PanelDock.Start;
        p.State.Dock = home; p.State.HomeDock = home;
        p.State.State = PanelVisibility.Normal;
        Save(p); Apply();
    }

    internal void FloatingClosedByUser(HhPanel p)
    {
        _floating.Remove(p);
        if (_hostClosing || Window.GetWindow(this) is null) return; // host closing: keep "floating" in the saved layout, re-float next time
        Redock(p);
    }

    internal void FloatingMoved(HhPanel p) => Save(p);
}
