using System.Text;
using HudHud360.Office.Documents;
using HudHud360.Reporting;

namespace HudHud360.Tests;

/// <summary>
/// QuestPDF "conflicting size constraints" hardening: oversized shapes, huge page margins,
/// ragged table rows, mismatched totals and zero/negative column widths must render (clamped)
/// instead of crashing the export with a layout exception.
/// </summary>
public sealed class PdfLayoutGuardTests
{
    private static void AssertPdf(byte[] pdf)
    {
        Assert.True(pdf.Length > 0);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public void Report_render_survives_zero_widths_and_mismatched_rows_and_totals()
    {
        var d = new ReportData { Title = "اختبار", SystemName = "نظام تجريبي", RightToLeft = true };
        d.Columns.Add(new ReportColumnInfo { Header = "أ", Width = 0 });
        d.Columns.Add(new ReportColumnInfo { Header = "ب", Width = -3 });
        d.Columns.Add(new ReportColumnInfo { Header = "ج", Width = 2 });
        var g = new ReportGroup();
        g.Rows.Add(["1"]);                // shorter than the column count
        g.Rows.Add(["1", "2", "3", "4"]); // longer than the column count
        g.Totals = ["9"];                 // shorter than the column count
        d.Groups.Add(g);
        d.GrandTotals = ["1", "2", "3", "4", "5"]; // longer than the column count
        AssertPdf(PdfRenderer.Render(d));
    }

    [Fact]
    public void Document_export_survives_oversized_shape_huge_margins_and_ragged_table()
    {
        var d = new DocModel { Title = "اختبار التخطيط", RightToLeft = true };
        d.Page.MarginTopMm = 90; d.Page.MarginBottomMm = 90; d.Page.MarginStartMm = 90; d.Page.MarginEndMm = 90;
        d.Page.PageNumbers = true;
        d.Blocks.Add(new DocBlock
        {
            Kind = BlockKind.Shape,
            Shape = new DocShape { Geometry = "rectangle", WidthPt = 5000, HeightPt = 9000, Fill = "#C00000", Text = "ضخم" }
        });
        d.Blocks.Add(new DocBlock
        {
            Kind = BlockKind.Table,
            Rows = [[[DocBlock.P("أ")]], [[DocBlock.P("أ"), DocBlock.P("ب")]]]
        });
        AssertPdf(DocumentPdfExporter.Export(d));
    }

    [Fact]
    public void Document_export_survives_zero_size_shape()
    {
        var d = new DocModel { Title = "أصفار" };
        d.Blocks.Add(new DocBlock
        {
            Kind = BlockKind.Shape,
            Shape = new DocShape { Geometry = "ellipse", WidthPt = 0, HeightPt = 0, Text = "" }
        });
        AssertPdf(DocumentPdfExporter.Export(d));
    }
}
