using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HudHud360.Domain.Layouts;
using HudHud360.Reporting.Layout;

namespace HudHud360.App.ReportStudio;

/// <summary>
/// The designer page. The background is a raster of the engine's design page — produced by the same layout engine and renderer as the
/// preview, PDF and print — so what is drawn here is what will be printed. On top of it the surface draws margins, rulers, grid,
/// band separators, selection handles, smart guides and the drag ghost, and turns mouse gestures into <see cref="DesignSession"/> edits.
/// </summary>
public sealed class DesignSurface : FrameworkElement
{
    public const double Ruler = 22;
    private readonly DesignSession _ds;
    private LayoutResult? _design;
    private BitmapSource? _raster;
    private double _zoom = 1;
    public HashSet<string> Selection { get; } = [];
    public string? SelectedBand { get; private set; }
    public bool ShowGrid { get; set; } = true;
    public string? PainterSource { get; set; }
    public event Action? SelectionChanged;
    public event Action<string>? EditTextRequested;
    public event Action<double, double>? PointerMm;

    private enum Drag { None, Move, Resize, Rubber, Band }
    private Drag _drag;
    private Point _start, _now;
    private int _handle;
    private Rect _ghostStart;
    private string? _bandDrag;
    private double _bandStartH;
    private List<DesignSession.Guide> _guides = [];
    private readonly Typeface _ui = new(Infrastructure.Ui.InterfaceFont(), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public DesignSurface(DesignSession ds)
    {
        _ds = ds;
        Focusable = true;
        AllowDrop = true;
        ClipToBounds = true;
        FlowDirection = FlowDirection.LeftToRight;   // page coordinates are always left-to-right
    }

    public double Zoom { get => _zoom; set { _zoom = Math.Clamp(value, 0.25, 4); InvalidateMeasure(); InvalidateVisual(); } }
    private double K => ReportUi.DipPerPt * _zoom;

    public void SetDesign(LayoutResult design, BitmapSource? raster)
    {
        _design = design; _raster = raster;
        Selection.RemoveWhere(id => _ds.Find(id) is null);
        InvalidateMeasure(); InvalidateVisual();
    }

    private PageOut? Page => _design?.Pages.FirstOrDefault();

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Page is not { } p) return new Size(400, 400);
        return new Size(Ruler + p.WidthPt * K + 40, Ruler + p.HeightPt * K + 40);
    }

    // ------------------------------------------------------------------ geometry (DIPs relative to the page origin)
    private Rect ElementRect(LayoutBand b, LayoutElement e)
    {
        if (_design is null || !_design.BandOffsets.TryGetValue(b.Id, out var off)) return Rect.Empty;
        var left = b.Kind == BandKind.Background ? 0 : Units.Pt(_ds.Layout.Page.Margins.Left);
        var x = (left + Units.Pt(e.X)) * K; var y = (off.Top + Units.Pt(e.Y)) * K;
        return new Rect(x, y, Math.Max(e.Kind == ElementKind.Line ? 0 : 2, Units.Pt(e.W) * K), Math.Max(e.Kind == ElementKind.Line ? 1 : 2, Units.Pt(e.H) * K));
    }

    private Rect BandRect(LayoutBand b) =>
        _design is not null && _design.BandOffsets.TryGetValue(b.Id, out var off) && Page is { } p ? new Rect(0, off.Top * K, p.WidthPt * K, Math.Max(1, off.Height * K)) : Rect.Empty;

    private Point ToPage(Point surface) => new(surface.X - Ruler, surface.Y - Ruler);

    private (LayoutBand Band, LayoutElement Element)? HitElement(Point pg)
    {
        foreach (var b in Enumerable.Reverse(_ds.Layout.Bands))
            foreach (var e in b.Elements.OrderByDescending(x => x.Z))
            {
                if (e.Hidden) continue;
                var r = ElementRect(b, e);
                // No layout for this band yet (first render still running, or a band was just
                // added): ElementRect is Rect.Empty and Inflate on it throws
                // "Cannot call this method on the Empty Rect". Such an element is not hittable.
                if (r.IsEmpty) continue;
                if (e.Kind == ElementKind.Line) r.Inflate(0, 3);
                if (r.Contains(pg)) return (b, e);
            }
        return null;
    }

    private LayoutBand? HitBand(Point pg) => _ds.Layout.Bands.FirstOrDefault(b => BandRect(b) is { IsEmpty: false } r && r.Contains(pg));

    private LayoutBand? HitBandEdge(Point pg) => _ds.Layout.Bands.FirstOrDefault(b => BandRect(b) is { IsEmpty: false } r && Math.Abs(pg.Y - r.Bottom) <= 3 && pg.X >= 0 && pg.X <= r.Width);

    private static IEnumerable<Point> Handles(Rect r)
    {
        yield return r.TopLeft; yield return new Point(r.Left + r.Width / 2, r.Top); yield return r.TopRight; yield return new Point(r.Right, r.Top + r.Height / 2);
        yield return r.BottomRight; yield return new Point(r.Left + r.Width / 2, r.Bottom); yield return r.BottomLeft; yield return new Point(r.Left, r.Top + r.Height / 2);
    }

    private int HitHandle(Point pg)
    {
        if (Selection.Count != 1 || _ds.Find(Selection.First()) is not { } f || f.Element.Locked) return -1;
        var rect = ElementRect(f.Band, f.Element);
        if (rect.IsEmpty) return -1;   // layout not computed yet: no handles to hit
        var i = 0;
        foreach (var h in Handles(rect))
        {
            if (Math.Abs(h.X - pg.X) <= 5 && Math.Abs(h.Y - pg.Y) <= 5) return i;
            i++;
        }
        return -1;
    }

    // ------------------------------------------------------------------ rendering
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x5A, 0x5C, 0x60)), null, new Rect(RenderSize));
        if (Page is not { } p) { Text(dc, "جارٍ رسم التصميم…", new Point(30, 30), 14, TryFindResource("Hh.Text") as Brush ?? Brushes.Gray); return; }
        var pageRect = new Rect(Ruler, Ruler, p.WidthPt * K, p.HeightPt * K);
        DrawRulers(dc, p);
        dc.PushTransform(new TranslateTransform(Ruler, Ruler));
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, pageRect.Width, pageRect.Height));
        if (_raster is not null) dc.DrawImage(_raster, new Rect(0, 0, pageRect.Width, pageRect.Height));
        // margins
        var marginPen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x1E, 0x90, 0xFF)), 0.8) { DashStyle = DashStyles.Dash };
        dc.DrawRectangle(null, marginPen, new Rect(p.Left * K, p.Top * K, (p.Right - p.Left) * K, (p.Bottom - p.Top) * K));
        var safe = Units.Pt(_ds.Layout.Page.SafeAreaMm) * K;
        dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0xC0, 0x00, 0x00)), 0.6) { DashStyle = DashStyles.Dot }, new Rect(safe, safe, Math.Max(0, pageRect.Width - 2 * safe), Math.Max(0, pageRect.Height - 2 * safe)));
        if (ShowGrid && _zoom >= 0.6) DrawGrid(dc, p);
        // bands
        foreach (var b in _ds.Layout.Bands)
        {
            var r = BandRect(b);
            if (r.IsEmpty) continue;
            var selected = SelectedBand == b.Id;
            if (!b.Visible) dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)), null, r);
            if (selected) dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x18, 0xB0, 0x8A, 0x1E)), null, r);
            dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0xB0, 0x8A, 0x1E)), selected ? 1.5 : 0.8), new Point(0, r.Bottom), new Point(r.Width, r.Bottom));
            var tag = $"{(string.IsNullOrWhiteSpace(b.Name) ? ReportUi.Label(b.Kind) : b.Name)}{(b.Visible ? "" : " (مخفي)")}{(b.Pages != PageScope.All ? " • " + ReportUi.Label(b.Pages) : "")}";
            var ft = Format(tag, 12, new SolidColorBrush(Color.FromRgb(0x8A, 0x6A, 0x10)));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xF8, 0xE1)), null, new Rect(2, r.Top + 1, ft.Width + 6, ft.Height + 2));
            dc.DrawText(ft, new Point(5, r.Top + 2));
        }
        // hidden / locked hints and selection
        var selPen = new Pen(new SolidColorBrush(Color.FromRgb(0x1E, 0x90, 0xFF)), 1.2);
        foreach (var b in _ds.Layout.Bands)
            foreach (var e in b.Elements)
            {
                var r = ElementRect(b, e);
                if (r.IsEmpty) continue;
                if (e.Hidden) dc.DrawRectangle(null, new Pen(Brushes.Gray, 0.6) { DashStyle = DashStyles.Dot }, r);
                if (!Selection.Contains(e.Id)) continue;
                dc.DrawRectangle(null, selPen, r);
                if (Selection.Count == 1 && !e.Locked)
                    foreach (var h in Handles(r)) dc.DrawRectangle(Brushes.White, selPen, new Rect(h.X - 3.5, h.Y - 3.5, 7, 7));
                if (e.Locked) Text(dc, "🔒", new Point(r.Right - 16, r.Top - 18), 12, Brushes.DimGray);
                if (Math.Abs(e.Rotation) > 0.01) Text(dc, $"⟳{e.Rotation:0}°", new Point(r.Left, r.Top - 18), 12, Brushes.DimGray);
            }
        // drag feedback
        if (_drag is Drag.Move or Drag.Resize)
        {
            var ghost = Ghost();
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x30, 0x1E, 0x90, 0xFF)), new Pen(Brushes.DodgerBlue, 1) { DashStyle = DashStyles.Dash }, ghost);
            var mm = $"{Units.Mm(ghost.X / K):0.#}, {Units.Mm(ghost.Y / K):0.#}  •  {Units.Mm(ghost.Width / K):0.#}×{Units.Mm(ghost.Height / K):0.#} مم";
            Text(dc, mm, new Point(ghost.Left, ghost.Bottom + 3), 12, Brushes.DodgerBlue);
            var guidePen = new Pen(Brushes.DeepPink, 0.8);
            if (_ds.Find(Selection.FirstOrDefault() ?? "") is { } f && _design!.BandOffsets.TryGetValue(f.Band.Id, out var off))
            {
                var left = f.Band.Kind == BandKind.Background ? 0 : Units.Pt(_ds.Layout.Page.Margins.Left);
                foreach (var g in _guides)
                    if (g.Vertical) { var x = (left + Units.Pt(g.Position)) * K; dc.DrawLine(guidePen, new Point(x, off.Top * K), new Point(x, (off.Top + off.Height) * K)); }
                    else { var y = (off.Top + Units.Pt(g.Position)) * K; dc.DrawLine(guidePen, new Point(0, y), new Point(pageRect.Width, y)); }
            }
        }
        if (_drag == Drag.Rubber)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x20, 0x1E, 0x90, 0xFF)), new Pen(Brushes.DodgerBlue, 0.8) { DashStyle = DashStyles.Dot }, new Rect(ToPage(_start), ToPage(_now)));
        if (_drag == Drag.Band && _bandDrag is not null && _ds.Layout.Band(_bandDrag) is { } bd)
        {
            var r = BandRect(bd);
            var y = r.Top + Math.Max(0, Units.Pt(NewBandHeight()) * K);
            dc.DrawLine(new Pen(Brushes.DeepPink, 1.2) { DashStyle = DashStyles.Dash }, new Point(0, y), new Point(r.Width, y));
            Text(dc, $"{NewBandHeight():0.#} مم", new Point(4, y + 2), 12, Brushes.DeepPink);
        }
        dc.Pop();
    }

    private void DrawRulers(DrawingContext dc, PageOut p)
    {
        var bg = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE));
        dc.DrawRectangle(bg, null, new Rect(Ruler, 0, p.WidthPt * K, Ruler));
        dc.DrawRectangle(bg, null, new Rect(0, Ruler, Ruler, p.HeightPt * K));
        var pen = new Pen(Brushes.Gray, 0.6);
        var stepMm = _zoom < 0.5 ? 10 : _zoom < 1.2 ? 5 : 1;
        var wmm = Units.Mm(p.WidthPt); var hmm = Units.Mm(p.HeightPt);
        // 12px labels need ~30 DIP between them: label every 10, 20 or 50 mm depending on zoom
        var labelMm = Units.Pt(10) * K >= 30 ? 10 : Units.Pt(20) * K >= 30 ? 20 : 50;
        for (var mm = 0; mm <= wmm; mm += stepMm)
        {
            var x = Ruler + Units.Pt(mm) * K; var major = mm % 10 == 0;
            dc.DrawLine(pen, new Point(x, Ruler), new Point(x, Ruler - (major ? 10 : 5)));
            if (mm % labelMm == 0) Text(dc, mm.ToString(CultureInfo.InvariantCulture), new Point(x + 2, 0), 12, Brushes.DimGray);
        }
        for (var mm = 0; mm <= hmm; mm += stepMm)
        {
            var y = Ruler + Units.Pt(mm) * K; var major = mm % 10 == 0;
            dc.DrawLine(pen, new Point(Ruler, y), new Point(Ruler - (major ? 10 : 5), y));
            if (mm % labelMm == 0) Text(dc, mm.ToString(CultureInfo.InvariantCulture), new Point(1, y + 1), 12, Brushes.DimGray);
        }
        // margin markers
        var mk = new SolidColorBrush(Color.FromArgb(0x60, 0x1E, 0x90, 0xFF));
        dc.DrawRectangle(mk, null, new Rect(Ruler + p.Left * K, 0, (p.Right - p.Left) * K, 3));
        dc.DrawRectangle(mk, null, new Rect(0, Ruler + p.Top * K, 3, (p.Bottom - p.Top) * K));
    }

    private void DrawGrid(DrawingContext dc, PageOut p)
    {
        var step = Math.Max(_ds.GridMm, 1) * 5;
        var dot = new SolidColorBrush(Color.FromArgb(0x50, 0x60, 0x60, 0x60));
        for (var mm = 0.0; Units.Pt(mm) < p.Right - p.Left; mm += step)
            for (var y = p.Top; y < p.Bottom; y += Units.Pt(step))
                dc.DrawRectangle(dot, null, new Rect((p.Left + Units.Pt(mm)) * K - 0.5, y * K - 0.5, 1, 1));
    }

    private FormattedText Format(string s, double size, Brush brush) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _ui, Math.Max(size, HudHud360.App.Infrastructure.Ui.MinFontSize), brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void Text(DrawingContext dc, string s, Point at, double size, Brush brush) => dc.DrawText(Format(s, size, brush), at);

    // ------------------------------------------------------------------ mouse
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var pg = ToPage(e.GetPosition(this));
        _start = _now = e.GetPosition(this);
        if (e.ClickCount == 2 && HitElement(pg) is { } dbl) { EditTextRequested?.Invoke(dbl.Element.Id); return; }
        var h = HitHandle(pg);
        if (h >= 0) { _drag = Drag.Resize; _handle = h; _ghostStart = ElementRect(_ds.Find(Selection.First())!.Value.Band, _ds.Find(Selection.First())!.Value.Element); CaptureMouse(); return; }
        if (HitBandEdge(pg) is { } edge && HitElement(pg) is null) { _drag = Drag.Band; _bandDrag = edge.Id; _bandStartH = edge.HeightMm; CaptureMouse(); return; }
        var hit = HitElement(pg);
        if (hit is { } x)
        {
            if (PainterSource is { } src && src != x.Element.Id) { _ds.FormatPainter(src, [x.Element.Id]); PainterSource = null; Cursor = null; return; }
            var ctrl = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
            if (ctrl) { if (!Selection.Remove(x.Element.Id)) Selection.Add(x.Element.Id); }
            else if (!Selection.Contains(x.Element.Id)) { Selection.Clear(); Selection.Add(x.Element.Id); }
            SelectedBand = x.Band.Id;
            SelectionChanged?.Invoke();
            if (!x.Element.Locked && Selection.Count > 0) { _drag = Drag.Move; _ghostStart = ElementRect(x.Band, x.Element); CaptureMouse(); }
            InvalidateVisual();
            return;
        }
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) Selection.Clear();
        SelectedBand = HitBand(pg)?.Id;
        SelectionChanged?.Invoke();
        _drag = Drag.Rubber; CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        var pg = ToPage(pos);
        if (_design is not null && HitBand(pg) is { } band && _design.BandOffsets.TryGetValue(band.Id, out var off))
        {
            var left = band.Kind == BandKind.Background ? 0 : Units.Pt(_ds.Layout.Page.Margins.Left);
            PointerMm?.Invoke(Units.Mm(pg.X / K - left), Units.Mm(pg.Y / K - off.Top));
        }
        if (_drag == Drag.None)
        {
            Cursor = PainterSource is not null ? Cursors.Pen : HitHandle(pg) is var h and >= 0 ? (h % 4 == 1 ? Cursors.SizeNS : h % 4 == 3 ? Cursors.SizeWE : h is 0 or 4 ? Cursors.SizeNWSE : Cursors.SizeNESW)
                : HitBandEdge(pg) is not null && HitElement(pg) is null ? Cursors.SizeNS : HitElement(pg) is { } hit ? (hit.Element.Locked ? Cursors.No : Cursors.SizeAll) : null;
            return;
        }
        _now = pos;
        if (_drag == Drag.Move && Selection.Count > 0 && _design is not null && _ds.Find(Selection.First()) is { } f
            && _design.BandOffsets.TryGetValue(f.Band.Id, out var dragOff))
        {
            var g = Ghost();
            var left = f.Band.Kind == BandKind.Background ? 0 : Units.Pt(_ds.Layout.Page.Margins.Left);
            var (_, _, guides) = _ds.SmartSnap(f.Element.Id, Units.Mm(g.X / K - left), Units.Mm(g.Y / K - dragOff.Top), f.Element.W, f.Element.H);
            _guides = guides;
        }
        InvalidateVisual();
    }

    private Rect Ghost()
    {
        if (_ghostStart.IsEmpty) return _ghostStart;   // drag started before layout existed: no geometry to show/apply
        var dx = _now.X - _start.X; var dy = _now.Y - _start.Y;
        if (_drag == Drag.Move) return new Rect(_ghostStart.X + dx, _ghostStart.Y + dy, _ghostStart.Width, _ghostStart.Height);
        var r = _ghostStart;
        double l = r.Left, t = r.Top, ri = r.Right, b = r.Bottom;
        switch (_handle)
        {
            case 0: l += dx; t += dy; break;
            case 1: t += dy; break;
            case 2: ri += dx; t += dy; break;
            case 3: ri += dx; break;
            case 4: ri += dx; b += dy; break;
            case 5: b += dy; break;
            case 6: l += dx; b += dy; break;
            case 7: l += dx; break;
        }
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _handle % 2 == 0 && r.Height > 0)
        {
            var ratio = r.Width / r.Height;   // keep aspect ratio
            var w = Math.Abs(ri - l); var hgt = w / ratio;
            if (_handle is 0 or 2) t = b - hgt; else b = t + hgt;
        }
        return new Rect(new Point(Math.Min(l, ri), Math.Min(t, b)), new Point(Math.Max(l, ri), Math.Max(t, b)));
    }

    private double NewBandHeight() => Math.Max(0, Math.Round(_bandStartH + Units.Mm((_now.Y - _start.Y) / K), 1));

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var drag = _drag;
        _drag = Drag.None;
        ReleaseMouseCapture();
        _guides = [];
        var moved = Math.Abs(_now.X - _start.X) > 1.5 || Math.Abs(_now.Y - _start.Y) > 1.5;
        switch (drag)
        {
            case Drag.Move when moved && Selection.Count > 0 && _design is not null && _ds.Find(Selection.First()) is { } f
                && _design.BandOffsets.TryGetValue(f.Band.Id, out var off):
            {
                var g = Ghost();
                if (!g.IsEmpty)
                {
                    var left = f.Band.Kind == BandKind.Background ? 0 : Units.Pt(_ds.Layout.Page.Margins.Left);
                    var (sx, sy, _) = _ds.SmartSnap(f.Element.Id, Units.Mm(g.X / K - left), Units.Mm(g.Y / K - off.Top), f.Element.W, f.Element.H);
                    // dropping into another band moves a single element there
                    var target = HitBand(new Point(g.X + 1, g.Y + 1));
                    if (Selection.Count == 1 && target is not null && target.Id != f.Band.Id && _design.BandOffsets.TryGetValue(target.Id, out var to))
                        _ds.MoveToBand(f.Element.Id, target.Id, Units.Mm(g.Y / K - to.Top));
                    else _ds.Move(Selection, sx - f.Element.X, sy - f.Element.Y);
                }
                break;
            }
            case Drag.Resize when moved && Selection.Count == 1 && _design is not null && _ds.Find(Selection.First()) is { } f
                && _design.BandOffsets.TryGetValue(f.Band.Id, out var off):
            {
                var g = Ghost();
                if (!g.IsEmpty)
                {
                    var left = f.Band.Kind == BandKind.Background ? 0 : Units.Pt(_ds.Layout.Page.Margins.Left);
                    _ds.SetBounds(f.Element.Id, Units.Mm(g.X / K - left), Units.Mm(g.Y / K - off.Top), Units.Mm(g.Width / K), f.Element.Kind == ElementKind.Line ? f.Element.H : Units.Mm(g.Height / K));
                }
                break;
            }
            case Drag.Band when _bandDrag is not null:
                _ds.ResizeBand(_bandDrag, NewBandHeight());
                SelectedBand = _bandDrag;
                SelectionChanged?.Invoke();
                break;
            case Drag.Rubber when moved:
            {
                var r = new Rect(ToPage(_start), ToPage(_now));
                foreach (var b in _ds.Layout.Bands) foreach (var el in b.Elements.Where(x => !x.Hidden))
                {
                    var er = ElementRect(b, el);
                    if (!er.IsEmpty && r.Contains(er)) Selection.Add(el.Id);
                }
                SelectionChanged?.Invoke();
                break;
            }
        }
        _bandDrag = null;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ toolbox drop
    protected override void OnDragOver(DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("hh-element") ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        if (e.Data.GetData("hh-element") is not ElementKind kind || _design is null) return;
        var pg = ToPage(e.GetPosition(this));
        var band = HitBand(pg) ?? _ds.Layout.Bands.FirstOrDefault(b => b.Kind == BandKind.Detail) ?? _ds.Layout.Bands.FirstOrDefault();
        if (band is null) return;
        var off = _design.BandOffsets.GetValueOrDefault(band.Id);
        var left = band.Kind == BandKind.Background ? 0 : Units.Pt(_ds.Layout.Page.Margins.Left);
        var el = _ds.Add(band.Id, kind, Math.Max(0, Units.Mm(pg.X / K - left)), Math.Max(0, Units.Mm(pg.Y / K - off.Top)));
        Selection.Clear(); Selection.Add(el.Id); SelectedBand = band.Id;
        SelectionChanged?.Invoke();
        e.Handled = true;
    }

    public void SelectBand(string? bandId) { SelectedBand = bandId; Selection.Clear(); SelectionChanged?.Invoke(); InvalidateVisual(); }

    public void Select(IEnumerable<string> ids)
    {
        Selection.Clear();
        foreach (var id in ids) Selection.Add(id);
        SelectedBand = Selection.Count > 0 ? _ds.Find(Selection.First())?.Band.Id : SelectedBand;
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Scroll target (DIPs inside the surface) for an element.</summary>
    public Rect Bounds(string id) => _ds.Find(id) is { } f ? ElementRect(f.Band, f.Element) is { IsEmpty: false } r ? new Rect(r.X + Ruler, r.Y + Ruler, r.Width, r.Height) : Rect.Empty : Rect.Empty;
}
