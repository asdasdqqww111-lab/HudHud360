using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using HudHud360.Office.Documents;

namespace HudHud360.App.Office;

/// <summary>
/// Paginates a FlowDocument with the document's page setup and stamps the header, footer and
/// "page X of Y" numbers on every page. The result is a FixedDocument (vector, via VisualBrush)
/// used for both the on-screen preview and the printer, so what you preview is what prints.
/// </summary>
public sealed class HeaderFooterPaginator(DocumentPaginator inner, DocPageSetup page, bool rtl)
{
    private const double MmToPx = 96 / 25.4;

    public static string PageLabel(int number, int total) => $"صفحة {number} من {total}";

    public FixedDocument ToFixedDocument()
    {
        var (wPt, hPt) = page.SizePt();
        var size = new Size(wPt * 96 / 72, hPt * 96 / 72);
        inner.PageSize = size;
        inner.ComputePageCount();
        var total = inner.PageCount;
        var doc = new FixedDocument();
        doc.DocumentPaginator.PageSize = size;
        for (var i = 0; i < total; i++)
        {
            var dp = inner.GetPage(i);
            var fixedPage = new FixedPage { Width = size.Width, Height = size.Height, Background = Brushes.White };
            var body = new Rectangle { Width = size.Width, Height = size.Height, Fill = new VisualBrush(dp.Visual) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size), ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(size) } };
            fixedPage.Children.Add(body);
            var left = (rtl ? page.MarginEndMm : page.MarginStartMm) * MmToPx;
            var right = (rtl ? page.MarginStartMm : page.MarginEndMm) * MmToPx;
            var width = Math.Max(10, size.Width - left - right);
            if (!string.IsNullOrWhiteSpace(page.Header))
                Place(fixedPage, Label(page.Header!, width, TextAlignment.Center), left, Math.Max(4, page.MarginTopMm * MmToPx - 2));
            var footer = string.Join("    ", new[] { page.Footer, page.PageNumbers ? PageLabel(i + 1, total) : null }.Where(x => !string.IsNullOrWhiteSpace(x)));
            if (footer.Length > 0)
                Place(fixedPage, Label(footer, width, TextAlignment.Center), left, size.Height - page.MarginBottomMm * MmToPx - 18);
            var content = new PageContent();
            ((System.Windows.Markup.IAddChild)content).AddChild(fixedPage);
            doc.Pages.Add(content);
        }
        return doc;
    }

    private System.Windows.Controls.TextBlock Label(string text, double width, TextAlignment align) => new()
    {
        Text = text, MaxWidth = width, TextAlignment = align, FontSize = 12, Foreground = Brushes.DimGray,
        FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, TextWrapping = TextWrapping.Wrap,
        FontFamily = new FontFamily("Segoe UI"),
    };

    private static void Place(FixedPage p, UIElement e, double x, double y)
    {
        var width = ((FrameworkElement)e).MaxWidth;
        var box = new System.Windows.Controls.Viewbox { Child = e, MaxWidth = width, MaxHeight = 20,
            Stretch = Stretch.Uniform, StretchDirection = System.Windows.Controls.StretchDirection.DownOnly };
        box.Measure(new Size(width, 20));
        FixedPage.SetLeft(box, x + (width - box.DesiredSize.Width) / 2); FixedPage.SetTop(box, y);
        p.Children.Add(box);
    }
}
