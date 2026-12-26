using QuestPDF.Elements;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using HudHud360.Domain.Layouts;
using HudHud360.Core.Common;

namespace HudHud360.Reporting.Layout;

/// <summary>
/// Draws laid-out pages with QuestPDF. PDF files, preview bitmaps, the designer canvas and the bitmaps sent to Windows printers
/// all come from this one renderer and the same <see cref="LayoutResult"/>, so what is previewed is exactly what is exported/printed.
/// Every primitive is absolutely positioned; text is pre-measured by the engine and drawn unconstrained, so nothing is silently dropped.
/// </summary>
public static class PageRenderer
{
    public static byte[] Pdf(LayoutResult r, string? title = null, IEnumerable<int>? pages = null)
    {
        using var ms = new MemoryStream();
        Pdf(r, ms, title, pages);
        return ms.ToArray();
    }

    public static void Pdf(LayoutResult r, Stream output, string? title = null, IEnumerable<int>? pages = null)
    {
        PdfRenderer.Initialize();
        var doc = Build(r, pages);
        if (title is not null) doc = doc.WithMetadata(new DocumentMetadata { Title = title, Creator = Brand.Name, Producer = Brand.Name, CreationDate = r.Run.PrintedAt });
        doc.GeneratePdf(output);
    }

    /// <summary>PNG bitmaps of the requested pages at <paramref name="dpi"/> (preview at 72–150, print at the printer's resolution).</summary>
    public static IEnumerable<byte[]> Images(LayoutResult r, IEnumerable<int> pages, int dpi)
    {
        PdfRenderer.Initialize();
        var list = pages.ToList();
        // render in small chunks: memory stays bounded for long print jobs
        for (var i = 0; i < list.Count; i += 8)
        {
            var chunk = list.Skip(i).Take(8).ToList();
            foreach (var img in Build(r, chunk).GenerateImages(new ImageGenerationSettings { RasterDpi = Math.Clamp(dpi, 24, 600), ImageFormat = ImageFormat.Png }))
                yield return img;
        }
    }

    private static Document Build(LayoutResult r, IEnumerable<int>? pages)
    {
        var idx = (pages ?? Enumerable.Range(0, r.Pages.Count)).Where(i => i >= 0 && i < r.Pages.Count).ToList();
        if (idx.Count == 0) idx = [0];
        return Document.Create(c =>
        {
            // one QuestPDF page section per run of equal page sizes; each emits its pages through a dynamic component
            var start = 0;
            while (start < idx.Count)
            {
                var p0 = r.Pages.Count == 0 ? null : r.Pages[idx[start]];
                var end = start + 1;
                while (end < idx.Count && p0 is not null && Same(r.Pages[idx[end]], p0)) end++;
                var slice = idx.GetRange(start, end - start);
                var w = p0?.WidthPt ?? Units.Pt(210); var h = p0?.HeightPt ?? Units.Pt(297);
                c.Page(p =>
                {
                    p.Size(w, h);
                    p.Margin(0);
                    p.PageColor("#FFFFFF");
                    p.Content().Dynamic(new Pages(r, slice));
                });
                start = end;
            }
        });
    }

    private static bool Same(PageOut a, PageOut b) => Math.Abs(a.WidthPt - b.WidthPt) < 0.01 && Math.Abs(a.HeightPt - b.HeightPt) < 0.01;

    private sealed class Pages(LayoutResult r, List<int> slice) : IDynamicComponent<int>
    {
        public int State { get; set; }
        public DynamicComponentComposeResult Compose(DynamicContext ctx)
        {
            var page = r.Pages.Count == 0 ? null : r.Pages[slice[State]];
            var content = ctx.CreateElement(c => c.Width(ctx.AvailableSize.Width).Height(ctx.AvailableSize.Height).Layers(l =>
            {
                l.PrimaryLayer();
                if (page is null) return;
                foreach (var p in page.Items) Draw(l.Layer(), p);
            }));
            var more = State + 1 < slice.Count;
            State++;
            return new DynamicComponentComposeResult { Content = content, HasMoreContent = more };
        }
    }

    private static IContainer Place(IContainer layer, Prim p)
    {
        var c = layer.OffsetX(p.X).OffsetY(p.Y).Unconstrained().Width(Math.Max(0.01f, p.W)).Height(Math.Max(0.01f, p.H));
        if (Math.Abs(p.Rotation) > 0.01)
            c = c.OffsetX(p.W / 2).OffsetY(p.H / 2).Rotate(p.Rotation).OffsetX(-p.W / 2).OffsetY(-p.H / 2);
        return c;
    }

    private static void Draw(IContainer layer, Prim p)
    {
        switch (p)
        {
            case TextPrim t: DrawText(layer, t); break;
            case BoxPrim b: DrawBox(layer, b); break;
            case LinePrim ln: DrawLine(layer, ln); break;
            case ImagePrim im:
            {
                var c = Place(layer, im);
                var d = c.Image(im.Data);
                switch (im.Fit)
                {
                    case ImageFit.Stretch: d.FitUnproportionally(); break;
                    case ImageFit.None: d.FitWidth(); break;
                    default: d.FitArea(); break;
                }
                break;
            }
            case SvgPrim s: Place(layer, s).Svg(s.Svg); break;
        }
    }

    private static string Dash(BorderStyle s, float w) => s switch
    {
        BorderStyle.Dashed => $" stroke-dasharray='{F(w * 4)} {F(w * 2.5f)}'",
        BorderStyle.Dotted => $" stroke-dasharray='{F(w)} {F(w * 1.8f)}' stroke-linecap='round'",
        _ => ""
    };

    private static string F(float v) => v.ToString("0.###", global::System.Globalization.CultureInfo.InvariantCulture);

    private static (string Rgb, string Opacity) SvgColor(string hex)
    {
        if (!ColorUtil.IsValid(hex)) return ("#000000", "1");
        if (hex.Length == 9) return ("#" + hex[3..], F(int.Parse(hex[1..3], global::System.Globalization.NumberStyles.HexNumber) / 255f));
        return (hex, "1");
    }

    private static void DrawBox(IContainer layer, BoxPrim b)
    {
        // shapes are drawn as SVG: exact dashes, radius, ellipses and alpha in every output
        var sw = b.Stroke is null ? 0 : Math.Max(0.1f, b.StrokeWidth);
        var w = Math.Max(0.01f, b.W); var h = Math.Max(0.01f, b.H);
        var svg = new global::System.Text.StringBuilder($"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {F(w)} {F(h)}'>");
        string Attr()
        {
            var a = "";
            if (b.Fill is not null) { var (rgb, op) = SvgColor(b.Fill); a += $" fill='{rgb}' fill-opacity='{op}'"; } else a += " fill='none'";
            if (b.Stroke is not null) { var (rgb, op) = SvgColor(b.Stroke); a += $" stroke='{rgb}' stroke-opacity='{op}' stroke-width='{F(sw)}'" + Dash(b.Dash, sw); }
            return a;
        }
        if (b.Shadow) svg.Append($"<rect x='{F(sw + 1.2f)}' y='{F(sw + 1.2f)}' width='{F(Math.Max(0.01f, w - sw - 1.5f))}' height='{F(Math.Max(0.01f, h - sw - 1.5f))}' rx='{F(b.Radius)}' fill='#000000' fill-opacity='0.12'/>");
        if (b.Ellipse) svg.Append($"<ellipse cx='{F(w / 2)}' cy='{F(h / 2)}' rx='{F(Math.Max(0.01f, w / 2 - sw / 2))}' ry='{F(Math.Max(0.01f, h / 2 - sw / 2))}'{Attr()}/>");
        else svg.Append($"<rect x='{F(sw / 2)}' y='{F(sw / 2)}' width='{F(Math.Max(0.01f, w - sw - (b.Shadow ? 1.5f : 0)))}' height='{F(Math.Max(0.01f, h - sw - (b.Shadow ? 1.5f : 0)))}' rx='{F(b.Radius)}'{Attr()}/>");
        svg.Append("</svg>");
        Place(layer, b).Svg(svg.ToString());
    }

    private static void DrawLine(IContainer layer, LinePrim l)
    {
        var sw = Math.Max(0.1f, l.StrokeWidth);
        var minX = Math.Min(l.X, l.X + l.W); var minY = Math.Min(l.Y, l.Y + l.H);
        var bw = Math.Abs(l.W) + sw * 2; var bh = Math.Abs(l.H) + sw * 2;
        var x1 = l.X - minX + sw; var y1 = l.Y - minY + sw; var x2 = x1 + l.W; var y2 = y1 + l.H;
        var (rgb, op) = SvgColor(l.Stroke);
        var svg = $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {F(bw)} {F(bh)}'><line x1='{F(x1)}' y1='{F(y1)}' x2='{F(x2)}' y2='{F(y2)}' stroke='{rgb}' stroke-opacity='{op}' stroke-width='{F(sw)}'{Dash(l.Dash, sw)}/></svg>";
        layer.OffsetX(minX - sw).OffsetY(minY - sw).Unconstrained().Width(bw).Height(bh).Svg(svg);
    }

    private static void DrawText(IContainer layer, TextPrim t)
    {
        var c = Place(layer, t);
        if (t.Background is not null) c = c.Background(t.Background);
        if (t.Border != BorderStyle.None && t.BorderWidth > 0)
        {
            c = c.Border(t.BorderWidth).BorderColor(t.BorderColor ?? "#000000");
            if (t.Radius > 0) c = c.CornerRadius(t.Radius);
        }
        var innerW = Math.Max(0.5f, t.W - 2 * t.Padding);
        var innerH = Math.Max(0.5f, t.H - 2 * t.Padding);
        var text = t.Text;
        if (t.Overflow)
        {
            // never drop text: shrink it into its box (the preview already warned about it)
            TextRender.Directed(c.Padding(t.Padding).ScaleToFit(), t.Style).Text(x => TextRender.Apply(x, text, t.Style));
            return;
        }
        var dy = t.VAlign switch { VAlign.Middle => Math.Max(0, (innerH - t.TextHeight) / 2), VAlign.Bottom => Math.Max(0, innerH - t.TextHeight), _ => 0 };
        TextRender.Directed(c.PaddingLeft(t.Padding).PaddingRight(t.Padding).PaddingTop(t.Padding + dy).Unconstrained().Width(innerW), t.Style).Text(x => TextRender.Apply(x, text, t.Style));
    }
}
