using System.Globalization;
using System.Windows;
using System.Windows.Media;
using HudHud360.App.Infrastructure;

namespace HudHud360.App.Controls;

public enum ChartKind { Bar, HorizontalBar, Line, Area, Pie, Donut, Funnel, Table }

public sealed record ChartPoint(string Label, double Value);

/// <summary>Lightweight chart renderer (no external libraries). Draws only the data it is given — never placeholder data.</summary>
public sealed class ChartControl : FrameworkElement
{
    private static readonly string[] Palette = ["#F5A623", "#4E9AF1", "#3FAE6A", "#E5604D", "#9B6BD6", "#F0A030", "#2BB5C4", "#D96C9C", "#8C9AA6", "#6FBF4A"];
    private List<ChartPoint> _points = [];
    public ChartKind Kind { get; set; } = ChartKind.Bar;
    public string? Title { get; set; }
    public string EmptyText { get; set; } = "لا توجد بيانات لعرضها";

    public ChartControl() { ClipToBounds = true; FlowDirection = FlowDirection.LeftToRight; }

    public void SetData(IEnumerable<ChartPoint> points)
    {
        _points = points.ToList();
        InvalidateMeasure();
        InvalidateVisual();
    }

    // The runtime chart is scrollable. Reserve enough room for the actual
    // shaped text instead of cutting Unicode strings at a character count.
    protected override Size MeasureOverride(Size space)
    {
        var title = Txt(Title ?? "", 14, TextBrush, true);
        var width = Math.Max(280, title.Width + 22);
        var height = title.Height + 24;
        var n = _points.Count;
        if (n == 0) return new Size(Math.Max(width, Txt(EmptyText,13,MutedBrush).Width+18),height+80);
        var label = _points.Max(p=>Txt(p.Label,12,TextBrush).Width) + 14;
        var value = _points.Max(p=>Txt(Num(p.Value),12,TextBrush,true).Width) + 16;
        var line = _points.Max(p=>Txt(p.Label,12,TextBrush).Height) + 8;
        return Kind switch
        {
            ChartKind.Bar or ChartKind.Area or ChartKind.Line => new Size(Math.Max(width, n * Math.Max(62,Math.Max(label,value))+value+24), height+200),
            ChartKind.Pie or ChartKind.Donut => new Size(Math.Max(width,label+300),height+Math.Max(180,n*line)),
            ChartKind.HorizontalBar or ChartKind.Table => new Size(Math.Max(width,label+value+160),height+Math.Max(120,n*line)),
            _ => new Size(Math.Max(width,label+value+100),height+Math.Max(140,n*line))
        };
    }

    public static ChartKind Parse(string? s) => Enum.TryParse<ChartKind>(s, true, out var k) ? k : s?.ToLowerInvariant() switch
    {
        "column" => ChartKind.Bar, "hbar" => ChartKind.HorizontalBar, "doughnut" => ChartKind.Donut, _ => ChartKind.Bar
    };

    private static Brush Fill(int i) => ThemeService.Brush(Palette[i % Palette.Length], Colors.Goldenrod);
    private Brush TextBrush => TryFindResource("Hh.Text") as Brush ?? ThemeService.Brush("#1B1D21", System.Windows.Media.Colors.Black);
    private Brush MutedBrush => TryFindResource("Hh.Muted") as Brush ?? Brushes.Gray;
    private Brush GridBrush => TryFindResource("Hh.Border") as Brush ?? Brushes.LightGray;

    private FormattedText Txt(string s, double size, Brush b, bool bold = false) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.RightToLeft, new Typeface(TryFindResource("Hh.Font") as FontFamily ?? Ui.InterfaceFont(), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), Math.Max(size, Ui.MinFontSize), b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    public static string Num(double v) => Math.Abs(v) >= 1_000_000 ? (v / 1_000_000).ToString("0.#", CultureInfo.InvariantCulture) + "م" : Math.Abs(v) >= 10_000 ? (v / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "ألف" : v.ToString("#,0.##", CultureInfo.InvariantCulture);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 40 || h < 40) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        var top = 4.0;
        if (!string.IsNullOrWhiteSpace(Title)) { var t = Txt(Title, 14, TextBrush, true); dc.DrawText(t, new Point(w - t.Width - 6, 2)); top = t.Height + 8; }
        var area = new Rect(6, top, w - 12, h - top - 6);
        if (_points.Count == 0) { var e = Txt(EmptyText, 13, MutedBrush); dc.DrawText(e, new Point((w - e.Width) / 2, (h - e.Height) / 2)); return; }
        switch (Kind)
        {
            case ChartKind.Pie or ChartKind.Donut: DrawPie(dc, area, Kind == ChartKind.Donut); break;
            case ChartKind.HorizontalBar: DrawHBar(dc, area); break;
            case ChartKind.Funnel: DrawFunnel(dc, area); break;
            case ChartKind.Table: DrawTable(dc, area); break;
            default: DrawAxes(dc, area); break;
        }
    }

    private void DrawAxes(DrawingContext dc, Rect a)
    {
        var max = Math.Max(_points.Max(p => p.Value), 0); var min = Math.Min(_points.Min(p => p.Value), 0);
        if (max - min < 1e-9) max = min + 1;
        var labelH = _points.Max(p => Txt(p.Label,12,MutedBrush).Height) + 6;
        var axisW = Math.Max(44, Enumerable.Range(0,5).Max(i=>Txt(Num(min+(max-min)*i/4),12,MutedBrush).Width)+10);
        var plot = new Rect(a.Left + axisW, a.Top + 24, Math.Max(10, a.Width - axisW - 4), Math.Max(10, a.Height - labelH - 28));
        var pen = new Pen(GridBrush, 0.6);
        for (var i = 0; i <= 4; i++)
        {
            var v = min + (max - min) * i / 4; var y = plot.Bottom - plot.Height * i / 4;
            dc.DrawLine(pen, new Point(plot.Left, y), new Point(plot.Right, y));
            var t = Txt(Num(v), 10, MutedBrush); dc.DrawText(t, new Point(plot.Left - t.Width - 4, y - t.Height / 2));
        }
        double Y(double v) => plot.Bottom - (v - min) / (max - min) * plot.Height;
        var n = _points.Count; var slot = plot.Width / n;
        var step = Math.Max(1, (int)Math.Ceiling(n * 60 / plot.Width));
        for (var i = 0; i < n; i += step)
        {
            var t = Txt(_points[i].Label, 10, MutedBrush);
            dc.DrawText(t, new Point(plot.Left + slot * i + (slot - t.Width) / 2, plot.Bottom + 3));
        }
        if (Kind == ChartKind.Bar)
        {
            var bw = Math.Max(2, slot * 0.62);
            for (var i = 0; i < n; i++)
            {
                var x = plot.Left + slot * i + (slot - bw) / 2; var y0 = Y(0); var y1 = Y(_points[i].Value);
                dc.DrawRoundedRectangle(Fill(0), null, new Rect(x, Math.Min(y0, y1), bw, Math.Max(1, Math.Abs(y1 - y0))), 2, 2);
                if (n <= 16) { var t = Txt(Num(_points[i].Value), 10, TextBrush); dc.DrawText(t, new Point(x + (bw - t.Width) / 2, Math.Min(y0, y1) - t.Height)); }
            }
            return;
        }
        var pts = _points.Select((p, i) => new Point(plot.Left + slot * i + slot / 2, Y(p.Value))).ToList();
        if (Kind == ChartKind.Area && pts.Count > 0)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(pts[0].X, Y(0)), true, true);
                foreach (var p in pts) c.LineTo(p, true, false);
                c.LineTo(new Point(pts[^1].X, Y(0)), true, false);
            }
            var fill = Fill(1).Clone(); fill.Opacity = 0.3;
            dc.DrawGeometry(fill, null, g);
        }
        var line = new Pen(Fill(1), 2.2) { LineJoin = PenLineJoin.Round };
        for (var i = 1; i < pts.Count; i++) dc.DrawLine(line, pts[i - 1], pts[i]);
        foreach (var p in pts) dc.DrawEllipse(Fill(1), null, p, 3, 3);
    }

    private void DrawHBar(DrawingContext dc, Rect a)
    {
        var max = Math.Max(_points.Max(p => Math.Abs(p.Value)), 1e-9);
        var n = _points.Count; var rowH = a.Height / n;
        var labelW = _points.Max(p=>Txt(p.Label,12,TextBrush).Width)+10;
        var valueW = _points.Max(p=>Txt(Num(p.Value),12,MutedBrush).Width)+10;
        for (var i = 0; i < n; i++)
        {
            var y = a.Top + i * rowH;
            var t = Txt(_points[i].Label, 11, TextBrush);
            dc.DrawText(t, new Point(a.Right - t.Width, y + (rowH - t.Height) / 2));
            var bw = Math.Max(1, a.Width - labelW - valueW) * Math.Abs(_points[i].Value) / max;
            var x = a.Right - labelW - bw;
            dc.DrawRoundedRectangle(Fill(i), null, new Rect(x, y + rowH * 0.18, Math.Max(1, bw), rowH * 0.64), 2, 2);
            var v = Txt(Num(_points[i].Value), 10, MutedBrush); dc.DrawText(v, new Point(x - v.Width - 4, y + (rowH - v.Height) / 2));
        }
    }

    private void DrawPie(DrawingContext dc, Rect a, bool donut)
    {
        var total = _points.Sum(p => Math.Max(0, p.Value));
        if (total <= 0) { var e = Txt(EmptyText, 13, MutedBrush); dc.DrawText(e, new Point(a.Left + (a.Width - e.Width) / 2, a.Top + a.Height / 2)); return; }
        var legendW = _points.Max(p=>Txt(p.Label + " (100.0%)",12,TextBrush).Width)+26;
        var r = Math.Max(10, Math.Min(a.Width - legendW - 10, a.Height) / 2 - 4);
        var c = new Point(a.Left + r + 6, a.Top + a.Height / 2);
        var angle = -90.0;
        for (var i = 0; i < _points.Count; i++)
        {
            var sweep = 360 * Math.Max(0, _points[i].Value) / total;
            if (sweep <= 0) continue;
            dc.DrawGeometry(Fill(i), new Pen(TryFindResource("Hh.Surface") as Brush ?? ThemeService.Brush("#FFFFFF", System.Windows.Media.Colors.White), 1.5), Slice(c, r, angle, Math.Min(sweep, 359.99)));
            angle += sweep;
        }
        if (donut)
        {
            dc.DrawEllipse(TryFindResource("Hh.Surface") as Brush ?? ThemeService.Brush("#FFFFFF", System.Windows.Media.Colors.White), null, c, r * 0.58, r * 0.58);
            var t = Txt(Num(total), 15, TextBrush, true); dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));
        }
        var ly = a.Top + 4;
        for (var i = 0; i < _points.Count; i++)
        {
            dc.DrawRectangle(Fill(i), null, new Rect(a.Right - 12, ly + 3, 10, 10));
            var pct = 100 * Math.Max(0, _points[i].Value) / total;
            var t = Txt($"{_points[i].Label} ({pct:0.#}%)", 11, TextBrush);
            dc.DrawText(t, new Point(a.Right - 18 - t.Width, ly));
            ly += t.Height + 5;
        }
    }

    private static Geometry Slice(Point c, double r, double startDeg, double sweepDeg)
    {
        Point P(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(c, true, true);
            ctx.LineTo(P(startDeg), true, false);
            ctx.ArcTo(P(startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    private void DrawFunnel(DrawingContext dc, Rect a)
    {
        var max = Math.Max(_points.Max(p => p.Value), 1e-9); var n = _points.Count; var rowH = a.Height / n;
        for (var i = 0; i < n; i++)
        {
            var bw = Math.Max(20, a.Width * 0.9 * _points[i].Value / max);
            var rect = new Rect(a.Left + (a.Width - bw) / 2, a.Top + i * rowH + 2, bw, Math.Max(4, rowH - 4));
            dc.DrawRoundedRectangle(Fill(i), null, rect, 3, 3);
            var t = Txt($"{_points[i].Label}: {Num(_points[i].Value)}", 12, ThemeService.OnColor(Fill(i)));
            if (t.Width + 8 > rect.Width)
            {
                dc.DrawRoundedRectangle(TryFindResource("Hh.Surface") as Brush ?? ThemeService.Brush("#FFFFFF", System.Windows.Media.Colors.White), null,
                    new Rect(a.Left + (a.Width-t.Width)/2-3, rect.Top+(rect.Height-t.Height)/2, t.Width+6, t.Height),2,2);
                t.SetForegroundBrush(TextBrush);
            }
            dc.DrawText(t, new Point(rect.Left + (rect.Width - t.Width) / 2, rect.Top + (rect.Height - t.Height) / 2));
        }
    }

    private void DrawTable(DrawingContext dc, Rect a)
    {
        var y = a.Top;
        foreach (var p in _points)
        {
            var l = Txt(p.Label, 12, TextBrush); var v = Txt(Num(p.Value), 12, TextBrush, true);
            dc.DrawText(l, new Point(a.Right - l.Width, y)); dc.DrawText(v, new Point(a.Left, y));
            y += Math.Max(l.Height, v.Height) + 6; dc.DrawLine(new Pen(GridBrush, 0.5), new Point(a.Left, y - 2), new Point(a.Right, y - 2));
        }
    }

}
