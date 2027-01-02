using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Blocks;

namespace HudHud360.App.Studio;

/// <summary>Block Studio: visual node graphs with typed ports (type-checked connections), 15+ categories, validation,
/// test run, applying builder blocks to the design, composite blocks, a personal library and block import/export.
/// Blocks run only through the engine's whitelisted operations — no arbitrary code.</summary>
public sealed partial class BlockStudio : IStudioSection
{
    private const double NodeW = 210, Head = 30, Row = 22;
    private readonly StudioWindow _w;
    private readonly ListBox _graphs = new() { MinHeight = 90, MaxHeight = 180 };
    private readonly StackPanel _palette = new();
    private readonly TextBox _search = new() { ToolTip = "بحث في الكتل" };
    private readonly Canvas _canvas = new() { Width = 3000, Height = 2000, Background = Brushes.Transparent, FlowDirection = FlowDirection.LeftToRight, Focusable = true };
    private readonly ScrollViewer _viewport;
    private readonly ScaleTransform _zoom = new(1, 1);
    private readonly TextBlock _scale = new() { Text = "100%", VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _inspector = new();
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly HashSet<string> _sel = [];
    private readonly Dictionary<string, Border> _nodeVisuals = [];
    private readonly HashSet<string> _issueNodes = [];
    private string? _graphId, _selLink;
    private (string NodeId, string Port, Point Start, Line Temp)? _wire;
    private (Point Start, string Snap, Dictionary<string, Point> Origins, bool Moved)? _drag;
    public string Title => "استوديو الكتل"; public string Icon => "puzzle";
    public FrameworkElement View { get; }

    public BlockStudio(StudioWindow w)
    {
        _w = w;
        Kit.LiveStatus(_status);
        _search.SetResourceReference(FrameworkElement.StyleProperty, "Hh.StudioSearch");
        Hint.SetText(_search, "بحث بالاسم أو المعرّف…");
        System.Windows.Automation.AutomationProperties.SetName(_search, "البحث في الكتل");
        System.Windows.Automation.AutomationProperties.SetName(_graphs, "المخططات");
        var gt = Kit.Tools(Ui.Btn("＋", AddGraph, tooltip: "مخطط جديد"), Ui.Btn("قوالب", AddTemplate, tooltip: "إنشاء مخطط مترابط من قالب"), Ui.Btn("✎", RenameGraph, tooltip: "إعادة تسمية"), Ui.Btn("🗑", DeleteGraph, tooltip: "حذف المخطط"));
        _graphs.SelectionChanged += (_, _) => { if (_graphs.SelectedItem is ListBoxItem { Tag: string id } && id != _graphId) { _graphId = id; _selLink = null; _sel.Clear(); _issueNodes.Clear(); Render(); FitGraph(); } };
        Ui.Debounce(_search, BuildPalette, 160);
        var lib = Kit.Tools(Ui.Btn("📥 استيراد كتلة", ImportBlock), Ui.Btn("📤 تصدير", ExportBlock, tooltip: "تصدير كتلة من مكتبتك الشخصية"), Ui.Btn("🗑 من المكتبة", DeleteLibraryBlock));
        var left = new DockPanel();
        var top = new StackPanel { Children = { Ui.Text("المخططات", 14, bold: true), gt, _graphs, Ui.Text("الكتل", 14, bold: true), _search } };
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(lib, Dock.Bottom);
        left.Children.Add(top); left.Children.Add(lib); left.Children.Add(Kit.Scroll(_palette));

        var tb = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var (t, a, tip) in new (string, Action, string)[] {
            ("✔ تحقق", Validate, "فحص المخطط: المنافذ المطلوبة والأنواع والخصائص"), ("▶ تشغيل", Run, "تشغيل المخطط على البيانات الحقيقية (التصميم المحفوظ)"),
            ("🐛 تتبع", () => { if (Graph is { } graph) _w.Show<BlockDebugger>().OpenGraph(graph.Id); else Ui.Info("اختر مخططاً أولاً."); }, "فتح المخطط في المصحح بوضع التجربة"),
            ("🕘 الإصدارات", () => _w.Show<VersionsDesigner>(), "مراجعة إصدارات تصميم النظام"),
            ("🏗 تطبيق على التصميم", ApplyToDesign, "تنفيذ كتل البناء (جداول/حقول/علاقات/شاشات) على التصميم الحالي"),
            ("◈ كتلة مركبة", MakeComposite, "تحويل الكتل المحددة إلى كتلة مركبة في مكتبتك"), ("⧉", DuplicateSelected, "تكرار المحدد"), ("🗑", DeleteSelected, "حذف المحدد (Delete)") })
        { var b = Ui.Btn(t, a, tooltip: tip); b.Margin = new Thickness(0, 0, 4, 4); tb.Children.Add(b); }
        _canvas.LayoutTransform = _zoom;
        tb.Children.Add(Kit.Tools(Ui.Btn("−", () => Zoom(_zoom.ScaleX - .1), tooltip: "تصغير"), _scale,
            Ui.Btn("＋", () => Zoom(_zoom.ScaleX + .1), tooltip: "تكبير"), Ui.Btn("احتواء", FitGraph)));
        tb.Children.Add(_status);
        var scroller = _viewport = new ScrollViewer { Content = _canvas, FlowDirection = FlowDirection.LeftToRight, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroller.SetResourceReference(Control.BackgroundProperty, "Hh.Surface2");
        _canvas.AllowDrop = true;
        _canvas.Drop += (_, e) => { if (e.Data.GetData("hh-block") is string id) Ui.Run(() => AddNode(id, e.GetPosition(_canvas)), "إضافة كتلة"); };
        _canvas.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == _canvas) { _sel.Clear(); _selLink = null; Render(); _canvas.Focus(); } };
        _canvas.MouseMove += OnCanvasMove;
        _canvas.MouseLeftButtonUp += OnCanvasUp;
        _canvas.KeyDown += (_, e) => { if (e.Key == Key.Delete) { Ui.Run(DeleteSelected); e.Handled = true; } };
        var center = new DockPanel();
        var toolbar = Kit.Scroll(tb);
        toolbar.MaxHeight = 164;
        DockPanel.SetDock(toolbar, Dock.Top);
        center.Children.Add(toolbar); center.Children.Add(scroller);
        View = Kit.ThreePane("blocks", "الكتل", "خصائص الكتلة", Kit.Panel(left), Kit.Panel(center), Kit.Panel(Kit.Scroll(_inspector)), 260, 330);
    }

    private BlockGraph? Graph => _w.Design.BlockGraph(_graphId);
    private BlockEngine Engine => _w.S.Sys.Blocks;
    private BlockDefinition? Def(BlockNode n) => Engine.Definition(n.BlockId);

    private void Zoom(double factor)
    {
        _zoom.ScaleX = _zoom.ScaleY = Math.Clamp(factor, .15, 2);
        _scale.Text = $"{_zoom.ScaleX:P0}";
    }

    private void FitGraph()
    {
        var viewer = _viewport;
        if (Graph is not { } g || g.Nodes.Count == 0) return;
        var right = g.Nodes.Max(n => n.X) + NodeW + 32;
        var bottom = g.Nodes.Max(n => n.Y + NodeHeight(Def(n))) + 32;
        if (viewer.ViewportWidth <= 0 || viewer.ViewportHeight <= 0) return;
        Zoom(Math.Min(1, Math.Min(viewer.ViewportWidth / right, viewer.ViewportHeight / bottom)));
        viewer.ScrollToHome();
    }

    internal void OpenGraph(string id, string? nodeId = null)
    {
        if (_w.Design.BlockGraph(id) is null) return;
        _graphId = id; _selLink = null; _sel.Clear();
        if (nodeId is not null) _sel.Add(nodeId);
        Reload();
        _canvas.Dispatcher.InvokeAsync(() =>
        {
            if (_graphId != id) return;
            if (nodeId is not null && _nodeVisuals.TryGetValue(nodeId, out var visual)) visual.BringIntoView();
            else FitGraph();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void Reload()
    {
        _issueNodes.Clear();
        _sel.RemoveWhere(id => Graph?.Nodes.Any(n => n.Id == id) != true);
        _graphs.Items.Clear();
        foreach (var g in _w.Design.BlockGraphs) _graphs.Items.Add(Kit.Item($"🧩 {g.Name}  ({g.Nodes.Count})", g.Id));
        if (Graph is null) _graphId = _w.Design.BlockGraphs.FirstOrDefault()?.Id;
        Kit.Select(_graphs, o => (string?)o == _graphId);
        BuildPalette();
        Render();
    }

    // ------------------------------------------------------------------ graphs
    private void AddGraph()
    {
        var n = Kit.Ask("مخطط جديد", "اسم المخطط:", "مخطط جديد");
        if (string.IsNullOrWhiteSpace(n)) return;
        var g = new BlockGraph { Name = n.Trim() };
        _w.Change("مخطط كتل جديد", () => _w.Design.BlockGraphs.Add(g));
        _graphId = g.Id; Reload();
    }

    private void RenameGraph()
    {
        if (Graph is not { } g) return;
        var n = Kit.Ask("إعادة تسمية", "الاسم:", g.Name);
        if (string.IsNullOrWhiteSpace(n)) return;
        _w.Change("إعادة تسمية مخطط", () => g.Name = n.Trim()); Reload();
    }

    private void DeleteGraph()
    {
        if (Graph is not { } g || !Ui.Confirm($"حذف المخطط «{g.Name}»؟", danger: true, yes: "حذف")) return;
        _w.Change("حذف مخطط", () => _w.Design.BlockGraphs.Remove(g));
        _graphId = null; Reload();
    }

    // ------------------------------------------------------------------ palette
    private void BuildPalette()
    {
        _palette.Children.Clear();
        var q = Kit.SearchKey(_search.Text);
        foreach (var grp in Engine.AllDefinitions.Where(d => q.Length == 0 || Kit.SearchKey($"{d.Name} {d.Description} {d.BlockId} {BlockCatalog.CategoryName(d.Category)}").Contains(q, StringComparison.OrdinalIgnoreCase)).GroupBy(d => d.Category).OrderBy(g => g.Key))
        {
            var sp = new StackPanel();
            foreach (var d in grp)
            {
                var b = new Button { Content = new TextBlock { Text = $"{d.Icon}  {d.Name}", TextWrapping = TextWrapping.Wrap }, ToolTip = d.Description + (d.BlockId.StartsWith("custom.") ? "\n(من مكتبتك الشخصية)" : ""), HorizontalContentAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 1, 0, 1), Padding = new Thickness(6, 3, 6, 3) };
                var id = d.BlockId; Point? down = null;
                b.Click += (_, _) => Ui.Run(() => AddNode(id, null), "إضافة كتلة");
                b.PreviewMouseLeftButtonDown += (_, e) => down = e.GetPosition(b);
                b.PreviewMouseMove += (_, e) =>
                {
                    if (e.LeftButton != MouseButtonState.Pressed || down is null) return;
                    var p = e.GetPosition(b);
                    if (Math.Abs(p.X - down.Value.X) + Math.Abs(p.Y - down.Value.Y) < 6) return;
                    down = null; DragDrop.DoDragDrop(b, new DataObject("hh-block", id), DragDropEffects.Copy);
                };
                sp.Children.Add(b);
            }
            _palette.Children.Add(new Expander { Header = $"{BlockCatalog.CategoryName(grp.Key)} ({grp.Count()})", Content = sp, IsExpanded = q.Length > 0 || grp.Key is BlockCategory.Automation or BlockCategory.Data });
        }
        if (_palette.Children.Count == 0) _palette.Children.Add(Ui.Text("لا توجد كتل مطابقة", wrap: true));
    }

    private void AddNode(string blockId, Point? at)
    {
        if (Graph is not { } g) { AddGraph(); if (Graph is null) return; g = Graph; }
        var d = Engine.Definition(blockId) ?? throw new HudHudException(ErrorCategory.NotFound, "الكتلة غير موجودة.");
        var p = at ?? new Point(40 + g.Nodes.Count % 5 * 240, 40 + g.Nodes.Count / 5 * 160);
        var n = new BlockNode { BlockId = blockId, X = Math.Max(0, p.X - NodeW / 2), Y = Math.Max(0, p.Y - 15) };
        foreach (var pr in d.Properties.Where(x => x.Default is not null)) n.Props[pr.Name] = pr.Default!;
        _w.Change("إضافة كتلة " + d.Name, () => g.Nodes.Add(n));
        _sel.Clear(); _sel.Add(n.Id); Render();
    }

    // ------------------------------------------------------------------ render
    private static double NodeHeight(BlockDefinition? d) => Head + Math.Max(1, Math.Max(d?.Inputs.Count() ?? 0, d?.Outputs.Count() ?? 0)) * Row + 10;
    // inputs on the right edge, outputs on the left edge: the flow reads right → left like Arabic text
    private static Point InPort(BlockNode n, int i) => new(n.X + NodeW, n.Y + Head + i * Row + Row / 2);
    private static Point OutPort(BlockNode n, int i) => new(n.X, n.Y + Head + i * Row + Row / 2);

    private Point? PortPoint(BlockNode n, string port, bool input)
    {
        var d = Def(n); if (d is null) return null;
        var list = (input ? d.Inputs : d.Outputs).ToList();
        var i = list.FindIndex(p => p.Name == port);
        return i < 0 ? null : input ? InPort(n, i) : OutPort(n, i);
    }

    private static Brush PortBrush(PortType t) => new SolidColorBrush(t switch
    {
        PortType.Flow => Color.FromRgb(0xE0, 0xE0, 0xE0), PortType.Text => Color.FromRgb(0x4F, 0xA3, 0xE0), PortType.Number => Color.FromRgb(0x5C, 0xC2, 0x7A),
        PortType.Boolean => Color.FromRgb(0xE0, 0x6C, 0x5A), PortType.Date => Color.FromRgb(0xB0, 0x7C, 0xE0), PortType.Record => Color.FromRgb(0xC9, 0xA2, 0x27),
        PortType.RecordList => Color.FromRgb(0xE3, 0xC3, 0x5A), PortType.Table => Color.FromRgb(0x8A, 0x9B, 0xA8), _ => Color.FromRgb(0x9E, 0x9E, 0x9E)
    });

    private void Render()
    {
        _canvas.Children.Clear(); _nodeVisuals.Clear();
        if (Graph is not { } g)
        {
            _status.Text = "لا يوجد مخطط محدد";
            _canvas.Children.Add(new TextBlock { Text = "أنشئ مخططاً بالزر «＋» أو اختر «قوالب».", Margin = new Thickness(40), FontSize = 15, FlowDirection = FlowDirection.RightToLeft });
            BuildInspector(); return;
        }
        _canvas.Width = Math.Max(3000, g.Nodes.Select(n => n.X + NodeW + 40).DefaultIfEmpty().Max());
        _canvas.Height = Math.Max(2000, g.Nodes.Select(n => n.Y + NodeHeight(Def(n)) + 40).DefaultIfEmpty().Max());
        // links
        foreach (var l in g.Links)
        {
            var a = g.Nodes.FirstOrDefault(n => n.Id == l.FromNodeId); var b = g.Nodes.FirstOrDefault(n => n.Id == l.ToNodeId);
            if (a is null || b is null || PortPoint(a, l.FromPort, false) is not { } p1 || PortPoint(b, l.ToPort, true) is not { } p2) continue;
            var type = Def(a)?.Outputs.FirstOrDefault(p => p.Name == l.FromPort)?.Type ?? PortType.Any;
            var dx = Math.Max(40, Math.Abs(p1.X - p2.X) / 2);
            var fig = new PathFigure { StartPoint = p1, Segments = { new BezierSegment(new Point(p1.X - dx, p1.Y), new Point(p2.X + dx, p2.Y), p2, true) } };
            var path = new Path { Data = new PathGeometry([fig]), Stroke = PortBrush(type), StrokeThickness = l.Id == _selLink ? 4 : 2.2, Cursor = Cursors.Hand, Tag = l.Id, ToolTip = BlockCatalog.PortTypeName(type) };
            if (type == PortType.Flow) path.StrokeDashArray = null; else path.StrokeDashArray = [4, 2];
            var lid = l.Id;
            path.MouseLeftButtonDown += (_, e) => { _selLink = lid; _sel.Clear(); Render(); _canvas.Focus(); e.Handled = true; };
            _canvas.Children.Add(path);
            var tip=new Point(p2.X+9,p2.Y);
            var arrow=new Polygon{Points=[tip,new Point(tip.X+10,tip.Y-5),new Point(tip.X+10,tip.Y+5)],Fill=path.Stroke,IsHitTestVisible=false};
            _canvas.Children.Add(arrow);
            path.ToolTip=$"{a.BlockId} · {l.FromPort} → {b.BlockId} · {l.ToPort} ({BlockCatalog.PortTypeName(type)})";
        }
        // nodes
        foreach (var n in g.Nodes)
        {
            var d = Def(n);
            var selected = _sel.Contains(n.Id);
            var border = new Border { Width = NodeW, Height = NodeHeight(d), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(selected ? 2.5 : 1), Tag = n.Id, FlowDirection = FlowDirection.RightToLeft };
            border.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
            if (_issueNodes.Contains(n.Id)) border.SetResourceReference(Border.BorderBrushProperty, "Hh.Danger");
            else border.SetResourceReference(Border.BorderBrushProperty, selected ? "Hh.Accent" : "Hh.Border");
            border.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.3 };
            var dock = new DockPanel();
            var head = new Border { Height = Head, CornerRadius = new CornerRadius(7, 7, 0, 0), Cursor = Cursors.SizeAll, Padding = new Thickness(8, 0, 8, 0) };
            head.SetResourceReference(Border.BackgroundProperty, d?.Category == BlockCategory.Composite ? "Hh.Accent" : "Hh.Primary");
            var ht = new TextBlock { Text = $"{d?.Icon ?? "⚠"} {n.Title ?? d?.Name ?? "كتلة غير موجودة: " + n.BlockId}", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            ht.SetResourceReference(TextBlock.ForegroundProperty, d?.Category == BlockCategory.Composite ? "Hh.OnAccent" : "Hh.OnPrimary");
            head.Child = Kit.Scroll(ht);
            DockPanel.SetDock(head, Dock.Top); dock.Children.Add(head);
            var body = new Grid { Margin = new Thickness(10, 0, 10, 0) };
            body.ColumnDefinitions.Add(new ColumnDefinition()); body.ColumnDefinitions.Add(new ColumnDefinition());
            var ins = new StackPanel(); var outs = new StackPanel();
            static ScrollViewer PortLabel(string text, TextAlignment align)
            {
                var label = Ui.Text(text, 12);
                label.TextAlignment = align;
                var viewport = Kit.Scroll(label);
                viewport.Height = Row;
                return viewport;
            }
            foreach (var p in d?.Inputs ?? []) ins.Children.Add(PortLabel(p.Label + (p.Required ? " *" : ""), TextAlignment.Right));
            foreach (var p in d?.Outputs ?? []) outs.Children.Add(PortLabel(p.Label, TextAlignment.Left));
            Grid.SetColumn(outs, 1); body.Children.Add(ins); body.Children.Add(outs);
            dock.Children.Add(body);
            border.Child = dock;
            Canvas.SetLeft(border, n.X); Canvas.SetTop(border, n.Y);
            var nid = n.Id;
            border.MouseLeftButtonDown += (_, e) => OnNodeDown(nid, border, e);
            border.MouseRightButtonUp += (_, e) => { if (!_sel.Contains(nid)) { _sel.Clear(); _sel.Add(nid); Render(); } NodeMenu().IsOpen = true; e.Handled = true; };
            _canvas.Children.Add(border);
            _nodeVisuals[n.Id] = border;
            // ports
            var inputs = d?.Inputs.ToList() ?? []; var outputs = d?.Outputs.ToList() ?? [];
            for (var i = 0; i < inputs.Count; i++) AddPort(n, inputs[i], InPort(n, i), true);
            for (var i = 0; i < outputs.Count; i++) AddPort(n, outputs[i], OutPort(n, i), false);
        }
        _status.Text = $"{g.Nodes.Count} كتلة • {g.Links.Count} وصلة" + (_sel.Count > 1 ? $" • {_sel.Count} محددة" : "");
        BuildInspector();
    }

    private void AddPort(BlockNode n, PortDef p, Point at, bool input)
    {
        var connected = Graph!.Links.Any(l => input ? l.ToNodeId == n.Id && l.ToPort == p.Name : l.FromNodeId == n.Id && l.FromPort == p.Name);
        var e = new Ellipse { Width = 13, Height = 13, Stroke = PortBrush(p.Type), StrokeThickness = 2.5, Fill = connected ? PortBrush(p.Type) : Brushes.Transparent, Cursor = Cursors.Cross,
            ToolTip = $"{p.Label} — {BlockCatalog.PortTypeName(p.Type)}{(p.Required ? " (مطلوب)" : "")}", Tag = new PortTag(n.Id, p.Name, input) };
        Canvas.SetLeft(e, at.X - 6.5); Canvas.SetTop(e, at.Y - 6.5); Panel.SetZIndex(e, 10);
        if (!input)
            e.MouseLeftButtonDown += (_, ev) =>
            {
                var line = new Line { X1 = at.X, Y1 = at.Y, X2 = at.X, Y2 = at.Y, Stroke = PortBrush(p.Type), StrokeThickness = 2, StrokeDashArray = [3, 2], IsHitTestVisible = false };
                _canvas.Children.Add(line);
                _wire = (n.Id, p.Name, at, line);
                _canvas.CaptureMouse();
                ev.Handled = true;
            };
        else
            e.MouseRightButtonUp += (_, ev) =>
            {
                var links = Graph!.Links.Where(l => l.ToNodeId == n.Id && l.ToPort == p.Name).ToList();
                if (links.Count == 0) return;
                _w.Change("فصل وصلة", () => Graph!.Links.RemoveAll(links.Contains));
                Render(); ev.Handled = true;
            };
        _canvas.Children.Add(e);
    }

    private sealed record PortTag(string NodeId, string Port, bool Input);

    private ContextMenu NodeMenu()
    {
        var m = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };
        void I(string h, Action a) { var mi = new MenuItem { Header = h }; mi.Click += (_, _) => Ui.Run(a, h); m.Items.Add(mi); }
        I("تكرار", DuplicateSelected); I("حذف", DeleteSelected); I("كتلة مركبة من المحدد", MakeComposite);
        I("فصل كل الوصلات", () => { var ids = _sel.ToHashSet(); _w.Change("فصل الوصلات", () => Graph!.Links.RemoveAll(l => ids.Contains(l.FromNodeId) || ids.Contains(l.ToNodeId))); Render(); });
        return m;
    }

    // ------------------------------------------------------------------ mouse
    private void OnNodeDown(string id, Border b, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Ellipse) return;
        e.Handled = true; _canvas.Focus(); _selLink = null;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { if (!_sel.Remove(id)) _sel.Add(id); Render(); return; }
        if (!_sel.Contains(id)) { _sel.Clear(); _sel.Add(id); Render(); }
        _drag = (e.GetPosition(_canvas), _w.BeginEdit(), Graph!.Nodes.Where(n => _sel.Contains(n.Id)).ToDictionary(n => n.Id, n => new Point(n.X, n.Y)), false);
        _canvas.CaptureMouse();
    }

    private void OnCanvasMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(_canvas);
        if (_wire is { } w) { w.Temp.X2 = p.X; w.Temp.Y2 = p.Y; return; }
        if (_drag is not { } d || e.LeftButton != MouseButtonState.Pressed) return;
        double dx = p.X - d.Start.X, dy = p.Y - d.Start.Y;
        if (!d.Moved && Math.Abs(dx) + Math.Abs(dy) < 3) return;
        _drag = d with { Moved = true };
        foreach (var (id, o) in d.Origins)
        {
            var n = Graph!.Nodes.First(x => x.Id == id);
            n.X = Math.Max(0, Math.Round((o.X + dx) / 10) * 10); n.Y = Math.Max(0, Math.Round((o.Y + dy) / 10) * 10);
            if (_nodeVisuals.TryGetValue(id, out var v)) { Canvas.SetLeft(v, n.X); Canvas.SetTop(v, n.Y); }
        }
    }

    private void OnCanvasUp(object sender, MouseButtonEventArgs e)
    {
        _canvas.ReleaseMouseCapture();
        if (_wire is { } w)
        {
            _wire = null;
            _canvas.Children.Remove(w.Temp);
            var hit = _canvas.InputHitTest(e.GetPosition(_canvas)) as FrameworkElement;
            if (hit?.Tag is PortTag { Input: true } target && Graph is { } g)
            {
                if (!Engine.CanConnect(g, w.NodeId, w.Port, target.NodeId, target.Port, out var reason)) { _status.Text = "✖ " + reason; Ui.Info(reason, "لا يمكن الوصل"); return; }
                Ui.Run(() =>
                {
                    _w.Change("وصل منفذين", () =>
                    {
                        // a data input accepts one source: replace an existing link into the same port
                        var tdef = Def(g.Nodes.First(n => n.Id == target.NodeId))?.Inputs.FirstOrDefault(p => p.Name == target.Port);
                        if (tdef?.Type != PortType.Flow) g.Links.RemoveAll(l => l.ToNodeId == target.NodeId && l.ToPort == target.Port);
                        g.Links.Add(new BlockLink { FromNodeId = w.NodeId, FromPort = w.Port, ToNodeId = target.NodeId, ToPort = target.Port });
                    });
                }, "وصل منفذين");
            }
            Render();
            return;
        }
        if (_drag is { } d) { _drag = null; if (d.Moved) { _w.Commit(d.Snap, "تحريك كتل"); Render(); } }
    }

    // ------------------------------------------------------------------ commands
    private void DeleteSelected()
    {
        if (Graph is not { } g) return;
        if (_selLink is { } lid) { _w.Change("حذف وصلة", () => g.Links.RemoveAll(l => l.Id == lid)); _selLink = null; Render(); return; }
        if (_sel.Count == 0) return;
        var ids = _sel.ToHashSet();
        _w.Change("حذف كتل", () => { g.Nodes.RemoveAll(n => ids.Contains(n.Id)); g.Links.RemoveAll(l => ids.Contains(l.FromNodeId) || ids.Contains(l.ToNodeId)); });
        _sel.Clear(); Render();
    }

    private void DuplicateSelected()
    {
        if (Graph is not { } g || _sel.Count == 0) return;
        var map = new Dictionary<string, string>();
        var nodes = g.Nodes.Where(n => _sel.Contains(n.Id)).Select(n => { var c = Json.DeepClone(n); map[n.Id] = c.Id = Domain.Ids.New(); c.X += 30; c.Y += 30; return c; }).ToList();
        var links = g.Links.Where(l => map.ContainsKey(l.FromNodeId) && map.ContainsKey(l.ToNodeId)).Select(l => new BlockLink { FromNodeId = map[l.FromNodeId], FromPort = l.FromPort, ToNodeId = map[l.ToNodeId], ToPort = l.ToPort }).ToList();
        _w.Change("تكرار كتل", () => { g.Nodes.AddRange(nodes); g.Links.AddRange(links); });
        _sel.Clear(); foreach (var n in nodes) _sel.Add(n.Id);
        Render();
    }

    private void Validate()
    {
        if (Graph is not { } g) return;
        var issues = Engine.Validate(g, _w.Design);
        _issueNodes.Clear();
        foreach (var i in issues.Where(i => i.IsError && i.NodeId is not null)) _issueNodes.Add(i.NodeId!);
        var first = issues.FirstOrDefault(i => i.IsError && i.NodeId != null)?.NodeId;
        if (first != null) { _sel.Clear(); _sel.Add(first); _selLink = null; }
        Render();
        if (issues.Count == 0) { _status.Text = "✔ المخطط سليم"; Ui.Info("لا توجد مشكلات في المخطط.", "تحقق"); return; }
        if (first != null && _nodeVisuals.TryGetValue(first, out var visual)) visual.BringIntoView();
        _status.Text = $"التحقق: {issues.Count(i => i.IsError)} خطأ، {issues.Count(i => !i.IsError)} تحذير";
        string Name(string? id) => id is null ? "المخطط" : g.Nodes.FirstOrDefault(n => n.Id == id) is { } n ? n.Title ?? Def(n)?.Name ?? n.BlockId : "?";
        Ui.Info(string.Join("\n", issues.Select(i => $"{(i.IsError ? "✖" : "⚠")} {Name(i.NodeId)}: {i.Message}")), $"نتيجة التحقق ({issues.Count(i => i.IsError)} خطأ)");
    }

    private void Run()
    {
        if (Graph is not { } g) return;
        var errors = Engine.Validate(g, _w.Design).Where(i => i.IsError).ToList();
        if (errors.Count > 0) { Validate(); return; }
        if (_w.IsDirty && !Ui.Confirm("يوجد تعديلات غير محفوظة. التشغيل يستخدم المخطط الحالي لكن على قاعدة البيانات بالتصميم المحفوظ (الجداول الجديدة غير موجودة بعد). متابعة؟")) return;
        if (!Ui.Confirm("تشغيل المخطط ينفذ عملياته على البيانات الحقيقية (إنشاء/تعديل سجلات، إشعارات...). متابعة؟", "تشغيل المخطط", yes: "تشغيل")) return;
        var graph = Json.DeepClone(g);
        _ = Exec();
        async Task Exec()
        {
            var res = await Engine.RunAsync(graph, new BlockRunContext { Session = _w.S.User });
            _issueNodes.Clear();
            if (res.FailedNodeId is { } f) _issueNodes.Add(f);
            Render();
            var log = string.Join("\n", res.Log.TakeLast(60));
            if (res.Success) Ui.Info($"اكتمل التشغيل ({res.Steps} خطوة).\n\n{log}", "تشغيل المخطط");
            else Ui.Error($"{res.Error}\n\n{log}", "فشل التشغيل");
        }
    }

    private void ApplyToDesign()
    {
        if (Graph is not { } g) return;
        Engines.Blocks.BlockBuildResult? res = null;
        _w.Change("تطبيق مخطط على التصميم", () => res = Engine.ApplyToDesign(g, _w.Design));
        if (res is null) return;
        var msg = res.Created.Count == 0 ? "لا توجد كتل بناء في المخطط (كتل الجداول والحقول والعلاقات والشاشات)." : "تم إنشاء:\n• " + string.Join("\n• ", res.Created);
        if (res.Issues.Count > 0) msg += "\n\nملاحظات:\n" + string.Join("\n", res.Issues.Select(i => (i.IsError ? "✖ " : "⚠ ") + i.Message));
        if (res.Roles.Count > 0) msg += $"\n\nأدوار مقترحة ({res.Roles.Count}) تُنشأ عند الحفظ من قسم المستخدمين.";
        msg += "\n\nاضغط «حفظ وتطبيق» لإنشاء البنية في قاعدة البيانات، أو «تراجع» للإلغاء.";
        Ui.Info(msg, "تطبيق على التصميم");
    }

    private void MakeComposite()
    {
        if (Graph is not { } g || _sel.Count == 0) { Ui.Info("حدد كتلة أو أكثر (Ctrl+نقر)."); return; }
        var name = Kit.Ask("كتلة مركبة", "اسم الكتلة المركبة:");
        if (string.IsNullOrWhiteSpace(name)) return;
        var def = Engine.CreateComposite(g, _sel.ToList(), name);
        AppHost.Platform.SaveBlock(AppHost.S, def);
        if (Ui.Confirm($"تم حفظ «{def.Name}» في مكتبتك الشخصية ({def.Ports.Count} منفذ).\nاستبدال الكتل المحددة بالكتلة المركبة في هذا المخطط؟", yes: "استبدال", no: "إبقاء"))
        {
            var ids = _sel.ToHashSet();
            var node = new BlockNode { BlockId = def.BlockId, X = g.Nodes.Where(n => ids.Contains(n.Id)).Average(n => n.X), Y = g.Nodes.Where(n => ids.Contains(n.Id)).Average(n => n.Y) };
            string? Exposed(string nodeId, string port) => def.Exposed.FirstOrDefault(x => x.InnerNodeId == nodeId && x.InnerPort == port)?.Name;
            _w.Change("استبدال بكتلة مركبة", () =>
            {
                var rewired = new List<BlockLink>();
                foreach (var l in g.Links)
                {
                    var fromIn = ids.Contains(l.FromNodeId); var toIn = ids.Contains(l.ToNodeId);
                    if (fromIn && toIn) continue;
                    if (!fromIn && !toIn) { rewired.Add(l); continue; }
                    if (toIn && Exposed(l.ToNodeId, l.ToPort) is { } inName) rewired.Add(new BlockLink { FromNodeId = l.FromNodeId, FromPort = l.FromPort, ToNodeId = node.Id, ToPort = inName });
                    if (fromIn && Exposed(l.FromNodeId, l.FromPort) is { } outName) rewired.Add(new BlockLink { FromNodeId = node.Id, FromPort = outName, ToNodeId = l.ToNodeId, ToPort = l.ToPort });
                }
                g.Nodes.RemoveAll(n => ids.Contains(n.Id));
                g.Nodes.Add(node);
                g.Links = rewired;
            });
            _sel.Clear(); _sel.Add(node.Id);
        }
        BuildPalette(); Render();
    }

    private List<BlockDefinition> Library() => Engine.Library.ToList();

    private void ExportBlock()
    {
        var lib = Library();
        if (lib.Count == 0) { Ui.Info("مكتبتك الشخصية فارغة. أنشئ كتلة مركبة أولاً."); return; }
        var d = Ui.Choose("تصدير كتلة", "الكتلة:", lib, x => $"{x.Icon} {x.Name}");
        if (d is null) return;
        var path = Ui.SaveFile("كتلة هدهد ٣٦٠|*.hhblock", d.Name + ".hhblock");
        if (path is null) return;
        System.IO.File.WriteAllText(path, BlockEngine.ExportBlock(d), new System.Text.UTF8Encoding(false));
        Ui.Info("تم التصدير.");
    }

    private void ImportBlock()
    {
        var path = Ui.OpenFile("كتلة هدهد ٣٦٠|*.hhblock;*.json");
        if (path is null) return;
        var def = AppHost.Platform.ImportBlockFile(AppHost.S, path);
        BuildPalette();
        Ui.Info($"تم استيراد «{def.Name}» إلى مكتبتك الشخصية.");
    }

    private void DeleteLibraryBlock()
    {
        var lib = Library();
        if (lib.Count == 0) { Ui.Info("مكتبتك الشخصية فارغة."); return; }
        var d = Ui.Choose("حذف من المكتبة", "الكتلة:", lib, x => $"{x.Icon} {x.Name}");
        if (d is null) return;
        var used = _w.Design.BlockGraphs.Count(g => g.Nodes.Any(n => n.BlockId == d.BlockId));
        if (!Ui.Confirm($"حذف «{d.Name}» من مكتبتك؟" + (used > 0 ? $"\nمستخدمة في {used} مخطط في هذا النظام وستظهر كـ«كتلة غير موجودة»." : ""), danger: true, yes: "حذف")) return;
        AppHost.Platform.DeleteBlock(AppHost.S, d.BlockId);
        BuildPalette(); Render();
    }

    // ------------------------------------------------------------------ inspector
    private void BuildInspector()
    {
        _inspector.Children.Clear();
        if (Graph is not { } g) return;
        if (_sel.Count != 1 || g.Nodes.FirstOrDefault(n => n.Id == _sel.First()) is not { } n)
        {
            _inspector.Children.Add(Ui.Text("المخطط", 15, bold: true));
            _inspector.Children.Add(Kit.Row("الوصف", Kit.Text(_w, "وصف المخطط", () => g.Description, v => g.Description = v, multiline: true)));
            _inspector.Children.Add(Ui.Text("• اسحب من منفذ إخراج (يسار الكتلة) إلى منفذ إدخال (يمين الكتلة) للوصل.\n• الأنواع يجب أن تتوافق، والألوان تدل على النوع.\n• نقر يمين على منفذ إدخال يفصل وصلاته.\n• Ctrl+نقر لتحديد عدة كتل.\n• يمكن تشغيل المخطط من زر في الشاشات بإجراء «تشغيل مخطط كتل».", 12, muted: true, wrap: true));
            return;
        }
        var d = Def(n);
        _inspector.Children.Add(Ui.Text($"{d?.Icon} {d?.Name ?? n.BlockId}", 15, bold: true));
        if (d is null) { _inspector.Children.Add(Ui.Text("تعريف الكتلة غير موجود (ربما حُذفت من المكتبة).", 12, muted: true, wrap: true)); return; }
        _inspector.Children.Add(Ui.Text(d.Description, 12, muted: true, wrap: true));
        _inspector.Children.Add(Kit.Row("عنوان مخصص", Kit.Text(_w, "عنوان الكتلة", () => n.Title, v => n.Title = v, after: Render)));
        string? Get(string k) => n.P(k);
        void Set(string k, string? v) { if (string.IsNullOrWhiteSpace(v)) n.Props.Remove(k); else n.Props[k] = v; }
        var tableProp = d.Properties.FirstOrDefault(p => p.Editor == "table")?.Name;
        foreach (var p in d.Properties)
        {
            var label = p.Label + (p.Required ? " *" : "");
            FrameworkElement editor = p.Editor switch
            {
                "table" => Kit.Combo(_w, p.Label, _w.Design.Tables.Select(t => ((string?)t.Name, t.DisplayName)).Prepend((null, "—")), () => Get(p.Name), v => Set(p.Name, v), Render),
                "field" when tableProp is null => Kit.Combo(_w, p.Label,
                    _w.Design.Tables.SelectMany(t => t.OrderedFields.Select(f => ((string?)f.Name, $"{t.DisplayName} · {f.DisplayName} ({f.Name})"))).Prepend((null, "—")),
                    () => Get(p.Name), v => Set(p.Name, v), Render),
                "field" => Kit.Combo(_w, p.Label, (_w.Design.Table(Get(tableProp))?.OrderedFields ?? []).Select(f => ((string?)f.Name, f.DisplayName)).Prepend((null, "—")), () => Get(p.Name), v => Set(p.Name, v), Render),
                "choice" => Kit.Combo(_w, p.Label, p.Choices.Select(c => ((string?)c, c)).Prepend((null, "—")), () => Get(p.Name), v => Set(p.Name, v), Render),
                "bool" => Kit.Check(_w, p.Label, () => Get(p.Name) is "true", v => Set(p.Name, v ? "true" : "false"), Render),
                "role" => Kit.Combo(_w, p.Label, _w.S.Sys.Users.Roles().Select(r => ((string?)r.Name, r.Name)).Prepend((null, "—")), () => Get(p.Name), v => Set(p.Name, v), Render),
                "screen" => Kit.Combo(_w, p.Label, _w.Design.Screens.Select(s => ((string?)s.Id, s.ToString())).Prepend((null, "—")), () => Get(p.Name), v => Set(p.Name, v), Render),
                "report" => Kit.Combo(_w, p.Label, _w.Design.Reports.Select(s => ((string?)s.Id, s.ToString())).Prepend((null, "—")), () => Get(p.Name), v => Set(p.Name, v), Render),
                "workflow" => Kit.Combo(_w, p.Label, _w.Design.Workflows.Select(s => ((string?)s.Id, s.ToString())).Prepend((null, "—")), () => Get(p.Name), v => Set(p.Name, v), Render),
                "number" => Kit.Number(_w, p.Label, () => double.TryParse(Get(p.Name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : null, v => Set(p.Name, v?.ToString(System.Globalization.CultureInfo.InvariantCulture)), Render),
                "expression" => Kit.Text(_w, p.Label, () => Get(p.Name), v =>
                {
                    if (v is not null && !Core.Expressions.ExpressionParser.TryParse(v.TrimStart('='), out _, out var err)) throw new HudHudException(ErrorCategory.Validation, "خطأ في التعبير: " + err);
                    Set(p.Name, v);
                }, ltr: true, after: Render),
                "multiline" => Kit.Text(_w, p.Label, () => Get(p.Name), v => Set(p.Name, v), multiline: true, after: Render),
                _ => Kit.Text(_w, p.Label, () => Get(p.Name), v => Set(p.Name, v), after: Render)
            };
            _inspector.Children.Add(p.Editor == "bool" ? editor : Kit.Row(label, editor));
        }
        var ports = string.Join("\n", d.Ports.Select(p => $"{(p.Direction == PortDirection.Input ? "⇠ إدخال" : "⇢ إخراج")}: {p.Label} — {BlockCatalog.PortTypeName(p.Type)}{(p.Required ? " *" : "")}"));
        _inspector.Children.Add(new Expander { Header = "المنافذ", Content = Ui.Text(ports, 11.5, wrap: true), Margin = new Thickness(0, 8, 0, 0) });
        _inspector.Children.Add(Ui.Text($"المعرّف: {d.BlockId} • الإصدار {d.Version}", 10.5, muted: true));
    }
}
