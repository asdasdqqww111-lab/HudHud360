using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Data;
using HudHud360.Domain.Ui;

namespace HudHud360.App.Studio;

public sealed partial class ScreenDesigner
{
    private bool _syncingLayers;
    private (Point Start, string Snapshot, Dictionary<string, Point> Origins, bool Moved)? _drag;

    // ================================================================== render
    /// <summary>Arabic KPI aggregate label (Count -> العدد, Sum -> المجموع...) — never the raw enum name.</summary>
    private static string AggregateArabic(string? agg) => agg switch { "Count" => "العدد", "Sum" => "المجموع", "Average" => "المتوسط", "Min" => "الأدنى", "Max" => "الأعلى", "CountDistinct" => "عدد مميز", _ => "العدد" };

    private void RenderAll()
    {
        _surface.Children.Clear(); _overlay.Children.Clear(); _visuals.Clear();
        if (Screen is not { } s)
        {
            _surface.Width = 600; _surface.Height = 300;
            _surface.Children.Add(new TextBlock { Text = "لا توجد شاشات. اضغط «＋» لإنشاء شاشة.", Margin = new Thickness(40), FontSize = 15 });
            BuildLayers(); BuildInspector();
            return;
        }
        _surface.Width = _overlay.Width = s.Width;
        _surface.Height = _overlay.Height = s.Height;
        _surface.Background = s.Background is { } bg ? ThemeService.TryBrush(bg) : null;
        if (_surface.Background is null) _surface.SetResourceReference(Panel.BackgroundProperty, "Hh.Bg");
        if (_snap)
        {
            var host = new Rectangle { Width = s.Width, Height = s.Height, IsHitTestVisible = false, Fill = GridBrush() };
            _surface.Children.Add(host);
        }
        var level = RenderLevel(s.Components, s.Layout, s.Width, s.Height, null);
        if (level is Canvas abs) { foreach (var child in abs.Children.OfType<UIElement>().ToList()) { abs.Children.Remove(child); _surface.Children.Add(child); } }
        else { level.Width = s.Width; level.Height = s.Height; _surface.Children.Add(level); }
        BuildLayers();
        _surface.Dispatcher.BeginInvoke(UpdateSelection, System.Windows.Threading.DispatcherPriority.Loaded);
        _info.Text = HudHudFormatService.JoinCounts($"{s}", $"{HudHudFormatService.Dimension(s.Width, s.Height)}", $"{HudHudFormatService.Count(s.AllComponents().Count())} عنصر", $"تخطيط: {LayoutName(s.Layout)}");
    }

    private readonly Dictionary<double, DrawingBrush> _grids = [];
    private DrawingBrush GridBrush()
    {
        var g = _grid * 2;
        if (_grids.TryGetValue(g, out var existing)) return existing;
        var geo = new GeometryGroup();
        geo.Children.Add(new RectangleGeometry(new Rect(0, 0, g, 0.6)));
        geo.Children.Add(new RectangleGeometry(new Rect(0, 0, 0.6, g)));
        var dot = new GeometryDrawing(new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)), null, geo);
        var brush = new DrawingBrush(dot) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, g, g), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, g, g), ViewboxUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return _grids[g] = brush;
    }

    public static string LayoutName(LayoutMode m) => m switch { LayoutMode.Absolute => "حر (إحداثيات)", LayoutMode.Grid => "شبكة", LayoutMode.Stack => "تكديس", LayoutMode.Dock => "إرساء", _ => "التفاف" };

    /// <summary>Builds the panel for one level of components using the same layout semantics as the runtime.</summary>
    private Panel RenderLevel(List<ComponentDef> comps, LayoutMode layout, double w, double h, ComponentDef? parent)
    {
        Panel panel;
        switch (layout)
        {
            case LayoutMode.Stack: panel = new StackPanel { Orientation = parent?.Prop(PropKeys.Orientation) == "Horizontal" ? Orientation.Horizontal : Orientation.Vertical }; break;
            case LayoutMode.Wrap: panel = new WrapPanel(); break;
            case LayoutMode.Dock: panel = new DockPanel { LastChildFill = true }; break;
            case LayoutMode.Grid:
                var g = new Grid { ShowGridLines = true };
                foreach (var r in Runtime.ScreenView.ParseTracks(parent?.Prop(PropKeys.GridRows) ?? (parent is null ? Screen!.GridRows : null) ?? "*")) g.RowDefinitions.Add(new RowDefinition { Height = r });
                foreach (var c in Runtime.ScreenView.ParseTracks(parent?.Prop(PropKeys.GridColumns) ?? (parent is null ? Screen!.GridColumns : null) ?? "*")) g.ColumnDefinitions.Add(new ColumnDefinition { Width = c });
                panel = g; break;
            default: panel = new Canvas { Width = w, Height = h, ClipToBounds = true }; break;
        }
        foreach (var c in comps.OrderBy(c => layout == LayoutMode.Absolute ? c.ZIndex : 0))
        {
            var el = Placeholder(c);
            _visuals[c.Id] = el;
            switch (layout)
            {
                case LayoutMode.Absolute:
                    Canvas.SetLeft(el, c.X); Canvas.SetTop(el, c.Y); Panel.SetZIndex(el, c.ZIndex);
                    el.Width = Math.Max(4, c.Width); el.Height = Math.Max(4, c.Height);
                    break;
                case LayoutMode.Grid:
                    Grid.SetRow(el, (int)c.PropDouble(PropKeys.GridRow, 0)); Grid.SetColumn(el, (int)c.PropDouble(PropKeys.GridColumn, 0));
                    Grid.SetRowSpan(el, Math.Max(1, (int)c.PropDouble(PropKeys.RowSpan, 1))); Grid.SetColumnSpan(el, Math.Max(1, (int)c.PropDouble(PropKeys.ColumnSpan, 1)));
                    el.Margin = new Thickness(4);
                    if (!c.PropBool("FixedSize")) { el.Width = double.NaN; el.Height = double.NaN; } else { el.Width = c.Width; el.Height = c.Height; }
                    break;
                case LayoutMode.Dock:
                    DockPanel.SetDock(el, Enum.TryParse<Dock>(c.Prop(PropKeys.Dock), out var d) ? d : Dock.Top);
                    el.Width = c.Prop(PropKeys.Dock) is "Left" or "Right" ? c.Width : double.NaN;
                    el.Height = c.Prop(PropKeys.Dock) is null or "Top" or "Bottom" ? c.Height : double.NaN;
                    el.Margin = new Thickness(4);
                    break;
                default: el.Width = c.Width; el.Height = c.Height; el.Margin = new Thickness(4); break;
            }
            panel.Children.Add(el);
        }
        return panel;
    }

    /// <summary>Design-time visual of a component: shape, label, binding summary; containers render their children.</summary>
    private FrameworkElement Placeholder(ComponentDef c)
    {
        var border = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(c.PropDouble(PropKeys.CornerRadius, c.Type is ComponentType.Button or ComponentType.Card ? 6 : 3)), Tag = c.Id, Cursor = c.Locked ? Cursors.No : Cursors.SizeAll, Opacity = c.Visible ? 1 : 0.35, SnapsToDevicePixels = true, ClipToBounds = true };
        if (c.Prop(PropKeys.Background) is { } bg && ThemeService.TryBrush(bg) is { } bgb) border.Background = bgb;
        else if (c.Type is ComponentType.Label or ComponentType.Container) border.Background = Brushes.Transparent;
        else border.SetResourceReference(Border.BackgroundProperty, c.Type == ComponentType.Button && c.Prop("Style") != "Default" ? "Hh.Primary" : "Hh.Surface");
        if (c.Prop(PropKeys.BorderColor) is { } bc && ThemeService.TryBrush(bc) is { } bcb) border.BorderBrush = bcb;
        else border.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        if (c.Type is ComponentType.Label) border.BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128));
        var fg = ThemeService.Readable(ThemeService.TryBrush(c.Prop(PropKeys.Foreground)), ThemeService.TryBrush(c.Prop(PropKeys.Background)));
        TextBlock Txt(string text, double size = 12.5, bool bold = false)
        {
            var t = new TextBlock { Text = text, FontSize = Math.Clamp(c.PropDouble(PropKeys.FontSize, size), Ui.MinFontSize, 96), FontWeight = bold || c.Prop(PropKeys.FontWeight) == "Bold" ? FontWeights.Bold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2, 6, 2) };
            if (fg is not null) t.Foreground = fg; else t.SetResourceReference(TextBlock.ForegroundProperty, c.Type == ComponentType.Button && c.Prop("Style") != "Default" ? "Hh.OnPrimary" : "Hh.Text");
            t.TextAlignment = c.Prop(PropKeys.TextAlign) switch { "Center" => TextAlignment.Center, "Left" => TextAlignment.Left, _ => TextAlignment.Right };
            return t;
        }
        var table = _w.Design.Table(c.Prop(PropKeys.TableId));
        var tableName = table?.DisplayName ?? (c.Prop(PropKeys.TableId) is not null ? "⚠ جدول محذوف" : null);
        var typeName = ComponentInfo.ArabicNames.GetValueOrDefault(c.Type, c.Type.ToString());
        UIElement content;
        switch (c.Type)
        {
            case ComponentType.Shape:
                content=Controls.WidgetVisual.Shape(c,out _);content.IsHitTestVisible=false;break;
            case ComponentType.Gauge:
                content=Controls.WidgetVisual.Gauge(c,out var update);
                var sample=Engines.Design.WidgetMath.Finite(c,PropKeys.Value,65,-1e12,1e12);
                update(Engines.Design.WidgetMath.Fraction(sample,c.PropDouble(PropKeys.Minimum,0),c.PropDouble(PropKeys.Maximum,100)),c.Prop(PropKeys.TableId) is null && c.Prop(PropKeys.SourceComponent) is null && c.Prop(PropKeys.Value)?.StartsWith('=')!=true?sample.ToString("0.##"):"معاينة توضيحية");content.IsHitTestVisible=false;break;
            case ComponentType.Rating:case ComponentType.Slider:case ComponentType.Clock:case ComponentType.Calculator:case ComponentType.DateRange:case ComponentType.Timer:case ComponentType.Profile:case ComponentType.Stepper:case ComponentType.TextViewer:case ComponentType.ColorInput:
                content=WidgetPreview(c);content.IsHitTestVisible=false;break;
            case ComponentType.Label: content = Txt((c.Prop(PropKeys.Icon) is { } ic ? ic + " " : "") + (c.Text ?? ""), 13); ((TextBlock)content).TextWrapping = TextWrapping.Wrap; break;
            case ComponentType.Button:
                var bt = Txt((c.Prop(PropKeys.Icon) is { } bi ? bi + " " : "") + (c.Text ?? "زر"), 13, true); bt.TextAlignment = TextAlignment.Center; bt.HorizontalAlignment = HorizontalAlignment.Center; content = bt; break;
            case ComponentType.TextBox or ComponentType.NumberBox or ComponentType.SearchBox or ComponentType.DatePicker or ComponentType.TimePicker or ComponentType.ComboBox or ComponentType.MultiSelect or ComponentType.RichTextBox or ComponentType.FilePicker:
                var hint = Txt((c.Type == ComponentType.SearchBox ? "🔍 " : "") + (c.Prop(PropKeys.Placeholder) ?? c.Text ?? typeName) + (c.Type is ComponentType.ComboBox or ComponentType.MultiSelect ? "   ▾" : c.Type == ComponentType.DatePicker ? "   📅" : ""));
                if (fg is null) Ui.Muted(hint); content = hint; break;
            case ComponentType.CheckBox or ComponentType.RadioButton or ComponentType.ToggleSwitch:
                content = Txt((c.Type == ComponentType.ToggleSwitch ? "⏻ " : c.Type == ComponentType.RadioButton ? "◉ " : "☑ ") + (c.Text ?? typeName)); border.Background = Brushes.Transparent; break;
            case ComponentType.Card or ComponentType.Panel or ComponentType.Container or ComponentType.TabControl:
                var inner = new DockPanel();
                if (c.Type == ComponentType.TabControl)
                {
                    var tabs = new WrapPanel();
                    foreach (var tname in (c.Prop(PropKeys.Tabs) ?? "تبويب").Split([',', '،', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                        tabs.Children.Add(new Border { Child = Txt(tname, 12), BorderThickness = new Thickness(0, 0, 0, 2), Margin = new Thickness(2, 0, 2, 0) }.WithResource(Border.BorderBrushProperty, "Hh.InputBorder"));
                    DockPanel.SetDock(tabs, Dock.Top); inner.Children.Add(tabs);
                }
                else if (!string.IsNullOrWhiteSpace(c.Text) && c.Type != ComponentType.Container) { var head = Txt(c.Text!, 13, true); DockPanel.SetDock(head, Dock.Top); inner.Children.Add(head); }
                bool layer=c.PropBool(PropKeys.Layer);
                if(layer) border.BorderThickness=new Thickness(0);
                var childPanel = RenderLevel(c.Children, c.Layout, Math.Max(10, c.Width - (layer?0:2)), Math.Max(10, c.Height - (layer?0:30)), c);
                childPanel.Tag = "container:" + c.Id;
                if (childPanel is Canvas) childPanel.Background = Brushes.Transparent;
                inner.Children.Add(childPanel);
                if (c.Children.Count == 0) inner.Children.Add(Ui.Muted(new TextBlock { Text = $"{typeName} — اسحب العناصر هنا", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false }));
                if (c.Type == ComponentType.Container) border.BorderBrush = new SolidColorBrush(Color.FromArgb(90, 128, 128, 128));
                content = inner; break;
            case ComponentType.DataGrid:
                var grid = new DockPanel();
                var cols = (c.Prop(PropKeys.Columns)?.Split([',', '،'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(x => table?.Field(x)?.DisplayName ?? x)
                    ?? table?.OrderedFields.Where(x => !x.HiddenInLists).Take(6).Select(x => x.DisplayName) ?? []).ToList();
                if(c.Prop(PropKeys.QueryId) is {} qid)
                {
                    var q=_w.Design.Queries.FirstOrDefault(x=>x.Id==qid);
                    tableName=q is null?"استعلام مفقود":"استعلام: "+q.Name;
                    cols=q?.Columns.Take(6).Select(x=>x.Caption??x.Operation?.Output??x.Field).ToList()??[];
                }
                var hdr = new UniformGrid { Rows = 1 };
                foreach (var col in cols.DefaultIfEmpty("عمود")) hdr.Children.Add(new Border { Child = Txt(col, 12, true), BorderThickness = new Thickness(0, 0, 1, 1) }.WithResource(Border.BorderBrushProperty, "Hh.Border"));
                DockPanel.SetDock(hdr, Dock.Top); grid.Children.Add(hdr);
                var bodyLines = new StackPanel();
                for (var i = 0; i < 6; i++) bodyLines.Children.Add(new Border { Height = 22, BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)) });
                grid.Children.Add(new Grid { Children = { bodyLines, Ui.Muted(new TextBlock { Text = $"▦ {tableName ?? "اختر جدولاً"}", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }) } });
                content = grid; break;
            case ComponentType.Chart:
                var kind = Controls.ChartControl.Parse(c.Prop(PropKeys.ChartType));
                var example=new Controls.ChartControl {Kind=kind,Title=c.Text??tableName,IsHitTestVisible=false};
                example.SetData([new("أ",4),new("ب",7),new("ج",3),new("د",5)]);
                content=example;break;
            case ComponentType.Kpi:
                content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Txt(c.Text ?? "مؤشر", 12), Txt($"{c.Prop(PropKeys.Icon) ?? "🔢"} 0", 24, true), Txt($"{AggregateArabic(c.Prop(PropKeys.Aggregate))} | {tableName}", 12) } };
                break;
            case ComponentType.Image:
                var src = c.Prop(PropKeys.ImagePath) is { } ip ? Ui.LoadFile(System.IO.Path.IsPathRooted(ip) ? ip : System.IO.Path.Combine(_w.S.Sys.Context.Paths.Root, ip)) : null;
                content = src is not null ? new Image { Source = src, Stretch = Stretch.Uniform } : Txt("🖼 صورة", 14);
                break;
            case ComponentType.ProgressBar:
                content = new ProgressBar { Value = 60, Height = 14, Margin = new Thickness(6), IsHitTestVisible = false }; border.Background = Brushes.Transparent; break;
            default:
                content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Children = { Txt($"{IconOf(c.Type)}  {typeName}", 13, true), Txt(tableName ?? c.Text ?? c.Name, 11) } };
                break;
        }
        var root = new Grid();
        root.Children.Add(content);
        var badge = new TextBlock { Text = (c.Locked ? "🔒 " : "") + (c.GroupId is not null ? "▣ " : "") + c.Name + (c.VisibleWhen is not null || c.RequiredRole is not null ? " ⓘ" : "") + (c.Events.Values.Any(v => v.Count > 0) ? " ⚡" : ""), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(3, 0, 3, 1), IsHitTestVisible = false };
        // Keep the identifier out of the content layer. On short controls the
        // metadata belongs in the accessible tip, not on top of the caption.
        badge.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Muted");
        badge.SetResourceReference(TextBlock.BackgroundProperty, "Hh.Surface");
        border.ToolTip = Ui.Col(Ui.Text(badge.Text, 13, true), Ui.Text(c.Text ?? typeName, 13));
        if (c.Height >= 90 && content is TextBlock)
        {
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(badge, 1);
            root.Children.Add(badge);
        }
        border.Child = root;
        border.MouseLeftButtonDown += OnItemDown;
        border.MouseMove += OnItemMove;
        border.MouseLeftButtonUp += OnItemUp;
        border.MouseRightButtonUp += (_, e) => { if (!_sel.Contains(c.Id)) { _sel.Clear(); _sel.Add(c.Id); UpdateSelection(); } border.ContextMenu = ItemMenu(); border.ContextMenu.IsOpen = true; e.Handled = true; };
        return border;
    }

    private ContextMenu ItemMenu()
    {
        var m = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };
        void I(string h, Action a) { var mi = new MenuItem { Header = h }; mi.Click += (_, _) => Ui.Run(a, h); m.Items.Add(mi); }
        I("✂ قص", Cut); I("نسخ", Copy); I("لصق", Paste); I("تكرار", Duplicate); I("تحديد الكل", SelectAll); I("حذف", DeleteSelected);
        m.Items.Add(new Separator());
        I("إحضار للأمام", BringFront); I("إرسال للخلف", SendBack); I("قفل / فتح", ToggleLock); I("تجميع", Group); I("فك التجميع", Ungroup);
        if (Single is { } c && ParentOf(c) is not null) I("نقل إلى مستوى الشاشة", () => MoveToScreen(c));
        return m;
    }

    private void MoveToScreen(ComponentDef c)
    {
        if(IsLocked(c)) { _info.Text="افتح قفل الطبقة أولاً"; return; }
        var o = AbsOrigin(ParentOf(c)!);
        _w.Change("نقل إلى الشاشة", () => { ParentListOf(c)!.Remove(c); c.X += o.X; c.Y += o.Y; Screen!.Components.Add(c); });
        RenderAll();
    }

    // ================================================================== geometry helpers
    /// <summary>Absolute origin (in surface coordinates) of a container's child area.</summary>
    private Point AbsOrigin(ComponentDef container)
    {
        if (_visuals.TryGetValue(container.Id, out var el) && FindChildPanel(el, container.Id) is { } panel && panel.IsLoaded)
            return panel.TranslatePoint(new Point(0, 0), _surface);
        var x = 0.0; var y = 0.0;
        for (var cur = container; cur is not null; cur = ParentOf(cur)) { x += cur.X; y += cur.Y + (cur.Type==ComponentType.Container ? 0 : 28); }
        return new Point(x, y);
    }

    private static Panel? FindChildPanel(DependencyObject root, string id)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var ch = VisualTreeHelper.GetChild(root, i);
            if (ch is Panel p && Equals(p.Tag, "container:" + id)) return p;
            if (FindChildPanel(ch, id) is { } found) return found;
        }
        return null;
    }

    /// <summary>The deepest absolute-layout container whose child area contains the point (excluding <paramref name="exclude"/> and its descendants).</summary>
    private ComponentDef? ContainerAt(Point p, ComponentDef? exclude)
    {
        if (Screen is not { } s) return null;
        ComponentDef? best = null; var bestDepth = -1;
        foreach (var c in s.AllComponents().Where(c => ComponentInfo.IsContainer(c.Type) && c.Visible && !IsLocked(c)))
        {
            if (exclude is not null && exclude.SelfAndDescendants().Contains(c)) continue;
            if (!_visuals.TryGetValue(c.Id, out var el) || !el.IsLoaded) continue;
            var tl = el.TranslatePoint(new Point(0, 0), _surface);
            if (!new Rect(tl, el.RenderSize).Contains(p)) continue;
            var depth = 0; for (var cur = ParentOf(c); cur is not null; cur = ParentOf(cur)) depth++;
            if (depth > bestDepth) { best = c; bestDepth = depth; }
        }
        return best;
    }

    // ================================================================== mouse: select + drag
    private void OnItemDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: string id } b) return;
        // the innermost component handles the click
        if (e.Handled) return;
        e.Handled = true;
        _surface.Focus();
        var c = Screen!.FindComponent(id)!;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var group = c.GroupId is { } gid ? Screen.AllComponents().Where(x => x.GroupId == gid).Select(x => x.Id).ToList() : [id];
        if (ctrl) { if (_sel.Contains(id)) foreach (var g in group) _sel.Remove(g); else foreach (var g in group) _sel.Add(g); }
        else if (!_sel.Contains(id)) { _sel.Clear(); foreach (var g in group) _sel.Add(g); }
        UpdateSelection();
        if (e.ClickCount == 2 && c.Type is ComponentType.Label or ComponentType.Button) { InlineEditText(c); return; }
        var movable = Selected.Where(x => !IsLocked(x) && LayoutOf(x) == LayoutMode.Absolute).ToList();
        if (movable.Count == 0) return;
        _drag = (e.GetPosition(_surface), _w.BeginEdit(), movable.ToDictionary(x => x.Id, x => new Point(x.X, x.Y)), false);
        b.CaptureMouse();
    }

    private void OnItemMove(object sender, MouseEventArgs e)
    {
        if (_drag is not { } d || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(_surface);
        double dx = p.X - d.Start.X, dy = p.Y - d.Start.Y;
        if (!d.Moved && Math.Abs(dx) + Math.Abs(dy) < 3) return;
        _drag = d with { Moved = true };
        foreach (var (id, origin) in d.Origins)
        {
            var c = Screen!.FindComponent(id);
            if (c is null || !_visuals.TryGetValue(id, out var el)) continue;
            var nx = Math.Max(0, Snap(origin.X + dx)); var ny = Math.Max(0, Snap(origin.Y + dy));
            var nw = c.Width; var nh = c.Height;
            SmartSnap(ref nx, ref ny, ref nw, ref nh, d.Origins.Keys.ToHashSet());
            c.X = nx; c.Y = ny;
            Canvas.SetLeft(el, c.X); Canvas.SetTop(el, c.Y);
        }
        DrawAdorners();
        _info.Text = d.Origins.Count == 1 && Single is { } sc ? $"{sc.Name}: س={sc.X:0} ص={sc.Y:0}" : $"تحريك {d.Origins.Count} عنصر";
    }

    private void OnItemUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement el) el.ReleaseMouseCapture();
        if (_drag is not { } d) return;
        _drag = null;
        if (!d.Moved) return;
        // re-parent a single dragged component when dropped into / out of an absolute container
        if (d.Origins.Count == 1 && Screen!.FindComponent(d.Origins.Keys.First()) is { } c)
        {
            var p = e.GetPosition(_surface);
            var target = ContainerAt(p, c);
            var currentParent = ParentOf(c);
            if (target != currentParent && (target is null || target.Layout == LayoutMode.Absolute || true))
            {
                var oldOrigin = currentParent is null ? new Point(0, 0) : AbsOrigin(currentParent);
                var newOrigin = target is null ? new Point(0, 0) : AbsOrigin(target);
                ParentListOf(c)!.Remove(c);
                c.X = Math.Max(0, Snap(c.X + oldOrigin.X - newOrigin.X)); c.Y = Math.Max(0, Snap(c.Y + oldOrigin.Y - newOrigin.Y));
                if (target?.Type == ComponentType.TabControl) c.Props[PropKeys.Tab] ??= "0";
                (target?.Children ?? Screen.Components).Add(c);
            }
        }
        _w.Commit(d.Snapshot, "تحريك");
        RenderAll();
    }

    private void InlineEditText(ComponentDef c)
    {
        var text = Ui.Prompt("تعديل النص", "النص:", c.Text, multiline: c.Type == ComponentType.Label);
        if (text is null) return;
        _w.Change("تعديل النص", () => c.Text = text);
        RenderAll();
    }

    // ================================================================== selection adorners + resize
    private void UpdateSelection()
    {
        DrawAdorners();
        SyncLayers();
        BuildInspector();
    }

    private void DrawAdorners()
    {
        _overlay.Children.Clear();
        if (Screen is not { } s) return;
        // smart-guide lines (drawn at the snapped coordinate in logical space)
        foreach (var (gx, gy, horz) in _guides)
        {
            var line = new Rectangle { StrokeThickness = 1, IsHitTestVisible = false };
            line.SetResourceReference(Shape.StrokeProperty, "Hh.Accent");
            if (horz) { line.Width = s.Width; line.Height = 0; Canvas.SetLeft(line, 0); Canvas.SetTop(line, gy); }
            else { line.Width = 0; line.Height = s.Height; Canvas.SetLeft(line, gx); Canvas.SetTop(line, 0); }
            _overlay.Children.Add(line);
        }
        foreach (var id in _sel)
        {
            if (!_visuals.TryGetValue(id, out var el) || !el.IsLoaded) continue;
            var tl = el.TranslatePoint(new Point(0, 0), _surface);
            var r = new Rectangle { Width = el.ActualWidth + 2, Height = el.ActualHeight + 2, StrokeThickness = 1.5, StrokeDashArray = _sel.Count > 1 ? new DoubleCollection { 3, 2 } : null, IsHitTestVisible = false };
            r.SetResourceReference(Shape.StrokeProperty, "Hh.Accent");
            Canvas.SetLeft(r, tl.X - 1); Canvas.SetTop(r, tl.Y - 1);
            _overlay.Children.Add(r);
        }
        if (Single is { } c && !IsLocked(c) && LayoutOf(c) == LayoutMode.Absolute && _visuals.TryGetValue(c.Id, out var v) && v.IsLoaded)
        {
            var tl = v.TranslatePoint(new Point(0, 0), _surface);
            var rect = new Rect(tl, new Size(v.ActualWidth, v.ActualHeight));
            foreach (var (hx, hy) in new (double, double)[] { (0, 0), (0.5, 0), (1, 0), (0, 0.5), (1, 0.5), (0, 1), (0.5, 1), (1, 1) })
            {
                var th = new Thumb { Width = 9, Height = 9, Cursor = (hx, hy) switch { (0.5, _) => Cursors.SizeNS, (_, 0.5) => Cursors.SizeWE, (0, 0) or (1, 1) => Cursors.SizeNWSE, _ => Cursors.SizeNESW } };
                th.Template = HandleTemplate;
                Canvas.SetLeft(th, rect.X + rect.Width * hx - 4.5); Canvas.SetTop(th, rect.Y + rect.Height * hy - 4.5);
                double fx = hx, fy = hy; string? snap = null; Rect start = default;
                th.DragStarted += (_, _) => { snap = _w.BeginEdit(); start = new Rect(c.X, c.Y, c.Width, c.Height); };
                th.DragDelta += (_, e) =>
                {
                    var x = c.X; var y = c.Y; var w = c.Width; var h = c.Height;
                    if (fx == 0) { var nx = Snap(x + e.HorizontalChange); w = Math.Max(8, w + (x - nx)); x = nx; }
                    else if (fx == 1) w = Math.Max(8, Snap(x + w + e.HorizontalChange) - x);
                    if (fy == 0) { var ny = Snap(y + e.VerticalChange); h = Math.Max(8, h + (y - ny)); y = ny; }
                    else if (fy == 1) h = Math.Max(8, Snap(y + h + e.VerticalChange) - y);
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && start.Height > 0) h = Math.Round(w * start.Height / start.Width);
                    SmartSnap(ref x, ref y, ref w, ref h, [c.Id]);
                    c.X = Math.Max(0, x); c.Y = Math.Max(0, y); c.Width = w; c.Height = h;
                    v.Width = w; v.Height = h; Canvas.SetLeft(v, c.X); Canvas.SetTop(v, c.Y);
                    _info.Text = $"{c.Name}: {w:0}×{h:0}";
                };
                th.DragCompleted += (_, _) => { if (snap is not null) _w.Commit(snap, "تغيير الحجم"); RenderAll(); };
                _overlay.Children.Add(th);
            }
        }
    }

    private static readonly ControlTemplate HandleTemplate = CreateHandleTemplate();
    private static ControlTemplate CreateHandleTemplate()
    {
        var t = new ControlTemplate(typeof(Thumb));
        var f = new FrameworkElementFactory(typeof(Border));
        f.SetResourceReference(Border.BackgroundProperty, "Hh.Text");
        f.SetResourceReference(Border.BorderBrushProperty, "Hh.Primary");
        f.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        t.VisualTree = f;
        return t;
    }

    // ================================================================== layers tree
    private void BuildLayers()
    {
        _layers.Items.Clear();
        if (Screen is not { } s) return;
        TreeViewItem Node(ComponentDef c)
        {
            var it = new TreeViewItem { Header = $"{(c.Visible ? "" : "🚫 ")}{(c.Locked ? "🔒 " : "")}{IconOf(c.Type)} {c.Name}" + (string.IsNullOrWhiteSpace(c.Text) ? "" : $"  «{c.Text}»"), Tag = c.Id, IsExpanded = true };
            foreach (var ch in c.Children.OrderByDescending(x => x.ZIndex)) it.Items.Add(Node(ch));
            return it;
        }
        foreach (var c in s.Components.OrderByDescending(x => x.ZIndex)) _layers.Items.Add(Node(c));
    }

    private void SyncLayers()
    {
        if (_sel.Count != 1) return;
        var id = _sel.First();
        TreeViewItem? Find(ItemsControl parent) { foreach (var o in parent.Items) if (o is TreeViewItem t) { if (Equals(t.Tag, id)) return t; if (Find(t) is { } f) return f; } return null; }
        if (Find(_layers) is { } item && !item.IsSelected)
        {
            _syncingLayers = true;
            try { item.IsSelected = true; item.BringIntoView(); }
            finally { _syncingLayers = false; }
        }
    }
}
