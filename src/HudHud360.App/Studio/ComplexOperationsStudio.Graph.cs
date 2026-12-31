using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using K = HudHud360.Domain.Logic.OperationKind;

namespace HudHud360.App.Studio;

public sealed partial class ComplexOperationsStudio
{
    private const double CardWidth = 194, CardHeight = 106;
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent, Focusable = true, AllowDrop = true };
    private readonly ScrollViewer _viewport = new() { FlowDirection = FlowDirection.LeftToRight, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Dictionary<string, Border> _cards = [];
    private readonly WrapPanel _editTools = new();
    private readonly TextBlock _zoomText = Ui.Text("100%", 12);
    private double _zoom = 1;
    private (string Id, string Port, string? Case)? _link;
    private List<OperationNode> _clipboard = [];
    private int _pasteRound;
    private Point? _origin;
    private bool _panning;
    private Vector _offset;
    private Vector _movement;

    private static string Label(K k) => k switch
    {
        K.Start => "بداية", K.End => "نهاية", K.Return => "إرجاع", K.Stop => "إيقاف", K.Break => "خروج من الحلقة", K.Continue => "متابعة الحلقة",
        K.Set => "تعيين / معادلة", K.If => "شرط", K.Switch => "حالات", K.Validate => "تحقق", K.Repeat => "تكرار بعدد", K.ForEach => "لكل عنصر",
        K.While => "طالما", K.DoWhile => "نفذ ثم تحقق", K.Call => "استدعاء عملية", K.Parallel => "حسابات متوازية", K.Wait => "انتظار",
        K.Rules => "قواعد الأعمال", K.Read => "قراءة", K.Query => "استعلام", K.Create => "إنشاء سجل", K.Update => "تحديث سجل", K.Delete => "حذف سجل",
        K.Filter => "تصفية", K.Sort => "فرز", K.Group => "تجميع بيانات", K.Merge => "دمج قائمتين", K.Map => "تحويل", K.Begin => "بدء معاملة",
        K.Commit => "اعتماد المعاملة", K.Rollback => "تراجع عن المعاملة", K.Comment => "تعليق",
        K.ExportExcel => "تصدير Excel", K.CreateWord => "إنشاء مستند Word", K.CreatePresentation => "عرض PowerPoint", _ => k.ToString()
    };
    private static bool IsLoop(K k) => k is K.Repeat or K.ForEach or K.While or K.DoWhile;
    private static bool HasNext(K k) => k is not (K.End or K.Stop or K.Return or K.Continue or K.Break or K.Switch);
    private static bool Recoverable(K k) => HasNext(k) && !IsLoop(k) && k is not (K.Create or K.Update or K.Delete or K.Call or K.Begin or K.Commit or K.Rollback or K.ExportExcel or K.CreateWord or K.CreatePresentation) || k == K.Switch;
    private static string NextLabel(K k) => k == K.If ? "نعم" : IsLoop(k) ? "الجسم" : "التالي";
    private static string OtherLabel(K k) => k == K.If ? "لا" : IsLoop(k) ? "خروج" : "افتراضي";

    private FrameworkElement Graph()
    {
        var kinds = new ComboBox { Width = 165 };
        foreach (var k in Enum.GetValues<K>()) kinds.Items.Add(new ComboBoxItem { Content = $"{Label(k)} • {k}", Tag = k });
        kinds.SelectedIndex = (int)K.Set;
        AutomationProperties.SetName(kinds, "نوع العقدة الجديدة");
        K Kind() => (K)((ComboBoxItem)kinds.SelectedItem).Tag;
        var add = Ui.Btn("＋ عقدة", () => AddNode(Kind()), "Hh.PrimaryButton", "انقر للإدراج بعد التحديد أو اسحب إلى اللوحة لعقدة مستقلة");
        Point? start = null;
        add.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(add);
        add.PreviewMouseMove += (_, e) =>
        {
            if (start is not { } p || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(add) - p).Length < 6) return;
            start = null; add.ReleaseMouseCapture();
            DragDrop.DoDragDrop(add, new DataObject(typeof(K), Kind()), DragDropEffects.Copy);
        };
        _canvas.Drop += (_, e) =>
        {
            if (Editable && e.Data.GetData(typeof(K)) is K k && Enum.IsDefined(k)) Ui.Run(() => AddNode(k, e.GetPosition(_canvas)));
        };
        foreach (var element in new FrameworkElement[] { kinds, add, Ui.Btn("نسخ", Copy), Ui.Btn("لصق", Paste), Ui.Btn("تجميع", () => Group(true)),
            Ui.Btn("فك", () => Group(false), tooltip: "فك مجموعة التحديد"), Ui.Btn("ترتيب", ArrangeNodes, tooltip: "ترتيب العقد تلقائياً حسب مسارات التنفيذ"),
            Ui.Btn("●", Breakpoints, tooltip: "تبديل نقاط التوقف F9"), Ui.Btn("؟ شرح الأداة", ContextHelpForSelection, tooltip: "مساعدة سياقية للعقدة المحددة"), Ui.Btn("حذف", DeleteNodes) })
        { element.Margin = new Thickness(2); _editTools.Children.Add(element); }
        var nav = Kit.Tools(Ui.Btn("خصائص العملية", () => SelectNodes([])), Ui.Btn("بحث", FindNode), Ui.Btn("−", () => Zoom(_zoom / 1.2)),
            _zoomText, Ui.Btn("＋", () => Zoom(_zoom * 1.2)), Ui.Btn("ملاءمة", () => Zoom(Math.Min(_viewport.ViewportWidth / _canvas.Width, _viewport.ViewportHeight / _canvas.Height))));
        _viewport.Content = _canvas;
        _viewport.SizeChanged += (_, _) => ExtendDropArea();
        AutomationProperties.SetName(_canvas, "مخطط مسارات العملية");
        _viewport.PreviewMouseWheel += (_, e) =>
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            Zoom(_zoom * (e.Delta > 0 ? 1.2 : 1 / 1.2), e.GetPosition(_viewport)); e.Handled = true;
        };
        _canvas.MouseLeftButtonDown += (_, e) =>
        {
            if (e.Handled) return;
            _canvas.Focus(); SelectNodes([]); _panning = true;
            _offset = new(_viewport.HorizontalOffset, _viewport.VerticalOffset); _origin = e.GetPosition(_viewport);
            _canvas.CaptureMouse(); _canvas.Cursor = Cursors.ScrollAll; e.Handled = true;
        };
        _canvas.MouseMove += (_, e) =>
        {
            if (_origin is not { } p || !_canvas.IsMouseCaptured) return;
            if (_panning)
            {
                var shift = _offset - (e.GetPosition(_viewport) - p);
                _viewport.ScrollToHorizontalOffset(shift.X); _viewport.ScrollToVerticalOffset(shift.Y); return;
            }
            if (Current == null) return;
            var move = e.GetPosition(_canvas) - p;
            var selected = Current.Nodes.Where(n => _selected.Contains(n.Id)).ToList();
            if (selected.Count == 0) return;
            _movement = new(Math.Max(-selected.Min(n => n.X), move.X), Math.Max(-selected.Min(n => n.Y), move.Y));
            foreach (var node in selected) _cards[node.Id].RenderTransform = new TranslateTransform(_movement.X, _movement.Y);
        };
        _canvas.MouseLeftButtonUp += (_, _) =>
        {
            if (!_canvas.IsMouseCaptured) return;
            var move = _movement;
            _canvas.ReleaseMouseCapture();
            if (move.Length > 2) Ui.Run(() => Edit("تحريك العقد", op =>
            {
                foreach (var n in op.Nodes.Where(n => _selected.Contains(n.Id))) { n.X += move.X; n.Y += move.Y; }
            }));
        };
        _canvas.LostMouseCapture += (_, _) =>
        {
            _origin = null; _movement = default; _canvas.Cursor = null;
            foreach (var card in _cards.Values) card.RenderTransform = Transform.Identity;
        };
        _canvas.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { _canvas.ReleaseMouseCapture(); SelectNodes([]); }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A && Current != null) SelectNodes(Current.Nodes.Select(n => n.Id));
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) Copy();
            else if (Editable && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V) Ui.Run(Paste);
            else if (Editable && e.Key == Key.Delete) Ui.Run(DeleteNodes);
            else if (Editable && e.Key == Key.F9) Ui.Run(Breakpoints);
            else return;
            e.Handled = true;
        };
        var toolbar = Kit.Scroll(Ui.Col(_editTools, nav)); toolbar.MaxHeight = 175;
        DockPanel.SetDock(toolbar, Dock.Top);
        return new DockPanel { Children = { toolbar, _viewport } };
    }

    private void Zoom(double factor, Point? anchor = null)
    {
        if (!double.IsFinite(factor)) return;
        var center = anchor ?? new Point(_viewport.ViewportWidth / 2, _viewport.ViewportHeight / 2);
        double next = Math.Clamp(factor, 0.12, 2.5), scale = next / _zoom;
        var x = (_viewport.HorizontalOffset + center.X) * scale - center.X;
        var y = (_viewport.VerticalOffset + center.Y) * scale - center.Y;
        _zoom = next; _canvas.LayoutTransform = new ScaleTransform(next, next); _zoomText.Text = $"{next:P0}";
        ExtendDropArea();
        _viewport.UpdateLayout(); _viewport.ScrollToHorizontalOffset(x); _viewport.ScrollToVerticalOffset(y);
    }

    // Keep the blank part of the viewport interactive, without affecting fit-to-graph calculations.
    private void ExtendDropArea()
    {
        _canvas.MinWidth = Math.Max(0, _viewport.ActualWidth - 22) / _zoom;
        _canvas.MinHeight = Math.Max(0, _viewport.ActualHeight - 22) / _zoom;
    }

    private void ArrangeNodes()
    {
        if (Current is not { Nodes.Count: > 0 } op) return;
        var map = op.Nodes.ToDictionary(n => n.Id);
        var seen = new HashSet<string>();
        var levels = new List<List<OperationNode>>();
        var queue = new Queue<(OperationNode Node, int Depth)>();
        foreach (var first in op.Nodes.OrderByDescending(n => n.Kind == K.Start))
        {
            if (!seen.Add(first.Id)) continue;
            queue.Enqueue((first, levels.Count));
            while (queue.TryDequeue(out var row))
            {
                if (row.Depth == levels.Count) levels.Add([]);
                levels[row.Depth].Add(row.Node);
                var node = row.Node;
                foreach (var id in node.Cases.Values.Prepend(node.Next).Append(node.Alternate).Append(node.OnError))
                    if (map.TryGetValue(id, out var target) && seen.Add(id)) queue.Enqueue((target, row.Depth + 1));
            }
        }
        Edit("ترتيب العقد", _ =>
        {
            for (int i = 0; i < levels.Count; i++)
                for (int j = 0; j < levels[i].Count; j++)
                {
                    var node = levels[i][j]; node.X = 42 + 278 * j; node.Y = 48 + 184 * i;
                }
        });
        _viewport.ScrollToHome();
    }

    private void Draw()
    {
        _canvas.Children.Clear(); _cards.Clear();
        var nodes = Current?.Nodes ?? [];
        _canvas.Width = Math.Max(340, nodes.Select(n => n.X + CardWidth + 95).DefaultIfEmpty().Max());
        _canvas.Height = Math.Max(320, nodes.Select(n => n.Y + CardHeight + 100).DefaultIfEmpty().Max());
        if (nodes.Count == 0)
        {
            Place(Ui.Text(Current == null ? "ابدأ بعملية جديدة أو قالب" : "أضف عقدة بداية", 18, true), 30, 42); return;
        }
        var byId = nodes.ToDictionary(n => n.Id);
        var groups = new Dictionary<string, List<OperationNode>>();
        foreach (var n in nodes)
        {
            string path = "";
            foreach (var part in n.Group.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(12))
            {
                path = path == "" ? part : path + "/" + part;
                if (!groups.ContainsKey(path)) groups.Add(path, []);
                groups[path].Add(n);
            }
        }
        foreach (var (name, members) in groups)
        {
            double pad = Math.Max(5, 18 - name.Count(c => c == '/') * 3);
            double left = Math.Max(0, members.Min(n => n.X) - pad), top = Math.Max(0, members.Min(n => n.Y) - 2 * pad);
            var title = Ui.Text("▣ " + name, 12, true); title.Cursor = Cursors.Hand;
            title.MouseLeftButtonDown += (_, e) => { e.Handled = true; SelectNodes(members.Select(n => n.Id)); };
            var box = new Border { Width = members.Max(n => n.X) + CardWidth + pad - left, Height = members.Max(n => n.Y) + CardHeight + pad - top,
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(4, 0, 4, 0), Child = title };
            title.VerticalAlignment = VerticalAlignment.Top; box.SetResourceReference(Border.BorderBrushProperty, "Hh.Muted"); Place(box, left, top);
        }
        foreach (var n in nodes)
        {
            void Edge(string id, string label, string brush, double fraction)
            {
                if (byId.TryGetValue(id, out var target)) DrawEdge(n, target, label, brush, fraction);
            }
            Edge(n.Next, NextLabel(n.Kind), "Hh.PrimaryText", .3);
            Edge(n.Alternate, OtherLabel(n.Kind), "Hh.Success", .65);
            Edge(n.OnError, "خطأ", "Hh.Danger", .9);
            int i = 0;
            foreach (var (key, to) in n.Cases) Edge(to, key, "Hh.PrimaryText", .1 + .48 * (++i / (double)(n.Cases.Count + 1)));
        }
        foreach (var n in nodes)
        {
            var parallel = n.Kind == K.Parallel && n.ParallelOperations.Count > 0;
            string summary = parallel ? (n.AwaitBranch.Length == 0 ? "انتظار الجميع" : $"انتظار «{n.AwaitBranch}» فقط")
                : n.Kind == K.Parallel ? string.Join(" ∥ ", n.Bindings.Keys) : n.Expression.Length > 0 ? n.Expression : n.Comment;
            string details = parallel ? summary + "\n" + string.Join(" ∥ ", n.ParallelOperations.Keys) : summary;
            var head = Ui.Text($"{(n.Breakpoint ? "●  " : "")}{n}", 14, true);
            head.SetResourceReference(TextBlock.ForegroundProperty, n.Breakpoint ? "Hh.Danger" : "Hh.PrimaryText");
            var sub = Ui.Text(parallel ? $"عمليات متوازية • {n.ParallelOperations.Count}" : $"{Label(n.Kind)}  {n.Target}", 12);
            var note = Ui.Text(summary, 12, muted: true);
            // Coordinates are user-owned. Keep the ports anchored and let the
            // text scroll within the remaining area rather than spilling onto links.
            var content = new DockPanel();
            var ports = new WrapPanel();
            void Port(string key, string title)
            {
                var port = Ui.Text("◉ " + title, 12, true); port.Margin = new Thickness(3, 2, 3, 0); port.Cursor = Cursors.Cross;
                port.ToolTip = "اختر المنفذ ثم انقر العقدة الهدف";
                port.MouseLeftButtonDown += (_, e) => { e.Handled = true; _canvas.Focus(); BeginLink(n.Id, key); };
                ports.Children.Add(port);
            }
            if (Editable)
            {
                if (HasNext(n.Kind)) Port("next", NextLabel(n.Kind));
                if (IsLoop(n.Kind) || n.Kind is K.If or K.Switch) Port("alt", OtherLabel(n.Kind));
                if (Recoverable(n.Kind)) Port("error", "خطأ");
            }
            DockPanel.SetDock(ports, Dock.Bottom);
            content.Children.Add(ports);
            content.Children.Add(Kit.Scroll(Ui.Col(head, sub, note)));
            var card = new Border { Width = CardWidth, Height = CardHeight, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(2),
                Padding = new Thickness(8, 5, 8, 4), FlowDirection = FlowDirection.RightToLeft, Child = content,
                ToolTip = $"{n} • {n.Kind}\n{n.Comment}\n{details}\n{n.Group}", Cursor = Cursors.Hand };
            card.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
            card.MouseLeftButtonDown += (_, e) => { e.Handled = true; Ui.Run(() => CardDown(n.Id, e)); };
            _cards[n.Id] = card; Place(card, n.X, n.Y);
        }
        Highlight();
    }

    private void Place(UIElement child, double x, double y)
    {
        Canvas.SetLeft(child, x); Canvas.SetTop(child, y); _canvas.Children.Add(child);
    }

    private void DrawEdge(OperationNode from, OperationNode target, string label, string brush, double fraction)
    {
        var a = new Point(from.X + CardWidth * fraction, from.Y + CardHeight);
        var b = new Point(target.X + CardWidth / 2, target.Y);
        var points = new PointCollection { a };
        if (b.Y - a.Y > 44)
        {
            double y = (a.Y + b.Y) / 2;
            points.Add(new(a.X, y)); points.Add(new(b.X, y));
        }
        else
        {
            var x = Math.Max(from.X, target.X) + CardWidth + 12 + 34 * fraction;
            points.Add(new(a.X, a.Y + 24)); points.Add(new(x, a.Y + 24)); points.Add(new(x, b.Y - 14)); points.Add(new(b.X, b.Y - 14));
        }
        points.Add(b);
        var line = new Polyline { Points = points, StrokeThickness = 1.8, IsHitTestVisible = false };
        line.SetResourceReference(Shape.StrokeProperty, brush); _canvas.Children.Add(line);
        var arrow = new Polygon { Points = [b, new(b.X - 5, b.Y - 9), new(b.X + 5, b.Y - 9)], IsHitTestVisible = false };
        arrow.SetResourceReference(Shape.FillProperty, brush); _canvas.Children.Add(arrow);
        var name = Ui.Text(label, 11, true); name.SetResourceReference(TextBlock.ForegroundProperty, brush);
        name.MaxWidth = 80; name.TextWrapping = TextWrapping.Wrap; name.ToolTip = label;
        Place(name, a.X + 4, a.Y + 2);
    }

    private void Highlight()
    {
        foreach (var (id, card) in _cards) card.SetResourceReference(Border.BorderBrushProperty, _selected.Contains(id) ? "Hh.Primary" : "Hh.Border");
    }

    private void SelectNodes(IEnumerable<string> ids)
    {
        var values = ids.ToArray();
        _selected.Clear(); _selected.UnionWith(values); _link = null;
        _status.Text = _selected.Count == 0 ? "" : $"المحدد: {_selected.Count} • Ctrl لتحديد عدة عقد";
        Highlight(); Inspect(); _properties.ScrollToTop();
        RefreshSimplePanelsSafe();
    }

    private void CardDown(string id, MouseButtonEventArgs e)
    {
        _canvas.Focus();
        if (Editable && _link is { } link)
        {
            if (Current?.Nodes.FirstOrDefault(n => n.Id == id)?.Kind == K.Start) { _status.Text = "لا يمكن الربط بعقدة البداية"; return; }
            _link = null;
            Edit("ربط مسار", op =>
            {
                var n = op.Nodes.Single(n => n.Id == link.Id);
                if (link.Case != null) n.Cases[link.Case] = id;
                else if (link.Port == "alt") n.Alternate = id;
                else if (link.Port == "error") n.OnError = id;
                else n.Next = id;
            });
            return;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (!_selected.Add(id)) _selected.Remove(id);
            SelectNodes(_selected); return;
        }
        if (!_selected.Contains(id)) SelectNodes([id]);
        if (!Editable) return;
        _panning = false; _origin = e.GetPosition(_canvas); _canvas.CaptureMouse();
    }

    private void BeginLink(string id, string port, string? key = null)
    {
        SelectNodes([id]); _link = (id, port, key);
        _status.Text = "اختر عقدة الوجهة بالنقر عليها أو اضغط Esc للإلغاء";
    }

    private void FindNode()
    {
        if (Current == null) return;
        var n = Ui.Choose("انتقال إلى عقدة", "العقد", Current.Nodes, n => $"{n} • {Label(n.Kind)} • {n.Group} • {n.Target}");
        if (n != null) { SelectNodes([n.Id]); _cards[n.Id].BringIntoView(); }
    }

    private void AddNode(K kind, Point? drop = null)
    {
        if (Current is not { } op || !Editable) return;
        if (op.Nodes.Count >= 1000 || kind == K.Start && op.Nodes.Any(n => n.Kind == K.Start)) { Ui.Info("راجع حد العقد أو تكرار عقدة البداية."); return; }
        var after = drop == null && Single is { } n && HasNext(n.Kind) && kind is not (K.Start or K.Comment) ? n : null;
        var node = new OperationNode { Kind = kind, Name = $"{Label(kind)} {op.Nodes.Count + 1}", Group = after?.Group ?? "",
            X = Math.Max(10, drop?.X ?? after?.X ?? 40), Y = Math.Max(24, drop?.Y ?? after?.Y + 170 ?? op.Nodes.Select(x => x.Y + 170).DefaultIfEmpty(40).Max()) };
        Edit("إضافة عقدة", def =>
        {
            if (after != null)
            {
                foreach (var item in def.Nodes.Where(x => x.Y >= node.Y - 36 && Math.Abs(x.X - node.X) < CardWidth + 15)) item.Y += 170;
                if (HasNext(kind)) node.Next = after.Next;
                if (kind == K.If || IsLoop(kind) || kind == K.Switch) node.Alternate = after.Next;
                if (IsLoop(kind)) node.Next = "";
                after.Next = node.Id;
            }
            def.Nodes.Add(node); _selected.Clear(); _selected.Add(node.Id);
        });
        _cards[node.Id].BringIntoView(); _properties.ScrollToTop();
    }

    private static List<OperationNode> CloneNodes(IEnumerable<OperationNode> nodes)
    {
        var copy = Json.DeepClone(nodes.ToList());
        var ids = copy.ToDictionary(n => n.Id, _ => Domain.Ids.New());
        string Map(string old) => ids.GetValueOrDefault(old, "");
        foreach (var n in copy)
        {
            n.Id = Map(n.Id); n.Next = Map(n.Next); n.Alternate = Map(n.Alternate); n.OnError = Map(n.OnError);
            n.Cases = n.Cases.ToDictionary(c => c.Key, c => Map(c.Value));
        }
        return copy;
    }

    private void Copy()
    {
        if (Current == null || _selected.Count == 0) { _status.Text = "حدد عقداً للنسخ"; return; }
        _pasteRound = 0;
        _clipboard = CloneNodes(Current.Nodes.Where(n => _selected.Contains(n.Id)));
        _status.Text = $"تم نسخ {_clipboard.Count} عقدة بالمسارات الداخلية";
    }

    private void Paste()
    {
        if (Current is not { } op || _clipboard.Count == 0) { _status.Text = "انسخ بعض العقد أولاً"; return; }
        if (op.Nodes.Count + _clipboard.Count > 1000 || op.Nodes.Any(n => n.Kind == K.Start) && _clipboard.Any(n => n.Kind == K.Start))
        { Ui.Info("استبعد البداية المكررة أو قلل عدد العقد."); return; }
        var nodes = CloneNodes(_clipboard);
        var top = nodes.Min(n => n.Y); var left = nodes.Min(n => n.X);
        var shift = 80 + 26 * (_pasteRound++ % 8);
        Edit("لصق عقد", def =>
        {
            _selected.Clear();
            foreach (var n in nodes)
            {
                n.X += _viewport.HorizontalOffset / _zoom + shift - left; n.Y += _viewport.VerticalOffset / _zoom + shift - top;
                _selected.Add(n.Id); def.Nodes.Add(n);
            }
        });
    }

    private void Group(bool assign)
    {
        if (_selected.Count == 0) { _status.Text = "حدّد العقد أولاً"; return; }
        var name = assign ? Kit.Ask("تجميع العقد", "اسم المجموعة أو مسار مثل: الأصل/الفرع", Single?.Group)?.Trim() : "";
        if (name == null) return;
        Edit("مجموعة العقد", op => { foreach (var n in op.Nodes.Where(n => _selected.Contains(n.Id))) n.Group = name; });
    }

    private void Breakpoints()
    {
        if (_selected.Count == 0) { _status.Text = "حدد عقدة أولاً"; return; }
        Edit("نقاط توقف", op => { foreach (var n in op.Nodes.Where(n => _selected.Contains(n.Id))) n.Breakpoint = !n.Breakpoint; });
    }

    private void DeleteNodes()
    {
        if (_selected.Count == 0 || !Ui.Confirm($"حذف {_selected.Count} عقدة وروابطها؟", danger: true, yes: "حذف")) return;
        _link = null;
        Edit("حذف العقد", op =>
        {
            op.Nodes.RemoveAll(n => _selected.Contains(n.Id));
            foreach (var n in op.Nodes)
            {
                if (_selected.Contains(n.Next)) n.Next = "";
                if (_selected.Contains(n.Alternate)) n.Alternate = "";
                if (_selected.Contains(n.OnError)) n.OnError = "";
                foreach (var key in n.Cases.Where(c => _selected.Contains(c.Value)).Select(c => c.Key).ToArray()) n.Cases.Remove(key);
            }
            _selected.Clear();
        });
    }
}
