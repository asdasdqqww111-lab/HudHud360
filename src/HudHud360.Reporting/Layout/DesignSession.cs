using HudHud360.Core.Common;
using HudHud360.Domain.Layouts;

namespace HudHud360.Reporting.Layout;

public enum AlignKind { Left, Right, Top, Bottom, CenterH, CenterV }
public enum ZOrder { Front, Back, Forward, Backward }

/// <summary>
/// Editing operations of the visual designer, independent of WPF (testable): snapshot undo/redo, move/resize with grid and smart guides,
/// align/distribute/same size, group, z-order, lock/hide, duplicate/copy/paste/delete, format painter, bands.
/// Every operation changes the one shared layout model, which the preview/PDF/print use unchanged.
/// </summary>
public sealed class DesignSession
{
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private const int MaxUndo = 200;
    public ReportDesignDoc Doc { get; private set; }
    public ReportLayout Layout => Doc.Layout;
    public bool Dirty { get; private set; }
    public double GridMm { get; set; } = 1;
    public bool SnapToGrid { get; set; } = true;
    public event Action? Changed;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? LastLabel { get; private set; }

    public DesignSession(ReportDesignDoc doc) => Doc = doc;

    public void Execute(string label, Action<ReportLayout> change)
    {
        var before = Json.Serialize(Layout, indented: false);
        change(Layout);
        if (Json.Serialize(Layout, indented: false) == before) return;
        _undo.Push(before);
        if (_undo.Count > MaxUndo) { var keep = _undo.Take(MaxUndo).Reverse().ToList(); _undo.Clear(); foreach (var k in keep) _undo.Push(k); }
        _redo.Clear();
        Dirty = true; LastLabel = label;
        Changed?.Invoke();
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        _redo.Push(Json.Serialize(Layout, indented: false));
        Doc.Layout = Json.Deserialize<ReportLayout>(_undo.Pop());
        Dirty = true; Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        _undo.Push(Json.Serialize(Layout, indented: false));
        Doc.Layout = Json.Deserialize<ReportLayout>(_redo.Pop());
        Dirty = true; Changed?.Invoke();
        return true;
    }

    public void MarkSaved(ReportDesignDoc saved) { Doc = saved; Dirty = false; }

    /// <summary>Replaces the edited document (e.g. after a version restore) and clears the undo history.</summary>
    public void Reset(ReportDesignDoc doc) { Doc = doc; Dirty = false; _undo.Clear(); _redo.Clear(); LastLabel = null; Changed?.Invoke(); }

    // ------------------------------------------------------------------ lookup
    public (LayoutBand Band, LayoutElement Element)? Find(string id)
    {
        foreach (var b in Layout.Bands) foreach (var e in b.Elements) if (e.Id == id) return (b, e);
        return null;
    }

    private List<LayoutElement> Els(IEnumerable<string> ids, bool includeLocked = false)
    {
        var set = ids.ToHashSet();
        // grouped elements always travel together
        var groups = Layout.AllElements.Where(e => set.Contains(e.Id) && e.GroupId is not null).Select(e => e.GroupId).ToHashSet();
        return Layout.AllElements.Where(e => (set.Contains(e.Id) || e.GroupId is not null && groups.Contains(e.GroupId)) && (includeLocked || !e.Locked)).ToList();
    }

    private double Snap(double v) => SnapToGrid && GridMm > 0 ? Math.Round(Math.Round(v / GridMm, MidpointRounding.AwayFromZero) * GridMm, 2) : Math.Round(v, 2);

    // ------------------------------------------------------------------ elements
    public LayoutElement Add(string bandId, ElementKind kind, double x, double y)
    {
        var e = Defaults(kind);
        e.X = Snap(Math.Max(0, x)); e.Y = Snap(Math.Max(0, y));
        Execute("إضافة عنصر", l =>
        {
            var b = l.Band(bandId) ?? throw new HudHudException(ErrorCategory.NotFound, "الشريط غير موجود.");
            e.Z = b.Elements.Count == 0 ? 0 : b.Elements.Max(x => x.Z) + 1;
            b.Elements.Add(e);
            if (e.Y + e.H > b.HeightMm) b.HeightMm = Math.Ceiling(e.Y + e.H + 1);
        });
        return e;
    }

    public static LayoutElement Defaults(ElementKind kind) => kind switch
    {
        ElementKind.Text => new LayoutElement { Kind = kind, Name = "نص", Text = "نص جديد", W = 50, H = 7 },
        ElementKind.Field => new LayoutElement { Kind = kind, Name = "حقل", W = 45, H = 7 },
        ElementKind.Table => new LayoutElement { Kind = kind, Name = "جدول", W = 180, H = 20, Table = new TableSpec() },
        ElementKind.Image => new LayoutElement { Kind = kind, Name = "صورة", W = 30, H = 25 },
        ElementKind.Logo => new LayoutElement { Kind = kind, Name = "الشعار", W = 22, H = 18, Resource = "logo" },
        ElementKind.Rectangle => new LayoutElement { Kind = kind, Name = "مستطيل", W = 40, H = 20, Style = new ElementStyle { Border = BorderStyle.Solid, BorderWidth = 0.4 } },
        ElementKind.Ellipse => new LayoutElement { Kind = kind, Name = "شكل بيضاوي", W = 25, H = 25, Style = new ElementStyle { Border = BorderStyle.Solid, BorderWidth = 0.4 } },
        ElementKind.Frame => new LayoutElement { Kind = kind, Name = "إطار", W = 80, H = 30, Style = new ElementStyle { BorderWidth = 0.4, Radius = 1.5 } },
        ElementKind.Line => new LayoutElement { Kind = kind, Name = "خط", W = 80, H = 0, Style = new ElementStyle { BorderWidth = 0.4 } },
        ElementKind.Icon => new LayoutElement { Kind = kind, Name = "رمز", Text = "★", W = 8, H = 8, Style = new ElementStyle { FontSize = 16, Align = HAlign.Center, FontFamily = "Noto Sans" } },
        ElementKind.Chart => new LayoutElement { Kind = kind, Name = "مخطط", W = 120, H = 60, Chart = new ChartSpec() },
        ElementKind.Signature => new LayoutElement { Kind = kind, Name = "توقيع", W = 55, H = 28, Signature = new SignatureSpec() },
        ElementKind.Stamp => new LayoutElement { Kind = kind, Name = "الختم", W = 35, H = 30, Text = "موضع الختم" },
        ElementKind.Checkbox => new LayoutElement { Kind = kind, Name = "مربع اختيار", Text = "بند", W = 40, H = 6 },
        ElementKind.Barcode => new LayoutElement { Kind = kind, Name = "باركود", W = 50, H = 14 },
        ElementKind.QrCode => new LayoutElement { Kind = kind, Name = "رمز QR", W = 22, H = 22 },
        ElementKind.PageNumber => new LayoutElement { Kind = kind, Name = "رقم الصفحة", W = 50, H = 6, Style = new ElementStyle { Align = HAlign.Center, FontSize = 8 } },
        _ => new LayoutElement { Kind = kind, W = 40, H = 8 }
    };

    /// <summary>Moves the selection; the first element snaps to the grid and the others keep their exact relative offsets.</summary>
    public void Move(IEnumerable<string> ids, double dx, double dy) => Execute("تحريك", _ =>
    {
        var els = Els(ids);
        if (els.Count == 0) return;
        var lead = els[0];
        var sdx = Snap(lead.X + dx) - lead.X;
        var sdy = Snap(lead.Y + dy) - lead.Y;
        foreach (var e in els) { e.X = Math.Round(e.X + sdx, 2); e.Y = Math.Round(e.Y + sdy, 2); }
    });

    public void SetBounds(string id, double x, double y, double w, double h) => Execute("تغيير الموضع/الحجم", _ =>
    {
        if (Find(id) is not { } f || f.Element.Locked) return;
        var e = f.Element;
        e.X = Snap(x); e.Y = Snap(y);
        e.W = Math.Max(e.Kind == ElementKind.Line ? 0 : 1, Snap(w));
        e.H = Math.Max(e.Kind == ElementKind.Line ? 0 : 1, Snap(h));
        if (f.Band.CanGrow && e.Y + e.H > f.Band.HeightMm && e.Kind != ElementKind.Line) f.Band.HeightMm = Math.Ceiling(e.Y + e.H);
    });

    public void Rotate(string id, double degrees) => Execute("تدوير", _ => { if (Find(id) is { } f && !f.Element.Locked) f.Element.Rotation = ((degrees % 360) + 360) % 360; });

    public void Align(IEnumerable<string> ids, AlignKind k) => Execute("محاذاة", _ =>
    {
        var els = Els(ids);
        if (els.Count < 2) return;
        var minX = els.Min(e => e.X); var maxR = els.Max(e => e.X + e.W); var minY = els.Min(e => e.Y); var maxB = els.Max(e => e.Y + e.H);
        foreach (var e in els)
            switch (k)
            {
                case AlignKind.Left: e.X = minX; break;
                case AlignKind.Right: e.X = maxR - e.W; break;
                case AlignKind.Top: e.Y = minY; break;
                case AlignKind.Bottom: e.Y = maxB - e.H; break;
                case AlignKind.CenterH: e.X = Math.Round((minX + maxR) / 2 - e.W / 2, 2); break;
                case AlignKind.CenterV: e.Y = Math.Round((minY + maxB) / 2 - e.H / 2, 2); break;
            }
    });

    public void Distribute(IEnumerable<string> ids, bool horizontal) => Execute("توزيع", _ =>
    {
        var els = Els(ids).OrderBy(e => horizontal ? e.X : e.Y).ToList();
        if (els.Count < 3) return;
        var start = horizontal ? els[0].X : els[0].Y;
        var end = horizontal ? els[^1].X + els[^1].W : els[^1].Y + els[^1].H;
        var size = els.Sum(e => horizontal ? e.W : e.H);
        var gap = (end - start - size) / (els.Count - 1);
        var pos = start;
        foreach (var e in els)
        {
            if (horizontal) { e.X = Math.Round(pos, 2); pos += e.W + gap; }
            else { e.Y = Math.Round(pos, 2); pos += e.H + gap; }
        }
    });

    public void SameSize(IEnumerable<string> ids, bool width, bool height) => Execute("توحيد الحجم", _ =>
    {
        var els = Els(ids);
        if (els.Count < 2) return;
        foreach (var e in els.Skip(1)) { if (width) e.W = els[0].W; if (height) e.H = els[0].H; }
    });

    public void Group(IEnumerable<string> ids) => Execute("تجميع", _ =>
    {
        var els = Els(ids);
        if (els.Count < 2) return;
        var g = Domain.Ids.New();
        foreach (var e in els) e.GroupId = g;
    });

    public void Ungroup(IEnumerable<string> ids) => Execute("فك التجميع", _ => { foreach (var e in Els(ids, true)) e.GroupId = null; });

    public void Order(IEnumerable<string> ids, ZOrder z) => Execute("ترتيب الطبقات", l =>
    {
        foreach (var e in Els(ids, true))
        {
            var band = Find(e.Id)!.Value.Band;
            var others = band.Elements.Where(x => x != e).ToList();
            e.Z = z switch
            {
                ZOrder.Front => others.Count == 0 ? 0 : others.Max(x => x.Z) + 1,
                ZOrder.Back => others.Count == 0 ? 0 : others.Min(x => x.Z) - 1,
                ZOrder.Forward => e.Z + 1,
                _ => e.Z - 1
            };
            // normalise
            var i = 0;
            foreach (var x in band.Elements.OrderBy(x => x.Z)) x.Z = i++;
        }
    });

    public void SetLocked(IEnumerable<string> ids, bool locked) => Execute(locked ? "قفل" : "فك القفل", _ => { foreach (var e in Els(ids, true)) e.Locked = locked; });
    public void SetHidden(IEnumerable<string> ids, bool hidden) => Execute(hidden ? "إخفاء" : "إظهار", _ => { foreach (var e in Els(ids, true)) e.Hidden = hidden; });

    public List<LayoutElement> Duplicate(IEnumerable<string> ids)
    {
        var copies = new List<LayoutElement>();
        Execute("تكرار", _ =>
        {
            var map = new Dictionary<string, string>();
            foreach (var e in Els(ids, true))
            {
                var band = Find(e.Id)!.Value.Band;
                var c = e.Clone();
                c.X += 3; c.Y += 3; c.Locked = false; c.Name = e.Name + " (نسخة)";
                if (e.GroupId is not null) { if (!map.TryGetValue(e.GroupId, out var ng)) map[e.GroupId] = ng = Domain.Ids.New(); c.GroupId = ng; }
                c.Z = band.Elements.Max(x => x.Z) + 1;
                band.Elements.Add(c); copies.Add(c);
            }
        });
        return copies;
    }

    public void Delete(IEnumerable<string> ids) => Execute("حذف", l =>
    {
        var set = Els(ids).Select(e => e.Id).ToHashSet();
        foreach (var b in l.Bands) b.Elements.RemoveAll(e => set.Contains(e.Id));
    });

    public string Copy(IEnumerable<string> ids) => Json.Serialize(Els(ids, true), indented: false);

    public List<LayoutElement> Paste(string clipboard, string bandId)
    {
        List<LayoutElement> items;
        try { items = Json.Deserialize<List<LayoutElement>>(clipboard); }
        catch (Exception ex) when (ex is HudHudException or global::System.Text.Json.JsonException) { return []; }
        var pasted = new List<LayoutElement>();
        Execute("لصق", l =>
        {
            var b = l.Band(bandId) ?? l.Bands.FirstOrDefault();
            if (b is null) return;
            var map = new Dictionary<string, string>();
            foreach (var e in items)
            {
                var c = e.Clone();
                c.X += 3; c.Y = Math.Min(c.Y + 3, Math.Max(0, b.HeightMm - c.H)); c.Locked = false;
                if (e.GroupId is not null) { if (!map.TryGetValue(e.GroupId, out var ng)) map[e.GroupId] = ng = Domain.Ids.New(); c.GroupId = ng; }
                b.Elements.Add(c); pasted.Add(c);
            }
        });
        return pasted;
    }

    public void FormatPainter(string sourceId, IEnumerable<string> targets) => Execute("نسخ التنسيق", _ =>
    {
        if (Find(sourceId) is not { } src) return;
        foreach (var e in Els(targets).Where(e => e.Id != sourceId)) e.Style = src.Element.Style.Clone();
    });

    public void Update(string id, string label, Action<LayoutElement> change) => Execute(label, _ => { if (Find(id) is { } f) change(f.Element); });

    public void MoveToBand(string id, string bandId, double y) => Execute("نقل إلى شريط", l =>
    {
        if (Find(id) is not { } f || l.Band(bandId) is not { } target || f.Band == target) return;
        f.Band.Elements.Remove(f.Element);
        f.Element.Y = Snap(Math.Clamp(y, 0, Math.Max(0, target.HeightMm - f.Element.H)));
        target.Elements.Add(f.Element);
    });

    // ------------------------------------------------------------------ bands
    public LayoutBand AddBand(BandKind kind, int groupLevel = 0)
    {
        var b = new LayoutBand
        {
            Kind = kind, GroupLevel = groupLevel, HeightMm = kind is BandKind.PageHeader or BandKind.PageFooter ? 15 : 20,
            Name = kind switch
            {
                BandKind.PageHeader => "رأس الصفحة", BandKind.PageFooter => "تذييل الصفحة", BandKind.ReportHeader => "رأس التقرير", BandKind.ReportFooter => "تذييل التقرير",
                BandKind.GroupHeader => $"رأس المجموعة {groupLevel + 1}", BandKind.GroupFooter => $"تذييل المجموعة {groupLevel + 1}", BandKind.Detail => "التفاصيل",
                BandKind.Background => "الخلفية", _ => "قسم مخصص"
            }
        };
        Execute("إضافة شريط", l =>
        {
            // natural position: page header first, page footer last, others before the footers
            var idx = kind switch
            {
                BandKind.PageHeader or BandKind.Background => 0,
                BandKind.PageFooter => l.Bands.Count,
                BandKind.ReportFooter => l.Bands.FindLastIndex(x => x.Kind != BandKind.PageFooter) + 1,
                _ => Math.Max(0, l.Bands.FindIndex(x => x.Kind is BandKind.ReportFooter or BandKind.PageFooter) is var i && i < 0 ? l.Bands.Count : i)
            };
            l.Bands.Insert(Math.Clamp(idx, 0, l.Bands.Count), b);
        });
        return b;
    }

    public void MoveBand(string bandId, int delta) => Execute("ترتيب الأشرطة", l =>
    {
        var i = l.Bands.FindIndex(b => b.Id == bandId);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= l.Bands.Count) return;
        (l.Bands[i], l.Bands[j]) = (l.Bands[j], l.Bands[i]);
    });

    public void RemoveBand(string bandId) => Execute("حذف شريط", l => l.Bands.RemoveAll(b => b.Id == bandId));

    public void ResizeBand(string bandId, double heightMm) => Execute("ارتفاع الشريط", l =>
    {
        if (l.Band(bandId) is { } b) b.HeightMm = Math.Clamp(Math.Round(heightMm, 1), 0, 2000);
    });

    public void UpdateBand(string bandId, string label, Action<LayoutBand> change) => Execute(label, l => { if (l.Band(bandId) is { } b) change(b); });

    // ------------------------------------------------------------------ smart guides
    public readonly record struct Guide(bool Vertical, double Position);

    /// <summary>
    /// Snaps a moving rectangle to the edges/centres of other elements in the same band and to the band edges (tolerance in mm).
    /// Returns the snapped position and the guide lines to draw.
    /// </summary>
    public (double X, double Y, List<Guide> Guides) SmartSnap(string movingId, double x, double y, double w, double h, double tolerance = 1.5)
    {
        var guides = new List<Guide>();
        if (Find(movingId) is not { } f) return (x, y, guides);
        var body = ReportTemplates.BodyWidth(Layout);
        var xs = new List<double> { 0, body / 2, body };
        var ys = new List<double> { 0, f.Band.HeightMm / 2, f.Band.HeightMm };
        foreach (var o in f.Band.Elements.Where(e => e.Id != movingId && !e.Hidden && (f.Element.GroupId is null || e.GroupId != f.Element.GroupId)))
        {
            xs.AddRange([o.X, o.X + o.W / 2, o.X + o.W]);
            ys.AddRange([o.Y, o.Y + o.H / 2, o.Y + o.H]);
        }
        double Best(double v, double size, List<double> targets, bool vertical, out bool hit)
        {
            hit = false;
            var bestDelta = double.MaxValue; var best = v; double line = 0;
            foreach (var t in targets)
                foreach (var (edge, off) in new[] { (v, 0.0), (v + size / 2, size / 2), (v + size, size) })
                {
                    var d = Math.Abs(edge - t);
                    if (d <= tolerance && d < bestDelta) { bestDelta = d; best = t - off; line = t; hit = true; }
                }
            if (hit) guides.Add(new Guide(vertical, line));
            return best;
        }
        var nx = Best(x, w, xs, true, out var hx);
        var ny = Best(y, h, ys, false, out var hy);
        return (hx ? Math.Round(nx, 2) : Snap(x), hy ? Math.Round(ny, 2) : Snap(y), guides);
    }
}
