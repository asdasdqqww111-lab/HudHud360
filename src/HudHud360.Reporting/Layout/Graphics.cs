using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;
using ZXing;
using ZXing.Common;

namespace HudHud360.Reporting.Layout;

public static partial class ColorUtil
{
    [GeneratedRegex("^#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")]
    private static partial Regex HexRx();

    public static bool IsValid(string? c) => c is not null && HexRx().IsMatch(c);
    public static string Hex(string? c, string fallback) => IsValid(c) ? c!.ToUpperInvariant() : fallback;

    /// <summary>QuestPDF colours are #AARRGGBB when 8 digits are given.</summary>
    public static string WithOpacity(string hex, double opacity)
    {
        if (!IsValid(hex)) hex = "#000000";
        var rgb = hex.Length == 9 ? hex[3..] : hex[1..];
        var baseAlpha = hex.Length == 9 ? int.Parse(hex[1..3], NumberStyles.HexNumber) / 255.0 : 1.0;
        var a = Math.Clamp(opacity, 0, 1) * baseAlpha;
        return a >= 0.999 ? "#" + rgb : "#" + ((int)Math.Round(a * 255)).ToString("X2") + rgb;
    }

    public static string Svg(string hex) => IsValid(hex) ? "#" + (hex.Length == 9 ? hex[3..] : hex[1..]) : "#000000";
}

/// <summary>Barcodes and QR codes rendered locally by ZXing.Net as vector SVG (no network).</summary>
public static class Codes
{
    public static string? Svg(string value, bool qr, out string? error)
    {
        error = null;
        if (string.IsNullOrEmpty(value)) return null;
        try
        {
            var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = qr ? 1 : 2, [EncodeHintType.CHARACTER_SET] = "UTF-8" };
            var m = new MultiFormatWriter().encode(value, qr ? BarcodeFormat.QR_CODE : BarcodeFormat.CODE_128, qr ? 0 : 0, qr ? 0 : 40, hints);
            return FromMatrix(m, qr);
        }
        catch (Exception ex) when (ex is ArgumentException or WriterException or InvalidOperationException or global::System.FormatException)
        {
            error = qr ? "تعذّر توليد رمز QR لهذه القيمة." : "قيمة غير صالحة للباركود Code-128 (يقبل الأحرف اللاتينية والأرقام فقط).";
            return null;
        }
    }

    private static string FromMatrix(BitMatrix m, bool square)
    {
        var sb = new StringBuilder();
        var rows = square ? m.Height : 1;
        for (var y = 0; y < rows; y++)
        {
            var x = 0;
            while (x < m.Width)
            {
                if (!m[x, square ? y : m.Height / 2]) { x++; continue; }
                var start = x;
                while (x < m.Width && m[x, square ? y : m.Height / 2]) x++;
                sb.Append(CultureInfo.InvariantCulture, $"M{start} {y}h{x - start}v1h-{x - start}z");
            }
        }
        var aspect = square ? "xMidYMid meet" : "none";
        return $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {m.Width} {rows}' preserveAspectRatio='{aspect}' shape-rendering='crispEdges'><path fill='#000000' d='{sb}'/></svg>";
    }
}

/// <summary>Charts from real, permitted, aggregated data. Shapes are SVG; every label is a text primitive (correct Arabic shaping).</summary>
public static class ChartBuilder
{
    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    public static List<Prim> Build(ChartSpec c, float w, float h, IReadOnlyList<(string Label, decimal V1, decimal? V2)> data, Func<float, bool, string, HAlign, TextStyleR> style,
        Func<decimal, string> fmt, string? caption)
    {
        var items = new List<Prim>();
        var palette = c.Palette.Count > 0 ? c.Palette : ["#B08A1E"];
        string Col(int i) => ColorUtil.Svg(palette[i % palette.Count]);
        float top = 0;
        if (!string.IsNullOrWhiteSpace(caption))
        {
            items.Add(new TextPrim { X = 0, Y = 0, W = w, H = 14, Text = caption!, Style = style(9, true, "#1E1F22", HAlign.Center) });
            top = 16;
        }
        if (data.Count == 0)
        {
            items.Add(new TextPrim { X = 0, Y = top, W = w, H = Math.Max(14, h - top), Text = "لا توجد بيانات", Style = style(9, false, "#6B6B6B", HAlign.Center) });
            return items;
        }
        var ch = h - top;
        switch (c.Kind)
        {
            case ChartKind.Kpi:
            {
                var total = data.Sum(d => d.V1);
                items.Add(new BoxPrim { X = 0, Y = top, W = w, H = ch, Fill = "#FBF7EC", Stroke = palette[0], StrokeWidth = 0.8f, Radius = 6 });
                items.Add(new TextPrim { X = 4, Y = top + ch * 0.12f, W = w - 8, H = ch * 0.5f, Text = fmt(total), Style = style(Math.Clamp(ch * 0.32f, 10, 40), true, palette[0], HAlign.Center), VAlign = VAlign.Middle });
                items.Add(new TextPrim { X = 4, Y = top + ch * 0.64f, W = w - 8, H = ch * 0.3f, Text = c.Caption ?? "", Style = style(9, false, "#6B6B6B", HAlign.Center) });
                return items;
            }
            case ChartKind.StatCards:
            {
                var n = Math.Min(data.Count, 6);
                var cw = (w - (n - 1) * 6) / n;
                for (var i = 0; i < n; i++)
                {
                    var x = i * (cw + 6);
                    items.Add(new BoxPrim { X = x, Y = top, W = cw, H = ch, Fill = "#FFFFFF", Stroke = Col(i), StrokeWidth = 1, Radius = 5 });
                    items.Add(new BoxPrim { X = x, Y = top, W = cw, H = 4, Fill = Col(i), Radius = 2 });
                    items.Add(new TextPrim { X = x + 3, Y = top + 6, W = cw - 6, H = ch * 0.5f - 6, Text = fmt(data[i].V1), Style = style(Math.Clamp(ch * 0.25f, 9, 26), true, Col(i), HAlign.Center) });
                    items.Add(new TextPrim { X = x + 3, Y = top + ch * 0.55f, W = cw - 6, H = ch * 0.42f, Text = data[i].Label, Style = style(8, false, "#1E1F22", HAlign.Center) with { MaxLines = 2 } });
                }
                return items;
            }
            case ChartKind.Pie:
            {
                var total = (double)data.Sum(d => Math.Max(0, d.V1));
                var legendW = c.ShowLegend ? Math.Min(w * 0.45f, 160) : 0;
                var size = Math.Min(w - legendW - 6, ch);
                var r = size / 2; var cx = r; var cy = r;
                var svg = new StringBuilder($"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {F(size)} {F(size)}'>");
                double a0 = -Math.PI / 2;
                for (var i = 0; i < data.Count; i++)
                {
                    var frac = total <= 0 ? 0 : (double)Math.Max(0, data[i].V1) / total;
                    if (frac <= 0) continue;
                    if (frac >= 0.9999) { svg.Append($"<circle cx='{F(cx)}' cy='{F(cy)}' r='{F(r)}' fill='{Col(i)}'/>"); break; }
                    var a1 = a0 + frac * 2 * Math.PI;
                    var large = frac > 0.5 ? 1 : 0;
                    svg.Append($"<path d='M{F(cx)} {F(cy)} L{F(cx + r * Math.Cos(a0))} {F(cy + r * Math.Sin(a0))} A{F(r)} {F(r)} 0 {large} 1 {F(cx + r * Math.Cos(a1))} {F(cy + r * Math.Sin(a1))} Z' fill='{Col(i)}' stroke='#FFFFFF' stroke-width='0.8'/>");
                    a0 = a1;
                }
                svg.Append("</svg>");
                items.Add(new SvgPrim { X = w - size, Y = top + (ch - size) / 2, W = size, H = size, Svg = svg.ToString() });
                if (c.ShowLegend)
                {
                    var lh = Math.Min(14f, ch / Math.Max(1, data.Count));
                    for (var i = 0; i < data.Count; i++)
                    {
                        var y = top + i * lh;
                        var pct = total <= 0 ? 0 : (double)data[i].V1 / total * 100;
                        items.Add(new BoxPrim { X = legendW - 8, Y = y + lh / 2 - 3, W = 6, H = 6, Fill = Col(i) });
                        items.Add(new TextPrim { X = 0, Y = y, W = legendW - 11, H = lh, Text = $"{data[i].Label}: {fmt(data[i].V1)} ({pct:0.#}%)", Style = style(Math.Min(8, lh * 0.6f), false, "#1E1F22", HAlign.Start) with { Wrap = false } });
                    }
                }
                return items;
            }
            default:
            {
                // bar / comparison / line / area share axes
                const float labelH = 22, valueH = 10;
                var plotTop = top + (c.ShowValues ? valueH : 2);
                var plotH = Math.Max(10, ch - labelH - (c.ShowValues ? valueH : 2));
                var max = (double)data.Max(d => Math.Max(d.V1, d.V2 ?? 0));
                if (max <= 0) max = 1;
                var n = data.Count;
                var slot = w / n;
                items.Add(new LinePrim { X = 0, Y = plotTop + plotH, W = w, H = 0, Stroke = "#9A9A9A", StrokeWidth = 0.6f });
                if (c.Kind is ChartKind.Line or ChartKind.Area)
                {
                    var pts = data.Select((d, i) => (X: slot * i + slot / 2, Y: plotTop + plotH - (float)((double)d.V1 / max * plotH))).ToList();
                    var svg = new StringBuilder($"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {F(w)} {F(plotH + 4)}'>");
                    var poly = string.Join(" ", pts.Select(p => $"{F(p.X)},{F(p.Y - plotTop + 2)}"));
                    if (c.Kind == ChartKind.Area) svg.Append($"<polygon points='{F(pts[0].X)},{F(plotH + 2)} {poly} {F(pts[^1].X)},{F(plotH + 2)}' fill='{Col(0)}' fill-opacity='0.35'/>");
                    svg.Append($"<polyline points='{poly}' fill='none' stroke='{Col(0)}' stroke-width='1.6'/>");
                    foreach (var p in pts) svg.Append($"<circle cx='{F(p.X)}' cy='{F(p.Y - plotTop + 2)}' r='2' fill='{Col(1)}'/>");
                    svg.Append("</svg>");
                    items.Add(new SvgPrim { X = 0, Y = plotTop - 2, W = w, H = plotH + 4, Svg = svg.ToString() });
                    if (c.ShowValues) foreach (var (p, d) in pts.Zip(data)) items.Add(new TextPrim { X = p.X - slot / 2, Y = p.Y - valueH - 1, W = slot, H = valueH, Text = fmt(d.V1), Style = style(7, false, "#1E1F22", HAlign.Center) with { Wrap = false } });
                }
                else
                {
                    var series = c.Kind == ChartKind.Comparison && data.Any(d => d.V2 is not null) ? 2 : 1;
                    var bw = slot * 0.7f / series;
                    for (var i = 0; i < n; i++)
                        for (var sIdx = 0; sIdx < series; sIdx++)
                        {
                            var v = sIdx == 0 ? data[i].V1 : data[i].V2 ?? 0;
                            var bh = (float)((double)v / max * plotH);
                            var x = slot * i + slot * 0.15f + sIdx * bw;
                            items.Add(new BoxPrim { X = x, Y = plotTop + plotH - bh, W = bw, H = Math.Max(0.5f, bh), Fill = series == 1 ? Col(i % 1 == 0 ? 0 : i) : Col(sIdx) });
                            if (c.ShowValues) items.Add(new TextPrim { X = x - 6, Y = plotTop + plotH - bh - valueH, W = bw + 12, H = valueH, Text = fmt(v), Style = style(6.5f, false, "#1E1F22", HAlign.Center) with { Wrap = false } });
                        }
                }
                for (var i = 0; i < n; i++)
                    items.Add(new TextPrim { X = slot * i, Y = plotTop + plotH + 2, W = slot, H = labelH - 2, Text = data[i].Label, Style = style(7, false, "#1E1F22", HAlign.Center) with { MaxLines = 2 }, VAlign = VAlign.Top });
                return items;
            }
        }
    }
}
