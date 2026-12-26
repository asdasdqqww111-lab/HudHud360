using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using HudHud360.Office.Formulas;
using HudHud360.Office.Sheets;

namespace HudHud360.App.Office;

/// <summary>
/// Builds a printable FixedDocument from <see cref="PrintLayout"/>: page size/orientation, margins, print area, fit to width,
/// repeated title rows, gridlines, cell styles, borders, real merged areas, conditional formats, header/footer and page numbers.
/// </summary>
public static class SheetPrinter
{
    private const double Px = 96.0 / 72.0;

    public static FixedDocument Build(Workbook wb, Sheet s, CultureInfo culture, out PrintPlan plan)
    {
        plan = PrintLayout.Paginate(s);
        var doc = new FixedDocument();
        var size = new Size(plan.PageWidthPt * Px, plan.PageHeightPt * Px);
        doc.DocumentPaginator.PageSize = size;
        foreach (var page in plan.Pages)
        {
            var fp = new FixedPage { Width = size.Width, Height = size.Height, Background = Brushes.White };
            DrawPage(wb, s, culture, plan, page, fp);
            var pc = new PageContent();
            ((System.Windows.Markup.IAddChild)pc).AddChild(fp);
            doc.Pages.Add(pc);
        }
        return doc;
    }

    private static void DrawPage(Workbook wb, Sheet s, CultureInfo culture, PrintPlan plan, PrintPage page, FixedPage fp)
    {
        var p = s.PageSetup;
        var sc = plan.Scale;
        var rtl = s.RightToLeft;
        var total = plan.Pages.Count;
        double left = plan.ContentLeft * Px, top = plan.ContentTop * Px, width = plan.ContentWidth * Px;

        void Text(string text, double x, double y, double w, TextAlignment align, double size = 10)
        {
            var tb = new TextBlock { Text = text, Width = w, TextAlignment = align, FontSize = size, Foreground = Brushes.Black, FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            FixedPage.SetLeft(tb, x); FixedPage.SetTop(tb, y);
            fp.Children.Add(tb);
        }
        if (!string.IsNullOrWhiteSpace(p.Header))
            Text(PrintLayout.Expand(p.Header, page.Number, total), left, (plan.ContentTop - PrintLayout.HeaderFooterReservePt) * Px, width, TextAlignment.Center);
        var footerY = (plan.PageHeightPt - p.MarginBottomMm * 72 / 25.4 - PrintLayout.HeaderFooterReservePt + 6) * Px;
        if (!string.IsNullOrWhiteSpace(p.Footer)) Text(PrintLayout.Expand(p.Footer, page.Number, total), left, footerY, width, TextAlignment.Center);
        if (p.PageNumbers) Text($"صفحة {page.Number} من {total}", left, footerY, width, TextAlignment.Right, 9);

        // geometry of this page
        var colX = new Dictionary<int, (double X, double W)>();
        var x = 0.0;
        foreach (var c in page.Cols) { var w = PrintLayout.ColWidthPt(s, c) * sc * Px; colX[c] = (x, w); x += w; }
        double MapX(double logical, double w) => rtl ? left + width - logical - w : left + logical;
        var rowY = new Dictionary<int, (double Y, double H)>();
        var y = 0.0;
        foreach (var r in page.RepeatRows.Concat(page.Rows)) { var h = PrintLayout.RowHeightPt(s, r) * sc * Px; rowY[r] = (y, h); y += h; }

        var grid = new Pen(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), 0.6); grid.Freeze();
        var visual = new DrawingVisual();
        var host = new Canvas { Width = fp.Width, Height = fp.Height };
        var cellsLayer = new List<UIElement>();
        using (var dc = visual.RenderOpen())
        {
            foreach (var r in rowY.Keys)
                foreach (var c in page.Cols)
                {
                    var cr = new CellRef(r, c);
                    var merge = s.MergeAt(cr);
                    if (merge is { } m && m.TopLeft != cr && rowY.ContainsKey(m.Top) && colX.ContainsKey(m.Left)) continue; // drawn by the top-left cell
                    var (cx, cw) = colX[c]; var (cy, ch) = rowY[r];
                    if (merge is { } mm && mm.TopLeft == cr)
                    {   // span over the part of the merge that is on this page
                        cw = page.Cols.Where(k => k >= mm.Left && k <= mm.Right).Sum(k => colX[k].W);
                        ch = rowY.Keys.Where(k => k >= mm.Top && k <= mm.Bottom).Sum(k => rowY[k].H);
                    }
                    var rect = new Rect(MapX(cx, cw), top + cy, cw, ch);
                    var cell = s.Get(cr);
                    var st = wb.EffectiveStyle(s, cr);
                    if (st?.Fill is { } fill && Brush(fill) is { } fb) dc.DrawRectangle(fb, null, rect);
                    if (p.Gridlines) dc.DrawRectangle(null, grid, rect);
                    if (!string.IsNullOrEmpty(st?.Border)) DrawBorders(dc, rect, st!, rtl);
                    if (cell?.Value is null) continue;
                    var text = Workbook.Display(cell.Value, st, culture);
                    if (text.Length == 0) continue;
                    var isNum = cell.Value is double;
                    var tb = new TextBlock
                    {
                        Text = text, MaxWidth = st?.Wrap == true ? Math.Max(1, rect.Width - 4) : double.PositiveInfinity,
                        FontSize = (st?.FontSize ?? 11) * sc * Px * 0.95,
                        FontWeight = st?.Bold == true ? FontWeights.Bold : FontWeights.Normal,
                        FontStyle = st?.Italic == true ? FontStyles.Italic : FontStyles.Normal,
                        Foreground = cell.Value is FormulaError ? Brushes.Firebrick : st?.Color is { } col && Brush(col) is { } cb ? cb : Brushes.Black,
                        TextWrapping = st?.Wrap == true ? TextWrapping.Wrap : TextWrapping.NoWrap,
                        FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                        TextAlignment = st?.Align switch { "center" => TextAlignment.Center, "start" => TextAlignment.Left, "end" => TextAlignment.Right, _ => isNum ? (rtl ? TextAlignment.Left : TextAlignment.Right) : TextAlignment.Left }
                    };
                    if (st?.Underline == true || st?.Strike == true)
                    {
                        var deco = new TextDecorationCollection();
                        if (st.Underline) deco.Add(TextDecorations.Underline);
                        if (st.Strike) deco.Add(TextDecorations.Strikethrough);
                        tb.TextDecorations = deco;
                    }
                    // Print coordinates are fixed by the workbook. Measure the whole
                    // glyph run and fit uniformly without changing the stored sheet.
                    var bounds = new Size(Math.Max(1, rect.Width - 4), Math.Max(1, rect.Height - 2));
                    var box = new Viewbox { Child = tb, StretchDirection = StretchDirection.DownOnly,
                        Stretch = Stretch.Uniform, MaxWidth = bounds.Width, MaxHeight = bounds.Height };
                    box.Measure(bounds);
                    var spare = Math.Max(0, bounds.Width - box.DesiredSize.Width);
                    var dx = tb.TextAlignment == TextAlignment.Center ? spare / 2 : (tb.TextAlignment == TextAlignment.Right) != rtl ? spare : 0;
                    var dy = Math.Max(0, bounds.Height - box.DesiredSize.Height);
                    Canvas.SetLeft(box, rect.Left + 2 + dx);
                    Canvas.SetTop(box, rect.Top + 1 + (st?.VAlign switch { "top" => 0, "middle" => dy/2, _ => dy }));
                    cellsLayer.Add(box);
                }
        }
        host.Children.Add(new VisualHost(visual));
        foreach (var e in cellsLayer) host.Children.Add(e);
        fp.Children.Add(host);
    }

    private static void DrawBorders(DrawingContext dc, Rect r, CellStyle st, bool rtl)
    {
        var color = st.BorderColor is { } c && Brush(c) is { } b ? b : Brushes.Black;
        var pen = new Pen(color, Math.Max(1, st.BorderWeight)); pen.Freeze();
        var b0 = st.Border!;
        // S/E are logical sides: in RTL the start side is the visual right
        double startX = rtl ? r.Right : r.Left, endX = rtl ? r.Left : r.Right;
        if (b0.Contains('T')) dc.DrawLine(pen, r.TopLeft, r.TopRight);
        if (b0.Contains('B')) dc.DrawLine(pen, r.BottomLeft, r.BottomRight);
        if (b0.Contains('S')) dc.DrawLine(pen, new Point(startX, r.Top), new Point(startX, r.Bottom));
        if (b0.Contains('E')) dc.DrawLine(pen, new Point(endX, r.Top), new Point(endX, r.Bottom));
    }

    internal static Brush? Brush(string hex)
    {
        try { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
        catch (FormatException) { return null; }
    }

    /// <summary>Hosts a DrawingVisual inside a panel.</summary>
    private sealed class VisualHost : FrameworkElement
    {
        private readonly Visual _visual;
        public VisualHost(Visual visual) { _visual = visual; AddVisualChild(visual); }
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _visual;
    }
}
