using System.IO.Compression;
using ClosedXML.Excel;
using HudHud360.Office.Formulas;
using HudHud360.Office.Sheets;

namespace HudHud360.Tests;

/// <summary>
/// XLSX compatibility: round trips through our exporter, and import of workbooks authored independently with ClosedXML
/// (the same OOXML structures Excel writes). Unsupported content must appear in the compatibility report.
/// </summary>
[Trait("Category", "CompatibilityTests")]
public class XlsxCompatibilityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hh-xlsx-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
    private string P(string name) => Path.Combine(_dir, name);
    private static CellRef R(string a) => CellRef.Parse(a);

    [Fact]
    public void Export_then_import_preserves_features()
    {
        var wb = new Workbook();
        var s = wb.Sheets[0];
        wb.Set(s, R("A1"), "المنتج"); wb.Set(s, R("B1"), "الكمية"); wb.Set(s, R("C1"), "السعر"); wb.Set(s, R("D1"), "الإجمالي");
        wb.Set(s, R("A2"), "قلم"); wb.Set(s, R("B2"), "3"); wb.Set(s, R("C2"), "2.5"); wb.Set(s, R("D2"), "=B2*C2");
        wb.Set(s, R("A3"), "دفتر"); wb.Set(s, R("B3"), "2"); wb.Set(s, R("C3"), "10"); wb.Set(s, R("D3"), "=B3*C3");
        wb.Set(s, R("D5"), "=SUMIFS(D2:D3,B2:B3,\">1\")");
        wb.SetStyle(s, R("A1"), new CellStyle { Bold = true, Fill = "#DDEBF7", Border = "TBSE", BorderColor = "#FF0000", Wrap = true, VAlign = "middle", FontSize = 14, Underline = true });
        wb.SetStyle(s, R("C2"), new CellStyle { Format = "N2" });
        wb.Merge(s, CellRange.Parse("F1:G1"));
        wb.SetRowsHidden(s, 6, 6, true);
        wb.SetColumnsHidden(s, 7, 7, true);
        s.ColumnWidths[0] = 25; s.RowHeights[0] = 30;
        wb.Freeze(s, 1, 1);
        wb.SetNote(s, R("A2"), "منتج شائع");
        wb.AddConditionalRule(s, new ConditionalRule { Range = CellRange.Parse("D2:D3"), Kind = CfKind.GreaterThan, Value1 = "10", Fill = "#FFC7CE" });
        wb.AddConditionalRule(s, new ConditionalRule { Range = CellRange.Parse("A2:A3"), Kind = CfKind.Duplicate, Color = "#9C0006" });
        wb.AddValidation(s, new ValidationRule { Range = CellRange.Parse("B2:B50"), Kind = ValidationKind.WholeNumber, Min = 0, Max = 1000, Message = "كمية غير صحيحة" });
        wb.AddValidation(s, new ValidationRule { Range = CellRange.Parse("E2:E50"), Kind = ValidationKind.List, Items = ["نعم", "لا"] });
        wb.SetFilter(s, CellRange.Parse("A1:D3"));
        s.PageSetup.Landscape = true; s.PageSetup.Paper = "A3"; s.PageSetup.RepeatRows = 1; s.PageSetup.PrintArea = CellRange.Parse("A1:D4");
        wb.AddChart(s, ChartKind.Column, CellRange.Parse("A1:B3"));
        var piv = wb.AddSheet("ملخص");
        wb.AddPivot(new PivotDef { SourceSheet = s.Name, Source = CellRange.Parse("A1:D3"), RowField = "المنتج", ValueField = "الإجمالي", TargetSheet = piv.Name });

        var rep = WorkbookIO.ExportXlsx(wb, P("rt.xlsx"));
        Assert.Contains(rep.Warnings, w => w.Contains("رسم بياني"));
        Assert.Contains(rep.Warnings, w => w.Contains("محوري"));

        var back = WorkbookIO.ImportXlsx(P("rt.xlsx"), out var irep);
        var t = back.Sheets[0];
        Assert.Equal(2, back.Sheets.Count);
        Assert.Equal("=B2*C2", back.GetInput(t, R("D2")));
        Assert.Equal(7.5, back.GetValue(t, R("D2")));
        Assert.Equal("=SUMIFS(D2:D3,B2:B3,\">1\")", back.GetInput(t, R("D5")));
        Assert.Equal(27.5, back.GetValue(t, R("D5")));
        var st = t.Get(R("A1"))!.Style!;
        Assert.True(st.Bold && st.Wrap && st.Underline);
        Assert.Equal("#DDEBF7", st.Fill);
        Assert.Equal("BEST", string.Concat(st.Border!.Order()));
        Assert.Equal("#FF0000", st.BorderColor);
        Assert.Equal("middle", st.VAlign);
        Assert.Equal(14, st.FontSize);
        Assert.Equal("#,##0.00", t.Get(R("C2"))!.Style!.Format);
        Assert.Equal(CellRange.Parse("F1:G1"), Assert.Single(t.Merges));
        Assert.Contains(6, t.HiddenRows);
        Assert.Contains(7, t.HiddenCols);
        Assert.Equal(25, t.ColumnWidths[0], 1);
        Assert.Equal(30, t.RowHeights[0], 1);
        Assert.Equal((1, 1), (t.FrozenRows, t.FrozenCols));
        Assert.Equal("منتج شائع", t.Get(R("A2"))!.Note);
        Assert.Equal(2, t.ConditionalRules.Count);
        Assert.Contains(t.ConditionalRules, r => r.Kind == CfKind.GreaterThan && r.Value1 == "10" && r.Fill == "#FFC7CE");
        Assert.Contains(t.ConditionalRules, r => r.Kind == CfKind.Duplicate);
        var whole = Assert.Single(t.Validations, v => v.Kind == ValidationKind.WholeNumber);
        Assert.Equal((0d, 1000d), (whole.Min, whole.Max));
        Assert.Equal("كمية غير صحيحة", whole.Message);
        Assert.Equal(["نعم", "لا"], Assert.Single(t.Validations, v => v.Kind == ValidationKind.List).Items);
        Assert.Equal(CellRange.Parse("A1:D3"), t.Filter!.Range);
        Assert.True(t.PageSetup.Landscape);
        Assert.Equal("A3", t.PageSetup.Paper);
        Assert.Equal(1, t.PageSetup.RepeatRows);
        Assert.Equal(CellRange.Parse("A1:D4"), t.PageSetup.PrintArea);
        Assert.True(t.PageSetup.PageNumbers);
        Assert.Throws<CellValidationException>(() => back.Set(t, R("B2"), "-1"));
        Assert.Empty(irep.Warnings);
    }

    [Fact]
    public void Import_of_independently_authored_workbook_maps_formats_and_reports_gaps()
    {
        var path = P("authored.xlsx");
        using (var x = new XLWorkbook())
        {
            var ws = x.AddWorksheet("Sales");
            ws.Cell("A1").Value = "Date"; ws.Cell("B1").Value = "Amount"; ws.Cell("C1").Value = "Rate";
            ws.Cell("A2").Value = new DateTime(2026, 3, 15); ws.Cell("A2").Style.NumberFormat.Format = "dd/mm/yyyy";
            ws.Cell("B2").Value = 1234.5; ws.Cell("B2").Style.NumberFormat.NumberFormatId = 4;
            ws.Cell("C2").Value = 0.125; ws.Cell("C2").Style.NumberFormat.Format = "0.0%";
            ws.Cell("D2").FormulaA1 = "_xlfn.CONCAT(\"x\",B2)";
            ws.Cell("E2").FormulaA1 = "_xlfn.XLOOKUP(1,B2:B3,C2:C3)";
            ws.Cell("F2").Value = "=1+1";
            ws.Cell("G2").Value = "123"; // number stored as text stays text
            ws.Range("A5:C5").Merge();
            ws.Row(7).Hide();
            ws.SheetView.FreezeRows(1);
            ws.Range("B2:B9").AddConditionalFormat().WhenGreaterThan(1000).Fill.SetBackgroundColor(XLColor.FromHtml("#FFEB9C"));
            ws.Range("C2:C9").AddConditionalFormat().ColorScale().LowestValue(XLColor.Red).HighestValue(XLColor.Green);
            ws.Range("H2:H9").CreateDataValidation().List(ws.Range("J1:J3"));
            ws.Cell("J1").Value = "أ"; ws.Cell("J2").Value = "ب"; ws.Cell("J3").Value = "ج";
            ws.Range("I2:I9").CreateDataValidation().Decimal.GreaterThan(0);
            ws.Cell("B2").CreateComment().AddText("مراجعة");
            x.DefinedNames.Add("TaxRate", ws.Range("C2"));
            var hidden = x.AddWorksheet("Bad!Name");
            hidden.Visibility = XLWorksheetVisibility.Hidden;
            hidden.Cell("A1").Value = 1;
            x.SaveAs(path);
        }
        // a chart part as Excel would add it (ClosedXML cannot author charts)
        using (var z = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            using var w = new StreamWriter(z.CreateEntry("xl/charts/chart1.xml").Open());
            w.Write("<?xml version=\"1.0\"?><c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\"/>");
        }

        var wb = WorkbookIO.ImportXlsx(path, out var rep);
        var s = wb.Sheets[0];
        Assert.Equal(46096d, wb.GetValue(s, R("A2")));
        Assert.Equal("dd/MM/yyyy", s.Get(R("A2"))!.Style!.Format);
        Assert.Equal("15/03/2026", Workbook.Display(wb.GetValue(s, R("A2")), s.Get(R("A2"))!.Style, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("#,##0.00", s.Get(R("B2"))!.Style!.Format);
        Assert.Equal("0.0%", s.Get(R("C2"))!.Style!.Format);
        Assert.Equal("=CONCAT(\"x\",B2)", wb.GetInput(s, R("D2")));
        Assert.Equal("x1234.5", wb.GetValue(s, R("D2")));
        Assert.Equal(FormulaError.Name, wb.GetValue(s, R("E2")));
        Assert.Equal("=1+1", wb.GetValue(s, R("F2"))); // text that looks like a formula stays text
        Assert.Equal("123", wb.GetValue(s, R("G2")));
        Assert.Equal(CellRange.Parse("A5:C5"), Assert.Single(s.Merges));
        Assert.Contains(6, s.HiddenRows);
        Assert.Equal(1, s.FrozenRows);
        Assert.Equal("مراجعة", s.Get(R("B2"))!.Note);
        var cf = Assert.Single(s.ConditionalRules);
        Assert.Equal((CfKind.GreaterThan, "1000", "#FFEB9C"), (cf.Kind, cf.Value1, cf.Fill));
        Assert.Equal(["أ", "ب", "ج"], Assert.Single(s.Validations, v => v.Kind == ValidationKind.List).Items);
        Assert.Equal(0d, Assert.Single(s.Validations, v => v.Kind == ValidationKind.Decimal).Min);
        Assert.Equal("Bad_Name", wb.Sheets[1].Name);

        Assert.Contains(rep.Warnings, w => w.Contains("XLOOKUP"));
        Assert.Contains(rep.Warnings, w => w.Contains("رسم بياني"));
        Assert.Contains(rep.Warnings, w => w.Contains("ColorScale"));
        Assert.Contains(rep.Warnings, w => w.Contains("TaxRate"));
        Assert.Contains(rep.Warnings, w => w.Contains("مخفية"));
        Assert.Contains(rep.Warnings, w => w.Contains("عُدّل"));
        Assert.Contains(rep.Warnings, w => w.Contains("J1:J3") || w.Contains("نطاق"));
        Assert.Contains("⚠", rep.ToText());
    }

    [Fact]
    public void Macro_enabled_files_are_reported_and_never_executed()
    {
        var path = P("m.xlsm");
        using (var x = new XLWorkbook()) { x.AddWorksheet("S").Cell("A1").Value = 1; x.SaveAs(P("m.xlsx")); }
        File.Copy(P("m.xlsx"), path);
        var wb = WorkbookIO.ImportXlsx(path, out var rep);
        Assert.Equal(1d, wb.GetValue("S", "A1"));
        Assert.Contains(rep.Warnings, w => w.Contains("VBA"));
    }

    [Fact]
    public void Exported_file_opens_in_closedxml_with_expected_structures()
    {
        var wb = new Workbook();
        var s = wb.Sheets[0];
        wb.Set(s, R("A1"), "1"); wb.Set(s, R("A2"), "=A1+1"); wb.Set(s, R("A3"), "=SUM(A1;A2)");
        wb.Merge(s, CellRange.Parse("B1:C2"));
        wb.Protect(s, null);
        s.PageSetup.PageNumbers = true;
        WorkbookIO.ExportXlsx(wb, P("e.xlsx"));
        using var x = new XLWorkbook(P("e.xlsx"));
        var ws = x.Worksheet(1);
        Assert.True(ws.RightToLeft);
        Assert.Equal("A1+1", ws.Cell("A2").FormulaA1);
        Assert.Equal("SUM(A1,A2)", ws.Cell("A3").FormulaA1); // separators normalized for Excel
        Assert.Single(ws.MergedRanges);
        Assert.True(ws.IsProtected);
        Assert.Contains("&P", ws.PageSetup.Footer.Right.GetText(XLHFOccurrence.OddPages));
    }

    [Theory]
    [InlineData("yyyy-mm-dd", 0, "yyyy-MM-dd")]
    [InlineData("h:mm AM/PM", 0, "h:mm tt")]
    [InlineData("[$-401]dd/mm/yyyy hh:mm", 0, "dd/MM/yyyy HH:mm")]
    [InlineData("#,##0.00;[Red]-#,##0.00", 0, "#,##0.00")]
    [InlineData("General", 9, "0%")]
    [InlineData("General", 0, null)]
    public void Excel_number_formats_convert(string excel, int id, string? expected) => Assert.Equal(expected, WorkbookIO.FromExcelFormat(excel, id));
}
