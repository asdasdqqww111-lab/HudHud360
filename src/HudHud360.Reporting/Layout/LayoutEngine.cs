using System.Globalization;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;

namespace HudHud360.Reporting.Layout;

/// <summary>Source of images for a layout (stored resources, the system logo, image fields).</summary>
public interface IImageResolver
{
    byte[]? Resource(string id);
    byte[]? Logo();
}

public sealed class NoImages : IImageResolver
{
    public static readonly NoImages Instance = new();
    public byte[]? Resource(string id) => null;
    public byte[]? Logo() => null;
}

/// <summary>
/// Pure layout + pagination engine: turns a <see cref="ReportLayout"/> and streamed rows into positioned page primitives.
/// The same result feeds the PDF, the preview images, the designer canvas and Windows printing (preview = output).
/// Guarantees: rows are never split (unless taller than a page), table headers repeat on continuation pages,
/// group headers stay with their first record, no trailing blank pages, totals and "page X of Y" are resolved after pagination.
/// </summary>
public sealed class LayoutEngine
{
    private const float Eps = 0.01f;
    private readonly ReportLayout L;
    private readonly ITextMeasurer M;
    private readonly RunContext Run;
    private readonly LayoutDataSource? Data;
    private readonly IImageResolver Images;
    private readonly CancellationToken Ct;
    private readonly Action<ReportProgress>? Progress;
    private readonly LayoutResult R;
    private readonly Aggregates _report = new();
    private readonly List<string> _numericPaths = [];
    private readonly List<string> _distinctPaths = [];
    private readonly Dictionary<string, List<(string Label, decimal V1, decimal? V2)>> _chartData = [];
    private readonly List<(string Key, Aggregates Agg)> _summary = [];
    private readonly Dictionary<string, byte[]?> _imageCache = [];
    private long _rows;
    private long _preRows;
    public int MaxPages { get; init; } = 20_000;

    public LayoutEngine(ReportLayout layout, ITextMeasurer measurer, RunContext run, LayoutDataSource? data = null, IImageResolver? images = null,
        CancellationToken ct = default, Action<ReportProgress>? progress = null)
    {
        L = layout; M = measurer; Run = run; Data = data; Images = images ?? NoImages.Instance; Ct = ct; Progress = progress;
        R = new LayoutResult { Run = run };
        if (Data is not null)
        {
            foreach (var c in Data.Columns.Where(c => c.Allowed && (c.Numeric || c.Field is not null && Domain.Data.FieldTypeInfo.IsNumeric(c.Field.Type)))) _numericPaths.Add(c.Path);
            foreach (var e in L.AllElements)
            {
                foreach (var t in Tokens.Parse(e.Text)) if (t.Name == "countd" && t.Arg is not null) _distinctPaths.Add(t.Arg);
                if (e.Table is { } ts) foreach (var c in ts.Columns.Where(c => c.Aggregate == AggregateKind.CountDistinct)) _distinctPaths.Add(c.Path);
            }
            foreach (var n in Data.Notes.Distinct()) R.Warn(WarningKind.HiddenField, n);
        }
    }

    // ===================================================================== geometry
    private readonly record struct Geo(float W, float H, float Left, float Top, float Right, float Bottom, float BodyTop, float BodyBottom, PageOrientation O,
        List<LayoutBand> Headers, List<LayoutBand> Footers);

    private static bool InScope(PageScope s, int i, bool last) => s switch
    {
        PageScope.First => i == 0, PageScope.NotFirst => i != 0, PageScope.Last => last, PageScope.NotLast => !last,
        PageScope.Odd => (i + 1) % 2 == 1, PageScope.Even => (i + 1) % 2 == 0, _ => true
    };

    private Geo Geometry(int i, bool last)
    {
        var p = L.Page;
        var variant = last && p.Last is not null ? p.Last : i == 0 ? p.First : null;
        var o = variant?.Orientation ?? p.Orientation;
        var m = variant?.Margins ?? p.Margins;
        var (wmm, hmm) = Units.PageMm(p, o);
        double left = m.Left, right = m.Right;
        if (p.Mirror && (i + 1) % 2 == 0) (left, right) = (right, left);
        var w = Units.Pt(wmm); var h = Units.Pt(hmm);
        var top = Units.Pt(m.Top); var bottom = h - Units.Pt(m.Bottom);
        var headers = L.Bands.Where(b => b.Visible && b.Kind == BandKind.PageHeader && InScope(b.Pages, i, last)).ToList();
        var footers = L.Bands.Where(b => b.Visible && b.Kind == BandKind.PageFooter && InScope(b.Pages, i, last)).ToList();
        var bodyTop = top + headers.Sum(b => Units.Pt(b.HeightMm));
        var bodyBottom = bottom - footers.Sum(b => Units.Pt(b.HeightMm));
        if (bodyBottom - bodyTop < 20) { bodyBottom = bodyTop + 20; R.Warn(WarningKind.OutOfArea, "رأس الصفحة وتذييلها أطول من مساحة الصفحة: قلّل ارتفاعهما أو الهوامش.", i + 1); }
        return new Geo(w, h, Units.Pt(left), top, w - Units.Pt(right), bottom, bodyTop, bodyBottom, o, headers, footers);
    }

    private float Cap(int i, bool last) { var g = Geometry(i, last); return g.BodyBottom - g.BodyTop; }

    // ===================================================================== styles & tokens
    internal TextStyleR Style(ElementStyle st, float? size = null, bool? bold = null, string? color = null, HAlign? align = null)
    {
        var rtl = st.Direction switch { TextDirection.RightToLeft => true, TextDirection.LeftToRight => false, _ => L.Formats.Direction != TextDirection.LeftToRight };
        return new TextStyleR(ReportFonts.Chain(st.FontFamily ?? L.Theme.FontFamily), (float)Math.Clamp(size ?? st.FontSize ?? L.Theme.FontSize, 3, 200), bold ?? st.Bold, st.Italic,
            st.Underline, st.Strike, ColorUtil.WithOpacity(ColorUtil.Hex(color ?? st.Color, ColorUtil.Hex(L.Theme.Text, "#1E1F22")), st.Opacity), align ?? st.Align, rtl,
            (float)Math.Clamp(st.LineHeight, 0.8, 3), (float)Math.Clamp(st.LetterSpacing, -0.2, 1), Math.Max(0, st.MaxLines), st.Wrap);
    }

    private TextStyleR Simple(float size, bool bold, string color, HAlign align) => Style(new ElementStyle { Align = align }, size, bold, color);

    private sealed class Ctx
    {
        public LayoutRow? Row;
        public Aggregates? Group;
        public string? GroupKey;
        public bool Design;
    }

    private string? Lookup(Tokens.Token t, Ctx c, bool final, int page = 0, int pages = 0)
    {
        var f = L.Formats;
        switch (t.Name)
        {
            case "print.date": return SafeFormat.Date(Run.PrintedAt, t.Format, f);
            case "print.time": return t.Format is not null && SafeFormat.IsDate(t.Format) ? SafeFormat.Date(Run.PrintedAt, t.Format, f) : SafeFormat.Time(Run.PrintedAt, f);
            case "print.datetime": return SafeFormat.Date(Run.PrintedAt, t.Format, f) + (t.Format is null ? " " + SafeFormat.Time(Run.PrintedAt, f) : "");
            case "today": return SafeFormat.Date(DateTime.Today, t.Format, f);
            case "data.date": return Run.DataAt is { } dd ? SafeFormat.Date(dd, t.Format, f) : c.Design ? "[تاريخ البيانات]" : "—";
            case "data.datetime": return Run.DataAt is { } ddt ? SafeFormat.Date(ddt, t.Format, f) + " " + SafeFormat.Time(ddt, f) : c.Design ? "[تاريخ البيانات]" : "—";
            case "created.date": return Run.DesignCreatedAt is { } cd ? SafeFormat.Date(cd.ToLocalTime(), t.Format, f) : "—";
            case "updated.date": return Run.DesignUpdatedAt is { } ud ? SafeFormat.Date(ud.ToLocalTime(), t.Format, f) : "—";
            case "user": return Run.UserName;
            case "user.full": return string.IsNullOrWhiteSpace(Run.UserFullName) ? Run.UserName : Run.UserFullName;
            case "org": return Run.Organization;
            case "system": return Run.SystemName;
            case "branch": return Run.Branch;
            case "report.title": return string.IsNullOrWhiteSpace(L.Title) ? Run.ReportTitle : L.Title;
            case "report.subtitle": return L.Subtitle ?? Run.ReportSubtitle ?? "";
            case "report.name": return Run.DesignName;
            case "filter": return Run.FilterDescription ?? "";
            case "approval.status": return L.Approval.Status ?? Run.ApprovalStatus ?? "";
            case "period.start": return Data?.PeriodStart ?? "";
            case "period.end": return Data?.PeriodEnd ?? "";
            case "param": return t.Arg is null ? "" : Run.Parameters.GetValueOrDefault(t.Arg) ?? "";
            case "row.number": return c.Row?.Number.ToString(CultureInfo.InvariantCulture) ?? (c.Design ? "1" : "");
            case "page":
            case "pages":
            case "page.label":
                if (c.Design) return t.Name == "page.label" ? SafeFormat.PageLabel(1, 1, L.Pagination) : "1";
                if (!final) return null;
                var shown = L.Pagination.StartNumber + page;
                var total = L.Pagination.StartNumber + pages - 1;
                if (t.Name == "page.label") return L.Pagination.HideOnFirstPage && page == 0 ? "" : SafeFormat.PageLabel(shown, total, L.Pagination);
                return (t.Name == "page" ? shown : total).ToString(CultureInfo.InvariantCulture);
            case "group.key": return c.GroupKey ?? (c.Design ? "[قيمة المجموعة]" : "");
            case "field":
            case "f":
            {
                if (t.Arg is null) return "";
                if (c.Design) return "[" + (Data?.Column(t.Arg)?.Header ?? t.Arg) + "]";
                if (Data is null || c.Row is null) return "";
                var i = Data.IndexOf(t.Arg);
                if (i < 0 || !Data.Columns[i].Allowed) return "";
                return t.Format is null ? c.Row.Text[i] : SafeFormat.Value(c.Row.Raw[i], Data.Columns[i].Field, t.Format, Run);
            }
            case "group.count":
            case "count":
            case "countd":
            case "sum":
            case "avg":
            case "min":
            case "max":
            {
                var kind = t.Name == "group.count" ? AggregateKind.Count : Tokens.AggregateOf(t.Name);
                if (c.Design) return "[" + SafeFormat.AggregateLabel(kind, false) + (t.Arg is null ? "" : " " + t.Arg) + "]";
                var agg = t.Name == "group.count" ? c.Group : (c.Group ?? _report);
                if (agg is null) return "";
                if (!agg.Complete) return null;
                var path = t.Name == "count" && t.Arg is null ? null : t.Arg;
                return SafeFormat.Aggregate(agg.Get(kind, path), kind, path is null ? null : Data?.Column(path)?.Field, t.Format, Run);
            }
            default:
                R.Warn(WarningKind.Format, $"رمز غير معروف: {t}");
                return "«?" + t.Name + "»";
        }
    }

    /// <summary>Resolves what is known now; returns deferred info for the rest.</summary>
    private string Resolve(string template, Ctx c, out DeferredText? deferred)
    {
        var s = Tokens.Replace(template, t => Lookup(t, c, final: false), out var has);
        deferred = has ? new DeferredText(s, c.Group, _report, (_, p) => Data?.Column(p)?.Field) : null;
        return has ? Tokens.Unescape(Tokens.Replace(s, t => Tokens.IsPageToken(t.Name) ? "88" : "8,888.88", out _)) : Tokens.Unescape(s);
    }

    private string Final(DeferredText d, int page, int pages)
    {
        var c = new Ctx { Group = d.Group };
        return Tokens.Unescape(Tokens.Replace(d.Template, t => Lookup(t, c, final: true, page, pages) ?? "", out _));
    }

    private bool Condition(ConditionNode? n, Ctx c)
    {
        if (n is null || n.IsEmptyGroup || c.Design) return true;
        if (Data is not null && !Data.ConditionAllowed(n)) { R.Warn(WarningKind.HiddenField, "شرط يعتمد على حقل محجوب عنك أُهمل."); return true; }
        try { return ConditionEvaluator.Evaluate(n, Data?.Scope(c.Row) ?? new DictionaryScope()); }
        catch (Exception ex) when (ex is HudHudException or FormatException or InvalidOperationException or ArgumentException)
        { R.Warn(WarningKind.Format, "شرط عرض غير صالح أُهمل: " + ex.Message); return true; }
    }

    // ===================================================================== element emission
    private sealed class Block
    {
        public float Height;
        public List<Prim> Items = [];
        public bool KeepWithNext;
        public bool BreakBefore;
        public IReadOnlyList<Block>? Repeat;
        public bool IsDataRow;
        public bool IsRepeatCopy;
    }

    private TextPrim TextBox(LayoutElement e, string text, DeferredText? d, float x, float y, float w, float h, TextStyleR st, ElementStyle es, string? bg = null)
    {
        var pad = Units.Pt(es.Padding);
        var innerW = Math.Max(1, w - 2 * pad);
        var th = M.Height(text, st, innerW);
        var p = new TextPrim
        {
            X = x, Y = y, W = w, H = h, Text = text, Style = st, Padding = pad, VAlign = es.VAlign, TextHeight = th, Deferred = d, Rotation = (float)e.Rotation,
            Background = bg ?? (ColorUtil.IsValid(es.Background) ? ColorUtil.WithOpacity(es.Background!, es.Opacity) : null),
            Border = es.Border, BorderWidth = es.Border == BorderStyle.None ? 0 : Units.Pt(es.BorderWidth), BorderColor = ColorUtil.Hex(es.BorderColor, "#1E1F22"),
            Radius = Units.Pt(es.Radius), ElementId = e.Id, Scope = e.Pages
        };
        if (e.CanGrow && th + 2 * pad > h) p.H = th + 2 * pad;
        else if (th > h - 2 * pad + 0.5f) { p.Overflow = true; R.Warn(WarningKind.Overflow, $"النص في «{e}» أكبر من مساحته وسيُصغَّر ليظهر كاملاً. فعّل «يتمدد» أو كبّر العنصر.", null, e.Id); }
        return p;
    }

    private byte[]? Image(string? resource)
    {
        if (string.IsNullOrWhiteSpace(resource)) return null;
        if (_imageCache.TryGetValue(resource, out var b)) return b;
        b = resource == "logo" ? Images.Logo() : Images.Resource(resource);
        _imageCache[resource] = b;
        return b;
    }

    /// <summary>Emits band elements (except tables) relative to the band's top-left. Returns the band height after growth.</summary>
    private (List<Prim> Items, float Height) EmitBand(LayoutBand band, Ctx c, IEnumerable<LayoutElement>? only = null, float yShift = 0)
    {
        var items = new List<Prim>();
        var els = (only ?? band.Elements).Where(e => !e.Hidden && e.Kind != ElementKind.Table).OrderBy(e => e.Z).ToList();
        var growth = new List<(float Bottom, float Delta)>();
        var bandH = Units.Pt(band.HeightMm) - yShift;
        foreach (var e in els.OrderBy(e => e.Y))
        {
            if (!Condition(e.VisibleWhen, c)) continue;
            var x = Units.Pt(e.X); var y = Units.Pt(e.Y) - yShift; var w = Units.Pt(e.W); var h = Units.Pt(e.H);
            var shift = growth.Where(g => g.Bottom <= y + Eps).Select(g => g.Delta).DefaultIfEmpty(0).Max();
            y += shift;
            var before = items.Count;
            EmitElement(e, c, x, y, w, h, items);
            var grownBottom = items.Skip(before).Select(p => p.Y + p.H).DefaultIfEmpty(y + h).Max();
            if (grownBottom > y + h + Eps) growth.Add((Units.Pt(e.Y) - yShift + h, grownBottom - (y + h) + shift));
            else if (shift > 0) growth.Add((Units.Pt(e.Y) - yShift + h, shift));
        }
        var height = Math.Max(bandH, items.Select(p => p.Y + p.H).DefaultIfEmpty(0).Max());
        if (!band.CanGrow) height = Math.Max(bandH, 0);
        return (items, height);
    }

    private void EmitElement(LayoutElement e, Ctx c, float x, float y, float w, float h, List<Prim> items)
    {
        var es = e.Style;
        string? color = null, bg = null; bool? bold = null;
        foreach (var rule in e.Rules)
        {
            if (rule.When is null || !Condition(rule.When, c) || c.Design) continue;
            if (rule.Hide) return;
            color = rule.Color ?? color; bg = rule.Background ?? bg; bold = rule.Bold ?? bold;
        }
        var st = Style(es, bold: bold, color: color);
        var bgc = ColorUtil.IsValid(bg) ? bg : null;
        switch (e.Kind)
        {
            case ElementKind.Text:
            case ElementKind.Field:
            case ElementKind.PageNumber:
            case ElementKind.Icon:
            {
                var template = !string.IsNullOrEmpty(e.Text) ? e.Text! : e.Kind switch
                {
                    ElementKind.Field => "{field:" + e.Binding + (e.Format is { Length: > 0 } ? "|" + e.Format : "") + "}",
                    ElementKind.PageNumber => "{page.label}",
                    _ => ""
                };
                var text = Resolve(template, c, out var d);
                items.Add(TextBox(e, text, d, x, y, w, h, st, es, bgc));
                break;
            }
            case ElementKind.Checkbox:
            {
                var on = false;
                if (!c.Design && Data is not null && c.Row is not null && e.Binding is { } bnd && Data.IndexOf(bnd) is var bi and >= 0 && Data.Columns[bi].Allowed) on = Values.Truthy(c.Row.Raw[bi]);
                var box = Math.Min(h, Units.Pt(4.5));
                var bx = st.Rtl ? x + w - box : x;
                var by = y + (h - box) / 2;
                items.Add(new BoxPrim { X = bx, Y = by, W = box, H = box, Stroke = st.Color, StrokeWidth = 0.8f, ElementId = e.Id, Scope = e.Pages });
                if (on)
                {
                    items.Add(new LinePrim { X = bx + box * 0.2f, Y = by + box * 0.55f, W = box * 0.2f, H = box * 0.25f, Stroke = st.Color, StrokeWidth = 1.2f, ElementId = e.Id, Scope = e.Pages });
                    items.Add(new LinePrim { X = bx + box * 0.4f, Y = by + box * 0.8f, W = box * 0.42f, H = -box * 0.6f, Stroke = st.Color, StrokeWidth = 1.2f, ElementId = e.Id, Scope = e.Pages });
                }
                if (!string.IsNullOrEmpty(e.Text))
                {
                    var label = Resolve(e.Text!, c, out var d);
                    items.Add(TextBox(e, label, d, st.Rtl ? x : x + box + 3, y, w - box - 3, h, st, es));
                }
                break;
            }
            case ElementKind.Image:
            case ElementKind.Logo:
            {
                byte[]? data = null;
                if (e.Kind == ElementKind.Logo) data = Image(string.IsNullOrWhiteSpace(e.Resource) ? L.Theme.LogoResourceId ?? "logo" : e.Resource);
                else if (!string.IsNullOrWhiteSpace(e.Resource)) data = Image(e.Resource);
                else if (!c.Design && Data is not null && c.Row is not null && e.Binding is { } ib && Data.IndexOf(ib) is var ii and >= 0 && Data.Columns[ii].Allowed)
                {
                    data = Data.FieldImage(c.Row.Raw[ii], out var denied);
                    if (denied is not null) R.Warn(WarningKind.Permission, denied, null, e.Id);
                }
                if (data is not null) items.Add(new ImagePrim { X = x, Y = y, W = w, H = h, Data = data, Fit = e.Fit, Rotation = (float)e.Rotation, ElementId = e.Id, Scope = e.Pages });
                else if (c.Design) Placeholder(e, x, y, w, h, e.Kind == ElementKind.Logo ? "الشعار" : "صورة", items);
                else if (!string.IsNullOrWhiteSpace(e.Resource)) R.Warn(WarningKind.Image, $"الصورة في «{e}» غير موجودة أو غير مدعومة.", null, e.Id);
                if (es.Border != BorderStyle.None && (data is not null || c.Design))
                    items.Add(new BoxPrim { X = x, Y = y, W = w, H = h, Stroke = ColorUtil.Hex(es.BorderColor, "#1E1F22"), StrokeWidth = Units.Pt(es.BorderWidth), Dash = es.Border, Radius = Units.Pt(es.Radius), ElementId = e.Id, Scope = e.Pages });
                break;
            }
            case ElementKind.Rectangle:
            case ElementKind.Ellipse:
            case ElementKind.Frame:
                items.Add(new BoxPrim
                {
                    X = x, Y = y, W = w, H = h, Ellipse = e.Kind == ElementKind.Ellipse, Rotation = (float)e.Rotation, ElementId = e.Id, Scope = e.Pages,
                    Fill = e.Kind == ElementKind.Frame ? null : ColorUtil.IsValid(bgc ?? es.Background) ? ColorUtil.WithOpacity((bgc ?? es.Background)!, es.Opacity) : null,
                    Stroke = es.Border == BorderStyle.None && e.Kind != ElementKind.Frame ? null : ColorUtil.WithOpacity(ColorUtil.Hex(es.BorderColor, "#1E1F22"), es.Opacity),
                    StrokeWidth = Units.Pt(Math.Max(0.1, es.BorderWidth)), Dash = es.Border == BorderStyle.None ? BorderStyle.Solid : es.Border, Radius = Units.Pt(es.Radius), Shadow = es.Shadow
                });
                break;
            case ElementKind.Line:
                items.Add(new LinePrim
                {
                    X = x, Y = y, W = w, H = h, ElementId = e.Id, Scope = e.Pages, Stroke = ColorUtil.WithOpacity(ColorUtil.Hex(es.BorderColor ?? es.Color, "#1E1F22"), es.Opacity),
                    StrokeWidth = Units.Pt(Math.Max(0.1, es.BorderWidth)), Dash = es.Border == BorderStyle.None ? BorderStyle.Solid : es.Border
                });
                break;
            case ElementKind.Signature:
                Signature(e, c, x, y, w, h, st, items);
                break;
            case ElementKind.Stamp:
            {
                var stroke = ColorUtil.Hex(es.BorderColor, "#4F7CAC");
                var img = Image(e.Resource ?? e.Signature?.ImageResource);
                if (img is not null) items.Add(new ImagePrim { X = x, Y = y, W = w, H = h, Data = img, Fit = ImageFit.Contain, Rotation = (float)e.Rotation, ElementId = e.Id, Scope = e.Pages });
                else
                {
                    items.Add(new BoxPrim { X = x, Y = y, W = w, H = h, Ellipse = true, Stroke = stroke, StrokeWidth = 0.8f, Dash = BorderStyle.Dashed, ElementId = e.Id, Scope = e.Pages });
                    var label = Resolve(string.IsNullOrEmpty(e.Text) ? "موضع الختم" : e.Text!, c, out var d);
                    items.Add(TextBox(e, label, d, x, y, w, h, st with { Color = stroke, Align = HAlign.Center }, es));
                }
                break;
            }
            case ElementKind.Barcode:
            case ElementKind.QrCode:
            {
                var qr = e.Kind == ElementKind.QrCode;
                string value;
                if (!string.IsNullOrEmpty(e.Text))
                {
                    if (!c.Design && Tokens.Parse(e.Text).Any(tk => Tokens.IsPageToken(tk.Name) || Tokens.IsAggregateToken(tk.Name)))
                        R.Warn(WarningKind.Format, $"«{e}»: رموز الترقيم والمجاميع لا تُرمَّز داخل الباركود/QR (تُحسب بعد توزيع الصفحات)؛ استخدم حقلاً أو نصاً ثابتاً.", null, e.Id);
                    value = Tokens.Replace(e.Text!, tk => Tokens.IsPageToken(tk.Name) || Tokens.IsAggregateToken(tk.Name) ? "" : Lookup(tk, c, true), out _);
                }
                else if (e.Binding is { } b && Data is not null && c.Row is not null && Data.IndexOf(b) is var i and >= 0 && Data.Columns[i].Allowed) value = c.Row.Text[i];
                else value = c.Design ? "0123456789" : "";   // designer-only shape preview; real output uses the bound value
                var svg = Codes.Svg(value, qr, out var err);
                if (svg is not null) items.Add(new SvgPrim { X = x, Y = y, W = w, H = h, Svg = svg, Rotation = (float)e.Rotation, ElementId = e.Id, Scope = e.Pages });
                else if (err is not null) { R.Warn(WarningKind.Data, $"«{e}»: {err}", null, e.Id); if (c.Design) Placeholder(e, x, y, w, h, err, items); }
                break;
            }
            case ElementKind.Chart:
            {
                var spec = e.Chart ?? new ChartSpec();
                if (c.Design || Data is null)
                {
                    Placeholder(e, x, y, w, h, $"مخطط ({spec.Kind}) — {(Data?.Column(spec.Category ?? "")?.Header ?? spec.Category ?? "اختر حقل الفئة")}", items);
                    break;
                }
                var data = _chartData.GetValueOrDefault(e.Id) ?? [];
                var fieldOfValue = spec.Value is null ? null : Data.Column(spec.Value)?.Field;
                foreach (var p in ChartBuilder.Build(spec, w, h, data, (sz, bd, col, al) => Simple(sz, bd, col, al),
                             v => SafeFormat.Aggregate(v, spec.Aggregate, fieldOfValue, null, Run), spec.Caption))
                {
                    p.X += x; p.Y += y; p.ElementId = e.Id; p.Scope = e.Pages;
                    if (p is TextPrim tp) tp.TextHeight = M.Height(tp.Text, tp.Style, Math.Max(1, tp.W));
                    items.Add(p);
                }
                break;
            }
        }
    }

    private void Placeholder(LayoutElement e, float x, float y, float w, float h, string label, List<Prim> items)
    {
        items.Add(new BoxPrim { X = x, Y = y, W = w, H = h, Fill = "#0DB08A1E", Stroke = "#B08A1E", StrokeWidth = 0.6f, Dash = BorderStyle.Dashed, ElementId = e.Id });
        var st = Simple(7, false, "#8A6D17", HAlign.Center);
        items.Add(new TextPrim { X = x, Y = y, W = w, H = h, Text = label, Style = st, TextHeight = M.Height(label, st, Math.Max(1, w - 2)), Padding = 1, ElementId = e.Id, Overflow = M.Height(label, st, Math.Max(1, w - 2)) > h });
    }

    private void Signature(LayoutElement e, Ctx c, float x, float y, float w, float h, TextStyleR st, List<Prim> items)
    {
        var s = e.Signature ?? new SignatureSpec();
        var label = string.IsNullOrWhiteSpace(s.Label) ? s.Role switch { SignatureRole.Reviewer => "المراجِع", SignatureRole.Approver => "المعتمِد", _ => "المُعِد" } : s.Label;
        var name = s.PersonName ?? s.Role switch { SignatureRole.Preparer => L.Approval.PreparedBy, SignatureRole.Reviewer => L.Approval.ReviewedBy, SignatureRole.Approver => L.Approval.ApprovedBy, _ => null };
        var lineH = Math.Max(10, h / 5);
        var bold = st with { Bold = true, Align = HAlign.Center };
        var norm = st with { Align = HAlign.Center };
        var muted = norm with { Color = ColorUtil.Hex(L.Theme.Muted, "#6B6B6B"), Size = Math.Max(6, st.Size - 1) };
        items.Add(TextBox(e, Resolve(label, c, out var d1), d1, x, y, w, lineH, bold, e.Style));
        var img = Image(s.ImageResource);
        var sigTop = y + lineH; var sigH = h - lineH * 3.2f;
        if (img is not null && sigH > 4) items.Add(new ImagePrim { X = x + w * 0.15f, Y = sigTop, W = w * 0.7f, H = sigH, Data = img, Fit = ImageFit.Contain, ElementId = e.Id, Scope = e.Pages });
        var ly = y + h - lineH * 2.1f;
        if (s.ShowLine) items.Add(new LinePrim { X = x + w * 0.1f, Y = ly, W = w * 0.8f, H = 0, Stroke = "#6B6B6B", StrokeWidth = 0.6f, Dash = BorderStyle.Dotted, ElementId = e.Id, Scope = e.Pages });
        var under = string.Join(" — ", new[] { name, s.JobTitle }.Where(v => !string.IsNullOrWhiteSpace(v)));
        if (under.Length > 0) items.Add(TextBox(e, Resolve(under, c, out var d2), d2, x, ly + 1, w, lineH, norm, e.Style));
        if (!string.IsNullOrWhiteSpace(s.Date)) items.Add(TextBox(e, Resolve(s.Date!, c, out var d3), d3, x, ly + lineH, w, lineH, muted, e.Style));
    }

    // ===================================================================== tables
    private sealed class TableCtx
    {
        public required LayoutElement E;
        public required TableSpec T;
        public required List<(TableColumnSpec Spec, int Index, float X, float W)> Cols;
        public Block? Header;
        public string?[] Previous = [];
        public int RowIndex;
    }

    private TableCtx? PrepareTable(LayoutElement e)
    {
        var t = e.Table ?? new TableSpec();
        var specs = t.Columns.Where(c => c.Visible).ToList();
        var allowed = new List<(TableColumnSpec Spec, int Index)>();
        foreach (var sc in specs)
        {
            var idx = Data?.IndexOf(sc.Path) ?? -1;
            if (Data is not null && (idx < 0 || !Data.Columns[idx].Allowed)) continue; // hidden fields never become columns
            allowed.Add((sc, idx));
        }
        if (allowed.Count == 0) { R.Warn(WarningKind.Data, $"الجدول «{e}» لا يحوي أعمدة مسموحة لك.", null, e.Id); return null; }
        var total = allowed.Sum(a => Math.Max(0.05, a.Spec.Width));
        var x0 = Units.Pt(e.X); var w = Units.Pt(e.W);
        var cols = new List<(TableColumnSpec, int, float, float)>();
        var rtl = L.Formats.Direction != TextDirection.LeftToRight;
        float acc = 0;
        foreach (var (sc, idx) in allowed)
        {
            var cw = (float)(w * Math.Max(0.05, sc.Width) / total);
            cols.Add((sc, idx, rtl ? x0 + w - acc - cw : x0 + acc, cw));
            acc += cw;
        }
        return new TableCtx { E = e, T = t, Cols = cols, Previous = new string?[cols.Count] };
    }

    private TextPrim Cell(TableCtx tc, float x, float w, string text, TextStyleR st, string? bg, float minH)
    {
        var pad = Units.Pt(0.9);
        var th = M.Height(text, st, Math.Max(1, w - 2 * pad));
        return new TextPrim
        {
            X = x, Y = 0, W = w, H = Math.Max(minH, th + 2 * pad), Text = text, Style = st, Padding = pad, TextHeight = th, Background = bg, VAlign = VAlign.Middle,
            Border = tc.T.Borders ? BorderStyle.Solid : BorderStyle.None, BorderWidth = tc.T.Borders ? 0.4f : 0, BorderColor = ColorUtil.Hex(L.Theme.GridLine, "#D9D9D9"), ElementId = tc.E.Id
        };
    }

    private Block Finish(List<TextPrim> cells, float yOffset)
    {
        var h = cells.Select(c => c.H).DefaultIfEmpty(0).Max();
        foreach (var c in cells) { c.H = h; c.Y = yOffset; }
        return new Block { Height = h + yOffset, Items = [.. cells] };
    }

    private float FontOf(TableCtx tc) => (float)(tc.T.FontSize ?? Math.Max(6, L.Theme.FontSize - 1));

    private Block TableHeader(TableCtx tc, bool design)
    {
        var st = Simple(FontOf(tc), true, ColorUtil.Hex(tc.T.HeaderColor, ColorUtil.Hex(L.Theme.TableHeaderText, "#FFFFFF")), HAlign.Center);
        var bg = ColorUtil.Hex(tc.T.HeaderBackground, ColorUtil.Hex(L.Theme.TableHeaderBackground, "#1E1F22"));
        var cells = tc.Cols.Select(c => Cell(tc, c.X, c.W, c.Spec.Header ?? (Data?.Columns.ElementAtOrDefault(c.Index)?.Header ?? c.Spec.Path), st, bg, Units.Pt(tc.T.HeaderHeightMm))).ToList();
        return Finish(cells, 0);
    }

    private Block TableRow(TableCtx tc, LayoutRow row, Ctx c)
    {
        string? rowBg = tc.T.AlternateRows && tc.RowIndex % 2 == 1 ? ColorUtil.Hex(L.Theme.AlternateRow, "#F7F3E6") : null;
        string? rowColor = null; bool? rowBold = null;
        foreach (var rule in tc.T.RowRules)
        {
            if (rule.When is null || !Condition(rule.When, c)) continue;
            if (rule.Hide) return new Block { Height = 0 };
            rowBg = ColorUtil.IsValid(rule.Background) ? rule.Background : rowBg; rowColor = rule.Color ?? rowColor; rowBold = rule.Bold ?? rowBold;
        }
        tc.RowIndex++;
        var cells = new List<TextPrim>();
        for (var k = 0; k < tc.Cols.Count; k++)
        {
            var (spec, idx, x, w) = tc.Cols[k];
            var text = idx < 0 ? "" : spec.Format is { Length: > 0 } ? SafeFormat.Value(row.Raw[idx], Data!.Columns[idx].Field, spec.Format, Run) : row.Text[idx];
            var st = Simple(FontOf(tc), rowBold ?? false, ColorUtil.Hex(rowColor, ColorUtil.Hex(L.Theme.Text, "#1E1F22")), spec.Align) with { Wrap = spec.Wrap };
            var cell = Cell(tc, x, w, text, st, rowBg, Units.Pt(tc.T.RowHeightMm));
            if (spec.MergeRepeated)
            {
                if (tc.Previous[k] == text && text.Length > 0) { cell.SuppressedText = text; cell.Text = ""; }
                tc.Previous[k] = text;
            }
            cells.Add(cell);
        }
        var b = Finish(cells, 0);
        b.IsDataRow = true;
        return b;
    }

    private Block TotalsRow(TableCtx tc, Aggregates agg, string label, string bg, bool bold = true)
    {
        var cells = new List<TextPrim>();
        var first = true;
        foreach (var (spec, idx, x, w) in tc.Cols)
        {
            string text;
            if (spec.Aggregate != AggregateKind.None) text = SafeFormat.Aggregate(agg.Get(spec.Aggregate, spec.Path), spec.Aggregate, Data?.Columns.ElementAtOrDefault(idx)?.Field, spec.Format, Run);
            else text = first ? label : "";
            first = false;
            cells.Add(Cell(tc, x, w, text, Simple(FontOf(tc), bold, ColorUtil.Hex(L.Theme.Text, "#1E1F22"), spec.Aggregate != AggregateKind.None ? spec.Align : HAlign.Start), bg, Units.Pt(tc.T.RowHeightMm)));
        }
        return Finish(cells, 0);
    }

    private Block SpanRow(TableCtx tc, string text, DeferredText? d, string bg, bool bold, string? color = null)
    {
        var x = tc.Cols.Min(c => c.X); var w = tc.Cols.Sum(c => c.W);
        var cell = Cell(tc, x, w, text, Simple(FontOf(tc), bold, ColorUtil.Hex(color, ColorUtil.Hex(L.Theme.Text, "#1E1F22")), HAlign.Start), bg, Units.Pt(tc.T.RowHeightMm));
        cell.Deferred = d;
        return Finish([cell], 0);
    }

    // ===================================================================== flow production
    private IEnumerable<Block> Flow()
    {
        foreach (var band in L.Bands.Where(b => b.Visible && b.Kind is BandKind.ReportHeader or BandKind.Custom or BandKind.Detail or BandKind.ReportFooter))
        {
            Ct.ThrowIfCancellationRequested();
            var reportCtx = new Ctx();
            if (band.Kind != BandKind.Detail && !Condition(band.VisibleWhen, reportCtx)) continue;
            var table = band.Elements.FirstOrDefault(e => e.Kind == ElementKind.Table && !e.Hidden);
            if (band.Kind == BandKind.Detail || table is not null && (table.Table?.Source ?? TableSource.Rows) == TableSource.Rows && Data is not null)
            {
                foreach (var b in DataRegion(band, table)) yield return b;
                continue;
            }
            if (table is not null) { foreach (var b in SummaryRegion(band, table)) yield return b; continue; }
            var (items, h) = EmitBand(band, reportCtx);
            yield return new Block { Height = h, Items = items, BreakBefore = band.StartOnNewPage };
        }
    }

    private IEnumerable<Block> SplitAround(LayoutBand band, LayoutElement table, Ctx c, bool above)
    {
        var top = Units.Pt(table.Y); var bottom = Units.Pt(table.Y + table.H);
        if (above)
        {
            var els = band.Elements.Where(e => e != table && Units.Pt(e.Y) < top - Eps).ToList();
            if (top <= Eps && els.Count == 0) yield break;
            var (items, h) = EmitBand(band, c, els);
            yield return new Block { Height = Math.Max(top, items.Select(p => p.Y + p.H).DefaultIfEmpty(0).Max()), Items = items, BreakBefore = band.StartOnNewPage, KeepWithNext = true };
        }
        else
        {
            var els = band.Elements.Where(e => e != table && Units.Pt(e.Y) >= bottom - Eps).ToList();
            var rest = Units.Pt(band.HeightMm) - bottom;
            if (els.Count == 0 && rest <= Eps) yield break;
            var (items, h) = EmitBand(band, c, els, bottom);
            yield return new Block { Height = Math.Max(0, Math.Max(rest, h)), Items = items };
        }
    }

    private IEnumerable<Block> DataRegion(LayoutBand band, LayoutElement? table)
    {
        var tc = table is null ? null : PrepareTable(table);
        var reportCtx = new Ctx();
        if (table is not null) foreach (var b in SplitAround(band, table, reportCtx, above: true)) yield return b;
        if (Data is null)
        {
            // no data source: a free-form band prints once
            if (table is null) { var (items, h) = EmitBand(band, reportCtx); yield return new Block { Height = h, Items = items }; }
            yield break;
        }
        var levels = L.Data.Groups.Where(g => Data.GroupPaths.Contains(g.Path)).ToList();
        var headerBands = L.Bands.Where(b => b.Visible && b.Kind == BandKind.GroupHeader).ToList();
        var footerBands = L.Bands.Where(b => b.Visible && b.Kind == BandKind.GroupFooter).ToList();
        var open = new List<(string Key, Aggregates Agg, List<Block> Repeat)>();
        var keyIdx = levels.Select(g => Data.IndexOf(g.Path)).ToList();
        if (tc is not null && tc.T.ShowHeader) tc.Header = TableHeader(tc, false);
        IReadOnlyList<Block> RepeatList()
        {
            var l = new List<Block>();
            if (tc?.Header is { } hb && tc.T.RepeatHeader) l.Add(hb);
            foreach (var o in open) l.AddRange(o.Repeat);
            return l;
        }
        if (tc?.Header is { } first) yield return new Block { Height = first.Height, Items = first.Items, KeepWithNext = true };
        var started = false;
        foreach (var row in Data.Stream(Ct, n => Progress?.Invoke(new ReportProgress("قراءة البيانات", n, 0))))
        {
            _rows++;
            var keys = keyIdx.Select(i => i < 0 ? "" : row.Text[i]).ToList();
            var change = open.Count < levels.Count ? 0 : -1;
            for (var k = 0; k < open.Count && change < 0; k++) if (open[k].Key != keys[k]) change = k;
            if (change >= 0)
            {
                foreach (var b in CloseGroups(change, tc, footerBands, open)) yield return b;
                for (var k = change; k < levels.Count; k++)
                {
                    var agg = new Aggregates { Key = keys[k] };
                    var repeat = new List<Block>();
                    var gctx = new Ctx { Group = agg, GroupKey = string.IsNullOrEmpty(keys[k]) ? "(بدون قيمة)" : keys[k], Row = row };
                    var breakBefore = levels[k].StartOnNewPage && started;
                    foreach (var hb in headerBands.Where(b => b.GroupLevel == k))
                    {
                        if (!Condition(hb.VisibleWhen, gctx)) continue;
                        var (items, h) = EmitBand(hb, gctx);
                        var blk = new Block { Height = h, Items = items, KeepWithNext = true, BreakBefore = breakBefore, Repeat = RepeatList() };
                        breakBefore = false;
                        if (levels[k].RepeatHeaderOnNewPage) repeat.Add(blk);
                        yield return blk;
                        if (tc?.Header is { } th2) yield return new Block { Height = th2.Height, Items = th2.Items, KeepWithNext = true, Repeat = RepeatList() };
                    }
                    if (tc is not null && levels[k].ShowHeaderRow)
                    {
                        var text = Resolve($"▌ {{group.key}} — {{group.count}} {(L.Formats.Language == "en" ? "records" : "سجل")}", gctx, out var d);
                        var blk = SpanRow(tc, text, d, "#FBF5E3", true);
                        blk.KeepWithNext = true; blk.BreakBefore = breakBefore; blk.Repeat = RepeatList();
                        if (levels[k].RepeatHeaderOnNewPage) repeat.Add(blk);
                        yield return blk;
                    }
                    open.Add((keys[k], agg, repeat));
                }
            }
            started = true;
            _report.Add(p => Data.IndexOf(p) is var i and >= 0 ? row.Raw[i] : null, _numericPaths, _distinctPaths);
            foreach (var o in open) o.Agg.Add(p => Data.IndexOf(p) is var i and >= 0 ? row.Raw[i] : null, _numericPaths, _distinctPaths);
            var rowCtx = new Ctx { Row = row, Group = open.Count > 0 ? open[^1].Agg : null, GroupKey = open.Count > 0 ? open[^1].Key : null };
            if (tc is not null)
            {
                var rb = TableRow(tc, row, rowCtx);
                if (rb.Height <= 0) continue;
                rb.Repeat = RepeatList();
                yield return rb;
            }
            else
            {
                if (!Condition(band.VisibleWhen, rowCtx)) continue;
                var (items, h) = EmitBand(band, rowCtx);
                yield return new Block { Height = h, Items = items, IsDataRow = true, BreakBefore = band.StartOnNewPage && _rows > 1, Repeat = RepeatList() };
            }
        }
        foreach (var b in CloseGroups(0, tc, footerBands, open)) yield return b;
        _report.Complete = true;
        R.RowCount = _rows;
        foreach (var n in Data.Notes.Distinct().Where(n => !R.Warnings.Any(w => w.Message == n)).ToList()) R.Warn(WarningKind.Data, n);
        R.Truncated = Data.Truncated;
        if (Data.Truncated) R.Warn(WarningKind.Limit, $"تجاوزت البيانات الحد الأقصى ({L.Data.MaxRows:N0} سجل): عُرض أول {_rows:N0} سجل فقط. ضيّق التصفية أو ارفع الحد.");
        if (tc is not null)
        {
            if (tc.T.ShowGrandTotals && tc.Cols.Any(c => c.Spec.Aggregate != AggregateKind.None))
                yield return TotalsRow(tc, _report, L.Formats.Language == "en" ? "Grand total" : "الإجمالي", ColorUtil.Hex(L.Theme.AlternateRow, "#F2E6BF"));
            if (tc.T.ShowCount)
                yield return SpanRow(tc, (L.Formats.Language == "en" ? "Records: " : "عدد السجلات: ") + _rows.ToString("N0", CultureInfo.InvariantCulture), null, "#FFFFFF", false, L.Theme.Muted);
            foreach (var b in SplitAround(band, table!, new Ctx(), above: false)) yield return b;
        }
    }

    private IEnumerable<Block> CloseGroups(int from, TableCtx? tc, List<LayoutBand> footers, List<(string Key, Aggregates Agg, List<Block> Repeat)> open)
    {
        for (var k = open.Count - 1; k >= from; k--)
        {
            var (key, agg, _) = open[k];
            agg.Complete = true;
            var level = L.Data.Groups.Where(g => Data!.GroupPaths.Contains(g.Path)).ElementAt(k);
            if (tc is not null && level.ShowSubtotals && tc.Cols.Any(c => c.Spec.Aggregate != AggregateKind.None))
                yield return TotalsRow(tc, agg, (L.Formats.Language == "en" ? "Subtotal " : "إجمالي ") + (string.IsNullOrEmpty(key) ? "(بدون قيمة)" : key), "#F7F1DC");
            var gctx = new Ctx { Group = agg, GroupKey = string.IsNullOrEmpty(key) ? "(بدون قيمة)" : key };
            foreach (var fb in footers.Where(b => b.GroupLevel == k))
            {
                if (!Condition(fb.VisibleWhen, gctx)) continue;
                var (items, h) = EmitBand(fb, gctx);
                yield return new Block { Height = h, Items = items };
            }
            open.RemoveAt(k);
        }
    }

    private IEnumerable<Block> SummaryRegion(LayoutBand band, LayoutElement table)
    {
        var c = new Ctx();
        foreach (var b in SplitAround(band, table, c, above: true)) yield return b;
        var tc = PrepareTable(table);
        if (tc is not null && Data is not null)
        {
            if (tc.T.ShowHeader) { tc.Header = TableHeader(tc, false); yield return new Block { Height = tc.Header.Height, Items = tc.Header.Items, KeepWithNext = true }; }
            var groupPath = Data.GroupPaths.FirstOrDefault();
            foreach (var (key, agg) in _summary)
            {
                var cells = new List<TextPrim>();
                foreach (var (spec, idx, x, w) in tc.Cols)
                {
                    var text = spec.Path == groupPath || spec.Aggregate == AggregateKind.None && idx >= 0 && spec.Path == groupPath ? key
                        : spec.Aggregate == AggregateKind.None ? (spec.Path == groupPath ? key : "")
                        : SafeFormat.Aggregate(agg.Get(spec.Aggregate, spec.Path), spec.Aggregate, Data.Columns.ElementAtOrDefault(idx)?.Field, spec.Format, Run);
                    cells.Add(Cell(tc, x, w, text, Simple(FontOf(tc), false, ColorUtil.Hex(L.Theme.Text, "#1E1F22"), spec.Align), null, Units.Pt(tc.T.RowHeightMm)));
                }
                var blk = Finish(cells, 0); blk.Repeat = tc.Header is null ? null : [tc.Header];
                yield return blk;
            }
            if (tc.T.ShowGrandTotals && tc.Cols.Any(x => x.Spec.Aggregate != AggregateKind.None) && _report.Complete)
                yield return TotalsRow(tc, _report, "الإجمالي", ColorUtil.Hex(L.Theme.AlternateRow, "#F2E6BF"));
        }
        foreach (var b in SplitAround(band, table, c, above: false)) yield return b;
    }

    /// <summary>Charts and summary tables need aggregated data before the main pass: one extra streamed pass computes them.</summary>
    private void PrePass()
    {
        if (Data is null) return;
        var charts = L.Bands.Where(b => b.Visible).SelectMany(b => b.Elements).Where(e => e.Kind == ElementKind.Chart && !e.Hidden).ToList();
        var summary = L.AllElements.Any(e => e.Kind == ElementKind.Table && e.Table?.Source == TableSource.GroupSummary);
        if (charts.Count == 0 && !summary) return;
        var acc = charts.ToDictionary(e => e.Id, _ => new Dictionary<string, (Aggregates A, Aggregates B)>());
        var groupIdx = Data.GroupPaths.Count > 0 ? Data.IndexOf(Data.GroupPaths[0]) : -1;
        var sum = new Dictionary<string, Aggregates>();
        var order = new List<string>();
        var all = new Aggregates();
        foreach (var row in Data.Stream(Ct, n => Progress?.Invoke(new ReportProgress("تجميع البيانات للمخططات", n, 0))))
        {
            _preRows++;
            object? V(string p) => Data.IndexOf(p) is var i and >= 0 ? row.Raw[i] : null;
            foreach (var e in charts)
            {
                var spec = e.Chart!;
                var ci = spec.Category is null ? -1 : Data.IndexOf(spec.Category);
                var cat = ci >= 0 && Data.Columns[ci].Allowed ? row.Text[ci] : "الكل";
                if (string.IsNullOrEmpty(cat)) cat = "(بدون قيمة)";
                if (!acc[e.Id].TryGetValue(cat, out var pair)) acc[e.Id][cat] = pair = (new Aggregates(), new Aggregates());
                pair.A.Add(V, spec.Value is null ? [] : [spec.Value], spec.Aggregate == AggregateKind.CountDistinct && spec.Value is not null ? [spec.Value] : []);
                if (spec.Value2 is not null) pair.B.Add(V, [spec.Value2], []);
            }
            if (summary)
            {
                var key = groupIdx >= 0 ? row.Text[groupIdx] : "الكل";
                if (string.IsNullOrEmpty(key)) key = "(بدون قيمة)";
                if (!sum.TryGetValue(key, out var a)) { sum[key] = a = new Aggregates { Key = key }; order.Add(key); }
                a.Add(V, _numericPaths, _distinctPaths);
                all.Add(V, _numericPaths, _distinctPaths);
            }
        }
        foreach (var e in charts)
        {
            var spec = e.Chart!;
            var list = acc[e.Id].Select(kv => (Label: kv.Key, V1: kv.Value.A.Get(spec.Aggregate, spec.Value) ?? 0, V2: spec.Value2 is null ? (decimal?)null : kv.Value.B.Get(spec.Aggregate == AggregateKind.Count ? AggregateKind.Sum : spec.Aggregate, spec.Value2)))
                .OrderByDescending(x => x.V1).Take(Math.Clamp(spec.MaxCategories, 1, 50)).ToList();
            _chartData[e.Id] = list;
        }
        foreach (var k in order) { sum[k].Complete = true; _summary.Add((k, sum[k])); }
    }

    // ===================================================================== pagination
    private sealed class Frame
    {
        public readonly List<(Block B, float Y)> Placed = [];
        public float Y;
        public bool HasFlow => Placed.Any(p => !p.B.IsRepeatCopy);
    }

    public LayoutResult Paginate()
    {
        var sw = global::System.Diagnostics.Stopwatch.StartNew();
        Run.DataAt ??= DateTime.Now;
        PrePass();
        var frames = new List<Frame>();
        var frame = new Frame();
        var cap = Cap(0, false);
        var queue = new List<Block>();
        using var it = Flow().GetEnumerator();
        bool Fill(int n) { while (queue.Count < n && it.MoveNext()) queue.Add(it.Current); return queue.Count >= n; }

        void NewPage(IReadOnlyList<Block>? repeat)
        {
            frames.Add(frame);
            if (frames.Count >= MaxPages) throw new HudHudException(ErrorCategory.Validation, $"تجاوز التقرير الحد الأقصى للصفحات ({MaxPages:N0}). ضيّق التصفية.");
            frame = new Frame();
            cap = Cap(frames.Count, false);
            if (repeat is null) return;
            foreach (var h in repeat)
                if (frame.Y + h.Height <= cap * 0.6f) { frame.Placed.Add((new Block { Height = h.Height, Items = h.Items, IsRepeatCopy = true }, frame.Y)); frame.Y += h.Height; }
            if (frames.Count % 20 == 0) Progress?.Invoke(new ReportProgress("ترقيم الصفحات", _rows, frames.Count));
        }

        while (Fill(1))
        {
            Ct.ThrowIfCancellationRequested();
            var b = queue[0]; queue.RemoveAt(0);
            if (b.Height <= 0 && b.Items.Count == 0) continue;
            if (b.BreakBefore && frame.HasFlow) NewPage(null);
            var need = b.Height;
            if (b.KeepWithNext)
            {
                // keep a chain of keep-with-next blocks (group header, table header…) together with the first following block
                var k = 0;
                while (Fill(k + 1) && queue[k].KeepWithNext && k < 6) { need += queue[k].Height; k++; }
                if (Fill(k + 1)) need += queue[k].Height;
                if (need > cap) need = b.Height; // chain taller than a page: only the block itself must fit
            }
            if (frame.Y + need > cap + Eps && frame.HasFlow) NewPage(b.Repeat);
            if (b.Height > cap - frame.Y + Eps)
            {
                // taller than the whole body: slice over several pages (never clipped away)
                R.Warn(WarningKind.TallBlock, "محتوى أطول من مساحة الصفحة قُسِّم على أكثر من صفحة.", frames.Count + 1);
                float offset = 0;
                while (offset < b.Height - Eps)
                {
                    var room = cap - frame.Y;
                    var slice = new Block { Height = Math.Min(room, b.Height - offset), Items = b.Items.Where(p => p.Y + p.H > offset + Eps && p.Y < offset + room - Eps).Select(p => p.At(0, -offset)).ToList() };
                    frame.Placed.Add((slice, frame.Y)); frame.Y += slice.Height;
                    offset += room;
                    if (offset < b.Height - Eps) NewPage(null);
                }
                continue;
            }
            frame.Placed.Add((b, frame.Y));
            frame.Y += b.Height;
        }
        frames.Add(frame);

        // the last page may have other bands/margins (e.g. a "last page only" footer with signatures): move trailing blocks if needed
        var li = frames.Count - 1;
        var lastCap = Cap(li, true);
        if (frames[li].Y > lastCap + Eps)
        {
            var f = frames[li];
            var moved = new List<Block>();
            float movedH = 0;
            while (f.Placed.Count(p => !p.B.IsRepeatCopy) > 1)
            {
                var (blk, y) = f.Placed[^1];
                f.Placed.RemoveAt(f.Placed.Count - 1);
                f.Y = y;
                if (blk.IsRepeatCopy) continue;
                moved.Insert(0, blk); movedH += blk.Height;
                while (f.Placed.Count > 0 && f.Placed[^1].B.KeepWithNext && !f.Placed[^1].B.IsRepeatCopy && f.Placed.Count(p => !p.B.IsRepeatCopy) > 1)
                {
                    var (kb, ky) = f.Placed[^1]; f.Placed.RemoveAt(f.Placed.Count - 1); f.Y = ky; moved.Insert(0, kb); movedH += kb.Height;
                }
                var repeatH = moved[0].Repeat?.Sum(r => r.Height) ?? 0;
                if (movedH + repeatH <= Cap(li + 1, true) + Eps) break;
            }
            if (moved.Count > 0)
            {
                var nf = new Frame();
                if (moved[0].Repeat is { } rep)
                    foreach (var h in rep) { nf.Placed.Add((new Block { Height = h.Height, Items = h.Items, IsRepeatCopy = true }, nf.Y)); nf.Y += h.Height; }
                foreach (var m in moved) { nf.Placed.Add((m, nf.Y)); nf.Y += m.Height; }
                frames.Add(nf);
                if (nf.Y > Cap(frames.Count - 1, true) + Eps) R.Warn(WarningKind.Overflow, "محتوى الصفحة الأخيرة أطول من مساحتها بعد إضافة أشرطة الصفحة الأخيرة.", frames.Count);
            }
        }
        Assemble(frames);
        if (R.RowCount == 0 && _preRows > 0) R.RowCount = _preRows;
        R.Elapsed = sw.Elapsed;
        Progress?.Invoke(new ReportProgress("اكتمل", _rows, R.Pages.Count));
        return R;
    }

    private void Assemble(List<Frame> frames)
    {
        var n = frames.Count;
        var bg = L.Bands.Where(b => b.Visible && b.Kind == BandKind.Background).ToList();
        var safe = Units.Pt(Math.Max(0, L.Page.SafeAreaMm));
        for (var i = 0; i < n; i++)
        {
            Ct.ThrowIfCancellationRequested();
            var last = i == n - 1;
            var g = Geometry(i, last);
            var page = new PageOut { Index = i, WidthPt = g.W, HeightPt = g.H, Orientation = g.O, Left = g.Left, Top = g.Top, Right = g.Right, Bottom = g.Bottom, BodyTop = g.BodyTop, BodyBottom = g.BodyBottom };
            var c = new Ctx();
            foreach (var b in bg) page.Items.AddRange(EmitBand(b, c).Items);
            Watermarks(page, i, last, front: false);
            var y = g.Top;
            foreach (var hb in g.Headers) { page.Items.AddRange(EmitBand(hb, c).Items.Select(p => p.At(g.Left, y))); y += Units.Pt(hb.HeightMm); }
            var firstDataRow = true;
            foreach (var (blk, by) in frames[i].Placed)
            {
                foreach (var p in blk.Items)
                {
                    var q = p.At(g.Left, g.BodyTop + by);
                    if (q is TextPrim tp && tp.SuppressedText is not null && blk.IsDataRow && firstDataRow) tp.Text = tp.SuppressedText;
                    page.Items.Add(q);
                }
                if (blk.IsDataRow) firstDataRow = false;
            }
            var fy = g.BodyBottom;
            foreach (var fb in g.Footers) { page.Items.AddRange(EmitBand(fb, c).Items.Select(p => p.At(g.Left, fy))); fy += Units.Pt(fb.HeightMm); }
            Watermarks(page, i, last, front: true);
            page.Items.RemoveAll(p => !InScope(p.Scope, i, last));
            foreach (var p in page.Items)
            {
                if (p is TextPrim t && t.Deferred is { } d) { t.Text = Final(d, i, n); t.Deferred = null; t.TextHeight = M.Height(t.Text, t.Style, Math.Max(1, t.W - 2 * t.Padding)); }
                if (p.X < -Eps || p.Y < -Eps || p.X + p.W > g.W + Eps || p.Y + p.H > g.H + Eps) R.Warn(WarningKind.OutOfArea, "عنصر يقع خارج حدود الورقة وقد لا يُطبع.", i + 1, p.ElementId);
                else if (safe > 0 && (p.X < safe || p.Y < safe || p.X + p.W > g.W - safe || p.Y + p.H > g.H - safe) && !bg.Any(b => b.Elements.Any(e => e.Id == p.ElementId)))
                    R.Warn(WarningKind.OutsideSafeArea, "عنصر قريب جداً من حافة الورقة: معظم الطابعات لا تطبع آخر 3–5 مم.", i + 1, p.ElementId);
            }
            R.Pages.Add(page);
        }
    }

    private void Watermarks(PageOut page, int i, bool last, bool front)
    {
        foreach (var wm in L.Watermarks.Where(w => w.InFront == front && InScope(w.Pages, i, last)))
        {
            var w = Units.Pt(wm.WidthMm); var h = Units.Pt(wm.HeightMm);
            var x = (float)(page.WidthPt * Math.Clamp(wm.CenterX, 0, 1)) - w / 2; var y = (float)(page.HeightPt * Math.Clamp(wm.CenterY, 0, 1)) - h / 2;
            if (Image(wm.ImageResource) is { } img) page.Items.Add(new ImagePrim { X = x, Y = y, W = w, H = h, Data = img, Rotation = (float)wm.Rotation });
            if (!string.IsNullOrWhiteSpace(wm.Text))
            {
                var st = Simple((float)wm.FontSize, true, ColorUtil.WithOpacity(ColorUtil.Hex(wm.Color, "#B0B0B0"), wm.Opacity), HAlign.Center) with { Wrap = false };
                var text = Resolve(wm.Text!, new Ctx(), out var d);
                page.Items.Add(new TextPrim { X = x, Y = y, W = w, H = h, Text = text, Deferred = d, Style = st, Rotation = (float)wm.Rotation, TextHeight = M.Height(text, st, w), VAlign = VAlign.Middle });
            }
        }
    }

    // ===================================================================== design canvas
    /// <summary>Single tall page with all bands stacked in list order (design view). Field values show as [placeholders]; no data is read.</summary>
    public LayoutResult DesignPage()
    {
        var (wmm, hmm) = Units.PageMm(L.Page, L.Page.Orientation);
        var m = L.Page.Margins;
        var w = Units.Pt(wmm);
        var c = new Ctx { Design = true };
        var y = Units.Pt(m.Top);
        var items = new List<Prim>();
        foreach (var band in L.Bands)
        {
            var bh = Units.Pt(band.HeightMm);
            R.BandOffsets[band.Id] = (y, bh);
            if (!band.Visible) { y += bh; continue; }
            var target = band.Kind == BandKind.Background ? 0 : Units.Pt(m.Left);
            if (ColorUtil.IsValid(band.Background)) items.Add(new BoxPrim { X = Units.Pt(m.Left), Y = y, W = w - Units.Pt(m.Left + m.Right), H = bh, Fill = band.Background });
            items.AddRange(EmitBand(band, c).Items.Select(p => p.At(target, y)));
            foreach (var te in band.Elements.Where(e => e.Kind == ElementKind.Table && !e.Hidden))
            {
                var tc = PrepareTable(te);
                if (tc is null) { var tmp = new List<Prim>(); Placeholder(te, Units.Pt(te.X), Units.Pt(te.Y), Units.Pt(te.W), Units.Pt(te.H), "جدول بلا أعمدة — أضف أعمدة من الخصائص", tmp); items.AddRange(tmp.Select(p => p.At(target, y))); continue; }
                float ty = Units.Pt(te.Y);
                var limit = Units.Pt(te.Y + te.H);
                var blocks = new List<Block>();
                if (tc.T.ShowHeader) blocks.Add(TableHeader(tc, true));
                if (L.Data.Groups.Count > 0) blocks.Add(SpanRow(tc, "▌ [قيمة المجموعة] — [العدد]", null, "#FBF5E3", true));
                var cells = tc.Cols.Select(col => Cell(tc, col.X, col.W, "[" + (col.Spec.Header ?? Data?.Columns.ElementAtOrDefault(col.Index)?.Header ?? col.Spec.Path) + "]",
                    Simple(FontOf(tc), false, "#8A8A8A", col.Spec.Align), null, Units.Pt(tc.T.RowHeightMm))).ToList();
                blocks.Add(Finish(cells, 0));
                if (tc.Cols.Any(col => col.Spec.Aggregate != AggregateKind.None))
                {
                    var tot = tc.Cols.Select((col, k) => Cell(tc, col.X, col.W, col.Spec.Aggregate != AggregateKind.None ? "[" + SafeFormat.AggregateLabel(col.Spec.Aggregate, false) + "]" : k == 0 ? "الإجمالي" : "",
                        Simple(FontOf(tc), true, "#1E1F22", col.Spec.Align), "#F2E6BF", Units.Pt(tc.T.RowHeightMm))).ToList();
                    blocks.Add(Finish(tot, 0));
                }
                foreach (var b in blocks)
                {
                    if (ty + b.Height > limit + Eps) break;
                    items.AddRange(b.Items.Select(p => p.At(target, y + ty)));
                    ty += b.Height;
                }
                items.Add(new BoxPrim { X = target + Units.Pt(te.X), Y = y + Units.Pt(te.Y), W = Units.Pt(te.W), H = Units.Pt(te.H), Stroke = "#80B08A1E", StrokeWidth = 0.5f, Dash = BorderStyle.Dotted, ElementId = te.Id });
            }
            y += bh;
        }
        var h = Math.Max(Units.Pt(hmm), y + Units.Pt(m.Bottom));
        var page = new PageOut { Index = 0, WidthPt = w, HeightPt = h, Orientation = L.Page.Orientation, Left = Units.Pt(m.Left), Top = Units.Pt(m.Top), Right = w - Units.Pt(m.Right), Bottom = h - Units.Pt(m.Bottom), BodyTop = Units.Pt(m.Top), BodyBottom = h - Units.Pt(m.Bottom) };
        page.Items.AddRange(items);
        foreach (var t in page.Texts) if (t.Deferred is { } d) { t.Text = Final(d, 0, 1); t.Deferred = null; }
        R.Pages.Add(page);
        return R;
    }
}
