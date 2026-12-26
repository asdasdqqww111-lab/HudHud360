using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HudHud360.App.Infrastructure;
using HudHud360.Office.Sheets;

namespace HudHud360.App.Office;

/// <summary>
/// Draws a spreadsheet chart (column, bar, line, area, pie, scatter) directly with WPF drawing primitives
/// from <see cref="ChartData"/> computed by the workbook. No third-party charting library.
/// </summary>
public sealed class SheetChartView : FrameworkElement
{
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0x2F, 0x6F, 0xB3), Color.FromRgb(0xE0, 0x7B, 0x24), Color.FromRgb(0x3C, 0x9D, 0x5D), Color.FromRgb(0xC0, 0x39, 0x2B),
        Color.FromRgb(0x8E, 0x5B, 0xB5), Color.FromRgb(0x16, 0xA0, 0x85), Color.FromRgb(0xD4, 0xA0, 0x17), Color.FromRgb(0x7F, 0x8C, 0x8D)
    ];

    public ChartKind Kind { get; set; }
    public string? ChartTitle { get; set; }
    public ChartData? Data { get; set; }
    public CultureInfo Culture { get; set; } = CultureInfo.InvariantCulture;
    public bool RightToLeft { get; set; } = true;

    public static Brush BrushAt(int i) { var b = new SolidColorBrush(Palette[i % Palette.Length]); b.Freeze(); return b; }

    private FormattedText Txt(string s, double size, Brush brush, bool bold = false) =>
        new(s, CultureInfo.CurrentUICulture, RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            new Typeface(TryFindResource("Hh.Font") as FontFamily ?? Ui.InterfaceFont(), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            Math.Max(size, Infrastructure.Ui.MinFontSize), brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 80 || h < 80) return;
        dc.DrawRectangle(Brushes.White, new Pen(Brushes.LightGray, 1), new Rect(0, 0, w, h));
        var text = Brushes.Black;
        double top = 8;
        if (!string.IsNullOrWhiteSpace(ChartTitle))
        {
            var t = Txt(ChartTitle!, 15, text, true);
            t.MaxTextWidth = Math.Max(1, w - 16);
            t.TextAlignment = TextAlignment.Center;
            dc.DrawText(t, new Point(8, top));
            top += t.Height + 6;
        }
        if (Data is null || Data.Series.Count == 0 || Data.Categories.Count == 0)
        {
            var t = Txt("لا توجد بيانات رقمية في النطاق المحدد.", 13, Brushes.DimGray);
            dc.DrawText(t, new Point((w - t.Width) / 2 + (RightToLeft ? t.Width : 0), h / 2));
            return;
        }
        // legend at the bottom
        double legendH = 22;
        var lx = 12.0;
        for (var i = 0; i < (Kind == ChartKind.Pie ? Math.Min(Data.Categories.Count, 12) : Data.Series.Count); i++)
        {
            var name = Kind == ChartKind.Pie ? Data.Categories[i] : Data.Series[i].Name;
            var t = Txt(name, 11, text);
            if (lx + t.Width + 26 > w) break;
            dc.DrawRectangle(BrushAt(i), null, new Rect(lx, h - legendH + 5, 12, 12));
            dc.DrawText(t, new Point(lx + 16 + (RightToLeft ? t.Width : 0), h - legendH + 3));
            lx += t.Width + 30;
        }
        var plot = new Rect(56, top + 4, Math.Max(10, w - 72), Math.Max(10, h - top - legendH - 34));
        if (Kind == ChartKind.Pie) { DrawPie(dc, plot); return; }
        DrawAxes(dc, plot, text);
    }

    private void DrawPie(DrawingContext dc, Rect plot)
    {
        var values = Data!.Series[0].Values.Select(v => v is > 0 ? v.Value : 0).ToArray();
        var total = values.Sum();
        if (total <= 0) return;
        var r = Math.Min(plot.Width, plot.Height) / 2;
        var c = new Point(plot.Left + plot.Width / 2, plot.Top + plot.Height / 2);
        double angle = -90;
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] <= 0) continue;
            var sweep = values[i] / total * 360;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(c, true, true);
                ctx.LineTo(At(c, r, angle), true, false);
                ctx.ArcTo(At(c, r, angle + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(BrushAt(i), new Pen(Brushes.White, 1.5), g);
            if (sweep > 12)
            {
                var label = Txt((values[i] / total).ToString("P0", Culture), 12, ThemeService.OnColor(BrushAt(i)), true);
                var p = At(c, r * 0.65, angle + sweep / 2);
                dc.DrawText(label, new Point(p.X - label.Width / 2 + (RightToLeft ? label.Width : 0), p.Y - label.Height / 2));
            }
            angle += sweep;
        }
        static Point At(Point c, double r, double deg) { var a = deg * Math.PI / 180; return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); }
    }

    private void DrawAxes(DrawingContext dc, Rect plot, Brush text)
    {
        var d = Data!;
        var all = d.Series.SelectMany(s => s.Values).Where(v => v.HasValue).Select(v => v!.Value).ToList();
        if (all.Count == 0) return;
        double min = Math.Min(0, all.Min()), max = Math.Max(0, all.Max());
        if (max == min) max = min + 1;
        var (lo, hi, step) = NiceScale(min, max);
        var horizontal = Kind == ChartKind.Bar;
        var grid = new Pen(new SolidColorBrush(Color.FromRgb(0xE5, 0xE5, 0xE5)), 1); grid.Freeze();
        var axis = new Pen(Brushes.Gray, 1); axis.Freeze();
        // value gridlines + labels
        for (var v = lo; v <= hi + step / 2; v += step)
        {
            var label = Txt(v.ToString("#,##0.##", Culture), 10, Brushes.DimGray);
            if (horizontal)
            {
                var x = plot.Left + (v - lo) / (hi - lo) * plot.Width;
                dc.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
                dc.DrawText(label, new Point(x - label.Width / 2 + (RightToLeft ? label.Width : 0), plot.Bottom + 4));
            }
            else
            {
                var y = plot.Bottom - (v - lo) / (hi - lo) * plot.Height;
                dc.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
                dc.DrawText(label, new Point(plot.Left - 6 - label.Width + (RightToLeft ? label.Width : 0), y - label.Height / 2));
            }
        }
        dc.DrawLine(axis, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Bottom));
        dc.DrawLine(axis, new Point(plot.Left, plot.Top), new Point(plot.Left, plot.Bottom));

        var n = d.Categories.Count; var sc = d.Series.Count;
        double Val(double v) => horizontal ? plot.Left + (v - lo) / (hi - lo) * plot.Width : plot.Bottom - (v - lo) / (hi - lo) * plot.Height;
        var zero = Val(0);
        var slot = (horizontal ? plot.Height : plot.Width) / n;
        // category labels (thinned when crowded)
        var every = Math.Max(1, (int)Math.Ceiling(n * 40.0 / (horizontal ? plot.Height : plot.Width) / (horizontal ? 0.5 : 1)));
        for (var i = 0; i < n; i += every)
        {
            var label = Txt(d.Categories[i], 10, text);
            // Use the same index as the full category key below the plot when
            // a whole label cannot fit. Never cut an Arabic grapheme in half.
            if (label.Width > (horizontal ? 48 : Math.Max(20,slot*every-6)))
                label = Txt($"#{i+1}", 12, text);
            if (horizontal)
            {
                var y = plot.Top + slot * i + slot / 2;
                dc.DrawText(label, new Point(plot.Left - 6 - Math.Min(label.Width, 50) + (RightToLeft ? label.Width : 0), y - label.Height / 2));
            }
            else
            {
                var x = plot.Left + slot * i + slot / 2;
                dc.DrawText(label, new Point(x - label.Width / 2 + (RightToLeft ? label.Width : 0), plot.Bottom + 4));
            }
        }

        if (Kind is ChartKind.Column or ChartKind.Bar)
        {
            var bw = slot * 0.8 / sc;
            for (var s = 0; s < sc; s++)
                for (var i = 0; i < n; i++)
                {
                    if (d.Series[s].Values[i] is not { } v) continue;
                    var pos = slot * i + slot * 0.1 + bw * s;
                    var a = Val(v);
                    var rect = horizontal
                        ? new Rect(Math.Min(a, zero), plot.Top + pos, Math.Abs(a - zero), Math.Max(1, bw - 1))
                        : new Rect(plot.Left + pos, Math.Min(a, zero), Math.Max(1, bw - 1), Math.Abs(a - zero));
                    dc.DrawRectangle(BrushAt(s), null, rect);
                }
            return;
        }
        // scatter: X comes from numeric categories (first column); otherwise points are placed per category
        double[]? xs = null;
        if (Kind == ChartKind.Scatter)
        {
            var parsed = d.Categories.Select(c => double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) || double.TryParse(c, NumberStyles.Float, Culture, out x) ? x : double.NaN).ToArray();
            if (parsed.All(x => !double.IsNaN(x)) && parsed.Max() > parsed.Min())
            {
                var (xlo, xhi, _) = NiceScale(parsed.Min(), parsed.Max());
                xs = parsed.Select(x => plot.Left + (x - xlo) / (xhi - xlo) * plot.Width).ToArray();
            }
        }
        for (var s = 0; s < sc; s++)
        {
            var pts = new List<Point>();
            for (var i = 0; i < n; i++)
            {
                if (d.Series[s].Values[i] is not { } v) continue;
                var x = xs is not null ? xs[i] : plot.Left + slot * i + slot / 2;
                pts.Add(new Point(x, Val(v)));
            }
            if (pts.Count == 0) continue;
            var brush = BrushAt(s);
            var pen = new Pen(brush, 2); pen.Freeze();
            if (Kind == ChartKind.Area && pts.Count > 1)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(pts[0].X, zero), true, true);
                    foreach (var p in pts) ctx.LineTo(p, true, false);
                    ctx.LineTo(new Point(pts[^1].X, zero), true, false);
                }
                g.Freeze();
                var fill = new SolidColorBrush(Palette[s % Palette.Length]) { Opacity = 0.35 }; fill.Freeze();
                dc.DrawGeometry(fill, pen, g);
            }
            else if (Kind == ChartKind.Line)
                for (var i = 1; i < pts.Count; i++) dc.DrawLine(pen, pts[i - 1], pts[i]);
            if (Kind is ChartKind.Line or ChartKind.Scatter)
                foreach (var p in pts) dc.DrawEllipse(brush, null, p, 3.5, 3.5);
        }
    }


    private static (double Lo, double Hi, double Step) NiceScale(double min, double max)
    {
        var range = max - min;
        var raw = range / 5;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var norm = raw / mag;
        var step = (norm < 1.5 ? 1 : norm < 3 ? 2 : norm < 7 ? 5 : 10) * mag;
        return (Math.Floor(min / step) * step, Math.Ceiling(max / step) * step, step);
    }

    /// <summary>Renders the chart to a PNG file.</summary>
    public void SavePng(string path)
    {
        var bmp = new RenderTargetBitmap((int)Math.Max(1, ActualWidth), (int)Math.Max(1, ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(this);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = global::System.IO.File.Create(path);
        enc.Save(fs);
    }
}

/// <summary>Window that shows one chart of a sheet; it re-reads the data from the workbook on refresh.</summary>
public sealed class ChartWindow : HhWindow
{
    private readonly SheetChartView _view = new();

    public ChartWindow(Workbook wb, Sheet sheet, ChartDef chart, CultureInfo culture) : base("رسم بياني: " + (chart.Title ?? ChartDef.ArabicNames[chart.Kind]), 760, 520)
    {
        _view.Culture = culture;
        _view.RightToLeft = sheet.RightToLeft;
        var key = Ui.Text("", 13, wrap:true);
        var keyPanel = new Expander { Header = "تسميات الرسم كاملة", Content = new ScrollViewer
            { Content = key, MaxHeight = 160, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, Margin = new Thickness(10,4,10,8) };
        void Refresh()
        {
            _view.Kind = chart.Kind; _view.ChartTitle = chart.Title;
            _view.Data = wb.GetChartData(sheet, chart);
            var data = _view.Data;
            key.Text = string.Join("\n", data.Series.Select(s=>s.Name).Concat(data.Categories.Select((name,i)=>$"#{i+1}  {name}")));
            keyPanel.IsExpanded = data.Categories.Any(c => c.Length > 10) || data.Series.Count > 4;
            _view.InvalidateVisual();
        }
        var kind = new ComboBox { Width = 140 };
        foreach (var (k, l) in ChartDef.ArabicNames) kind.Items.Add(new ComboBoxItem { Content = l, Tag = k, IsSelected = k == chart.Kind });
        kind.SelectionChanged += (_, _) => { if (kind.SelectedItem is ComboBoxItem { Tag: ChartKind k }) { chart.Kind = k; Refresh(); } };
        var refresh = Ui.Btn("⟳ تحديث", Refresh, tooltip: "إعادة قراءة البيانات من الورقة");
        var png = Ui.Btn("🖼 حفظ كصورة", () => Ui.Run(() =>
        {
            var path = Ui.SaveFile("PNG (*.png)|*.png", (chart.Title ?? "chart") + ".png");
            if (path is not null) _view.SavePng(path);
        }, "حفظ الرسم"));
        var info = Ui.Text($"النطاق: {chart.Data}", 12, muted: true);
        info.VerticalAlignment = VerticalAlignment.Center; info.Margin = new Thickness(12, 0, 12, 0);
        var bar = Ui.Row(kind, refresh, png, info);
        bar.Margin = new Thickness(10, 8, 10, 6);
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        _view.Margin = new Thickness(10, 0, 10, 10);
        DockPanel.SetDock(keyPanel,Dock.Bottom);
        dock.Children.Add(keyPanel);
        dock.Children.Add(_view);
        Content = dock;
        Refresh();
        if (_view.Data?.Truncated == true) Loaded += (_, _) => Ui.Info($"البيانات كثيرة؛ عُرضت أول {ChartData.MaxPoints:N0} نقطة فقط.");
    }
}
