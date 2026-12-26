using HudHud360.Office.Formulas;
using HudHud360.Office.Sheets;

namespace HudHud360.Tests;

/// <summary>Spreadsheet engine features beyond formulas: structure edits, sort/filter, find, CF, validation, protection, merge, charts, pivots.</summary>
[Trait("Category", "EngineTests")]
public class SpreadsheetFeatureTests
{
    private static (Workbook Wb, Sheet S) New(params (string Cell, string Input)[] cells)
    {
        var wb = new Workbook();
        var s = wb.Sheets[0];
        foreach (var (c, i) in cells) wb.Set(s, CellRef.Parse(c), i);
        return (wb, s);
    }
    private static CellRef R(string a) => CellRef.Parse(a);

    [Fact]
    public void Insert_rows_and_columns_adjust_references_everywhere()
    {
        var (wb, s) = New(("A1", "1"), ("A2", "2"), ("A3", "3"), ("A5", "=SUM(A1:A3)"), ("B1", "=A3*2"));
        var other = wb.AddSheet("أخرى");
        wb.Set(other, R("A1"), "=ورقة1!A3+1");
        wb.InsertRows(s, 1, 2); // before row 2

        Assert.Equal("=SUM(A1:A5)", wb.GetInput(s, R("A7")));
        Assert.Equal(6d, wb.GetValue(s, R("A7")));
        Assert.Equal("=A5*2", wb.GetInput(s, R("B1")));
        Assert.Equal("=ورقة1!A5+1", wb.GetInput(other, R("A1")));
        Assert.Equal(4d, wb.GetValue(other, R("A1")));

        wb.InsertColumns(s, 0, 1);
        Assert.Equal("=SUM(B1:B5)", wb.GetInput(s, R("B7")));
        Assert.Equal("=B5*2", wb.GetInput(s, R("C1")));
        Assert.Equal(6d, wb.GetValue(s, R("B7")));
    }

    [Fact]
    public void Deleting_referenced_rows_gives_REF_and_shrinks_ranges()
    {
        var (wb, s) = New(("A1", "1"), ("A2", "2"), ("A3", "3"), ("A5", "=SUM(A1:A3)"), ("B5", "=A2*10"));
        wb.DeleteRows(s, 1, 1); // delete row 2
        Assert.Equal("=SUM(A1:A2)", wb.GetInput(s, R("A4")));
        Assert.Equal(4d, wb.GetValue(s, R("A4")));
        Assert.Equal(FormulaError.Ref, wb.GetValue(s, R("B4")));
        Assert.Contains("#REF!", wb.GetInput(s, R("B4")));
    }

    [Fact]
    public void Structure_edits_move_merges_hidden_rows_and_rules()
    {
        var (wb, s) = New(("A3", "x"));
        wb.Merge(s, CellRange.Parse("A3:B3"));
        wb.SetRowsHidden(s, 4, 4, true);
        wb.AddConditionalRule(s, new ConditionalRule { Range = CellRange.Parse("A3:A10"), Kind = CfKind.NotBlank, Fill = "#FF0000" });
        wb.InsertRows(s, 0, 1);
        Assert.Equal(CellRange.Parse("A4:B4"), Assert.Single(s.Merges));
        Assert.Contains(5, s.HiddenRows);
        Assert.Equal(CellRange.Parse("A4:A11"), s.ConditionalRules[0].Range);
        wb.DeleteRows(s, 3, 1); // deletes the merged row
        Assert.Empty(s.Merges);
    }

    [Fact]
    public void Sort_is_stable_typed_and_keeps_blanks_last()
    {
        var (wb, s) = New(("A1", "الاسم"), ("B1", "القيمة"),
            ("A2", "ج"), ("B2", "30"), ("A3", "أ"), ("B3", ""), ("A4", "ب"), ("B4", "10"), ("A5", "د"), ("B5", "نص"), ("A6", "هـ"), ("B6", "10"),
            ("C2", "=B2*2"));
        wb.Sort(s, CellRange.Parse("A1:C6"), [new SortKey(1)], hasHeader: true);
        Assert.Equal("الاسم", wb.GetValue(s, R("A1")));
        Assert.Equal(new object?[] { "ب", "هـ", "ج", "د", "أ" }, Enumerable.Range(1, 5).Select(r => wb.GetValue(s, new CellRef(r, 0))).ToArray());
        // formula moved with its row and still points at its own row
        Assert.Equal("=B4*2", wb.GetInput(s, R("C4")));
        Assert.Equal(60d, wb.GetValue(s, R("C4")));
        wb.Sort(s, CellRange.Parse("A1:C6"), [new SortKey(1, Ascending: false)], hasHeader: true);
        Assert.Equal("د", wb.GetValue(s, R("A2"))); // text after numbers, descending puts it first; blanks still last
        Assert.Equal("أ", wb.GetValue(s, R("A6")));
    }

    [Fact]
    public void Filter_hides_rows_by_values_and_operators()
    {
        var (wb, s) = New(("A1", "المدينة"), ("B1", "المبلغ"), ("A2", "صنعاء"), ("B2", "100"), ("A3", "عدن"), ("B3", "50"), ("A4", "صنعاء"), ("B4", "20"));
        wb.SetFilter(s, CellRange.Parse("A1:B4"));
        Assert.Equal(["صنعاء", "عدن"], wb.DistinctValues(s, 0, s.Filter!.Range));
        wb.SetFilterCriterion(s, 0, new FilterCriterion { Values = ["صنعاء"] });
        Assert.Equal([2], s.FilteredRows.Order().ToArray());
        wb.SetFilterCriterion(s, 1, new FilterCriterion { Op = ">", Value = "30" });
        Assert.Equal([2, 3], s.FilteredRows.Order().ToArray());
        Assert.False(s.IsRowVisible(3));
        // new data below is included automatically
        wb.Set(s, R("A5"), "صنعاء"); wb.Set(s, R("B5"), "500");
        wb.ApplyFilter(s);
        Assert.True(s.IsRowVisible(4));
        wb.ClearFilter(s);
        Assert.Empty(s.FilteredRows);
    }

    [Fact]
    public void Find_and_replace_respect_options_and_formulas()
    {
        var (wb, s) = New(("A1", "هدهد"), ("A2", "هدهد 360"), ("A3", "=LEN(A1)"), ("A4", "HUD"));
        Assert.Equal(2, wb.Find(s, "هدهد", new FindOptions()).Count);
        Assert.Single(wb.Find(s, "هدهد", new FindOptions(WholeCell: true)));
        Assert.Single(wb.Find(s, "LEN", new FindOptions()));
        Assert.Empty(wb.Find(s, "hud", new FindOptions(MatchCase: true)));
        var (n, _) = wb.Replace(s, "هدهد", "Hoopoe", new FindOptions());
        Assert.Equal(2, n);
        Assert.Equal("Hoopoe 360", wb.GetValue(s, R("A2")));
        Assert.Equal(6d, wb.GetValue(s, R("A3"))); // dependent formula recalculated
    }

    [Fact]
    public void Conditional_formatting_overrides_style_and_updates_with_values()
    {
        var (wb, s) = New(("A1", "5"), ("A2", "50"), ("A3", "500"), ("B1", "x"), ("B2", "x"), ("B3", "y"));
        wb.SetStyle(s, R("A2"), new CellStyle { Italic = true });
        wb.AddConditionalRule(s, new ConditionalRule { Range = CellRange.Parse("A1:A3"), Kind = CfKind.GreaterThan, Value1 = "10", Fill = "#FFC7CE", Bold = true });
        wb.AddConditionalRule(s, new ConditionalRule { Range = CellRange.Parse("B1:B3"), Kind = CfKind.Duplicate, Color = "#9C0006" });
        wb.AddConditionalRule(s, new ConditionalRule { Range = CellRange.Parse("A1:A3"), Kind = CfKind.Top, Value1 = "1", Color = "#0000FF" });
        Assert.Null(wb.EffectiveStyle(s, R("A1"))?.Fill);
        var a2 = wb.EffectiveStyle(s, R("A2"))!;
        Assert.Equal("#FFC7CE", a2.Fill);
        Assert.True(a2.Bold && a2.Italic);
        Assert.Equal("#0000FF", wb.EffectiveStyle(s, R("A3"))!.Color);
        Assert.Equal("#9C0006", wb.EffectiveStyle(s, R("B1"))!.Color);
        Assert.Null(wb.EffectiveStyle(s, R("B3"))?.Color);
        Assert.False(s.Get(R("A2"))!.Style!.Bold); // base style untouched
        wb.Set(s, R("A1"), "11");
        Assert.Equal("#FFC7CE", wb.EffectiveStyle(s, R("A1"))!.Fill);
    }

    [Fact]
    public void Data_validation_rejects_invalid_input_and_reports_existing()
    {
        var (wb, s) = New(("A1", "9"));
        wb.AddValidation(s, new ValidationRule { Range = CellRange.Parse("A1:A10"), Kind = ValidationKind.WholeNumber, Min = 1, Max = 5 });
        wb.AddValidation(s, new ValidationRule { Range = CellRange.Parse("B1:B10"), Kind = ValidationKind.List, Items = ["نعم", "لا"] });
        Assert.Equal([R("A1")], wb.InvalidCells(s));
        wb.Set(s, R("A2"), "3");
        Assert.Throws<CellValidationException>(() => wb.Set(s, R("A3"), "7"));
        Assert.Throws<CellValidationException>(() => wb.Set(s, R("A3"), "2.5"));
        Assert.Throws<CellValidationException>(() => wb.Set(s, R("B1"), "ربما"));
        wb.Set(s, R("B1"), "نعم");
        wb.Set(s, R("A3"), null); // blank allowed
        Assert.Null(wb.GetValue(s, R("A3")));
        Assert.Equal(3d, wb.GetValue(s, R("A2")));
    }

    [Fact]
    public void Protection_blocks_locked_cells_and_needs_the_password()
    {
        var (wb, s) = New(("A1", "1"));
        wb.SetStyle(s, R("B1"), new CellStyle { Unlocked = true });
        wb.Protect(s, "سر123");
        Assert.Throws<SheetProtectedException>(() => wb.Set(s, R("A1"), "2"));
        Assert.Throws<SheetProtectedException>(() => wb.InsertRows(s, 0, 1));
        Assert.Throws<SheetProtectedException>(() => wb.Merge(s, CellRange.Parse("C1:D1")));
        wb.Set(s, R("B1"), "مسموح");
        Assert.Equal("مسموح", wb.GetValue(s, R("B1")));
        Assert.False(wb.Unprotect(s, "خطأ"));
        Assert.True(s.Protection.IsProtected);
        Assert.DoesNotContain("سر123", WorkbookIO.ToJson(wb));
        Assert.True(wb.Unprotect(s, "سر123"));
        wb.Set(s, R("A1"), "2");
        Assert.Equal(2d, wb.GetValue(s, R("A1")));
    }

    [Fact]
    public void Merge_warns_before_losing_data()
    {
        var (wb, s) = New(("A1", "أول"), ("B1", "ثاني"), ("C1", "=A1"));
        var ex = Assert.Throws<MergeDataLossException>(() => wb.Merge(s, CellRange.Parse("A1:B1")));
        Assert.Equal(1, ex.Cells);
        Assert.Equal("ثاني", wb.GetValue(s, R("B1"))); // nothing changed
        Assert.Empty(s.Merges);
        wb.Merge(s, CellRange.Parse("A1:B1"), discardOtherValues: true);
        Assert.Null(wb.GetValue(s, R("B1")));
        Assert.Equal(CellRange.Parse("A1:B1"), s.MergeAt(R("B1")));
        Assert.Throws<ArgumentException>(() => wb.Merge(s, CellRange.Parse("B1:C1")));
        Assert.Equal(1, wb.Unmerge(s, CellRange.Parse("A1")));
    }

    [Fact]
    public void Chart_data_reads_categories_series_and_skips_hidden_rows()
    {
        var (wb, s) = New(("A1", "الشهر"), ("B1", "مبيعات"), ("C1", "تكلفة"),
            ("A2", "يناير"), ("B2", "10"), ("C2", "4"), ("A3", "فبراير"), ("B3", "20"), ("C3", "=B3/2"), ("A4", "مارس"), ("B4", "نص"), ("C4", "1"));
        var chart = wb.AddChart(s, ChartKind.Column, CellRange.Parse("A1:C4"), "المبيعات");
        var d = wb.GetChartData(s, chart);
        Assert.Equal(["يناير", "فبراير", "مارس"], d.Categories);
        Assert.Equal(["مبيعات", "تكلفة"], d.Series.Select(x => x.Name));
        Assert.Equal(new double?[] { 10, 20, null }, d.Series[0].Values);
        Assert.Equal(10d, d.Series[1].Values[1]);
        wb.SetRowsHidden(s, 2, 2, true);
        Assert.Equal(["يناير", "مارس"], wb.GetChartData(s, chart).Categories);
        wb.InsertRows(s, 0, 1);
        Assert.Equal(CellRange.Parse("A2:C5"), chart.Data);
    }

    [Fact]
    public void Pivot_groups_aggregates_and_refreshes()
    {
        var (wb, s) = New(("A1", "المدينة"), ("B1", "النوع"), ("C1", "المبلغ"),
            ("A2", "صنعاء"), ("B2", "نقد"), ("C2", "100"),
            ("A3", "عدن"), ("B3", "آجل"), ("C3", "50"),
            ("A4", "صنعاء"), ("B4", "آجل"), ("C4", "25"),
            ("A5", "صنعاء"), ("B5", "نقد"), ("C5", "5"));
        var target = wb.AddSheet("محوري");
        var p = wb.AddPivot(new PivotDef { SourceSheet = s.Name, Source = CellRange.Parse("A1:C5"), RowField = "المدينة", ColumnField = "النوع", ValueField = "المبلغ", TargetSheet = target.Name });
        var res = wb.ComputePivot(p);
        Assert.Equal(["صنعاء", "عدن"], res.RowKeys.Order());
        Assert.Equal(180d, res.GrandTotal);
        var sanaa = res.RowKeys.IndexOf("صنعاء"); var cash = res.ColumnKeys.IndexOf("نقد");
        Assert.Equal(105d, res.Values[sanaa, cash]);
        Assert.Equal(130d, res.RowTotals[sanaa]);
        Assert.NotNull(p.LastOutput);
        Assert.Contains(target.UsedCells, kv => kv.Value.Value is 180d);

        wb.Set(s, R("C3"), "70");
        wb.RefreshPivot(p);
        Assert.Contains(target.UsedCells, kv => kv.Value.Value is 200d);
        Assert.DoesNotContain(target.UsedCells, kv => kv.Value.Value is 180d);

        Assert.Throws<ArgumentException>(() => wb.ComputePivot(new PivotDef { SourceSheet = s.Name, Source = CellRange.Parse("A1:C5"), RowField = "غير موجود", ValueField = "المبلغ", TargetSheet = target.Name }));
        var count = wb.ComputePivot(new PivotDef { SourceSheet = s.Name, Source = CellRange.Parse("A1:C5"), RowField = "المدينة", ValueField = "المبلغ", Aggregate = PivotAgg.Count, TargetSheet = target.Name });
        Assert.Equal(4d, count.GrandTotal);
    }

    [Fact]
    public void Notes_hide_freeze_and_borders()
    {
        var (wb, s) = New(("A1", "1"));
        wb.SetNote(s, R("C3"), "ملاحظة");
        Assert.Equal("ملاحظة", s.Get(R("C3"))!.Note);
        wb.Set(s, R("C3"), "x"); wb.Set(s, R("C3"), null);
        Assert.Equal("ملاحظة", s.Get(R("C3"))!.Note); // clearing the value keeps the note
        wb.SetColumnsHidden(s, 1, 2, true);
        Assert.False(s.IsColVisible(2));
        wb.Freeze(s, 1, 1);
        Assert.Equal((1, 1), (s.FrozenRows, s.FrozenCols));
        wb.SetBorders(s, CellRange.Parse("A1:B2"), "outline");
        var b1 = s.Get(R("A1"))!.Style!.Border!;
        Assert.Equal(2, b1.Length);
        Assert.Contains('T', b1);
        Assert.Contains('S', b1);
        Assert.Contains('B', s.Get(R("B2"))!.Style!.Border!);
        Assert.Contains('E', s.Get(R("B2"))!.Style!.Border!);
        wb.SetBorders(s, CellRange.Parse("A1:B2"), "none");
        Assert.True(string.IsNullOrEmpty(s.Get(R("A1"))?.Style?.Border));
    }

    [Fact]
    public void Json_format2_round_trips_all_features()
    {
        var (wb, s) = New(("A1", "المدينة"), ("B1", "المبلغ"), ("A2", "صنعاء"), ("B2", "100"), ("A3", "عدن"), ("B3", "50"));
        wb.Merge(s, CellRange.Parse("D1:E1"));
        wb.SetRowsHidden(s, 9, 9, true);
        s.RowHeights[0] = 30;
        wb.Freeze(s, 1, 0);
        wb.SetNote(s, R("A1"), "عنوان");
        wb.SetStyle(s, R("B2"), new CellStyle { Border = "TB", BorderColor = "#FF0000", Wrap = true, FontSize = 14, VAlign = "top" });
        wb.AddConditionalRule(s, new ConditionalRule { Range = CellRange.Parse("B2:B3"), Kind = CfKind.Between, Value1 = "60", Value2 = "200", Fill = "#00FF00" });
        wb.AddValidation(s, new ValidationRule { Range = CellRange.Parse("B2:B20"), Kind = ValidationKind.Decimal, Min = 0 });
        wb.SetFilter(s, CellRange.Parse("A1:B3"));
        wb.SetFilterCriterion(s, 0, new FilterCriterion { Values = ["صنعاء"] });
        wb.AddChart(s, ChartKind.Pie, CellRange.Parse("A1:B3"));
        s.PageSetup.Landscape = true; s.PageSetup.PrintArea = CellRange.Parse("A1:B3");
        var piv = wb.AddSheet("محوري");
        wb.AddPivot(new PivotDef { SourceSheet = s.Name, Source = CellRange.Parse("A1:B3"), RowField = "المدينة", ValueField = "المبلغ", TargetSheet = piv.Name });
        wb.Protect(s, "p");

        var json = WorkbookIO.ToJson(wb);
        Assert.Contains("\"format\":2", json);
        var back = WorkbookIO.FromJson(json);
        var t = back.Sheets[0];
        Assert.Equal(CellRange.Parse("D1:E1"), Assert.Single(t.Merges));
        Assert.Contains(9, t.HiddenRows);
        Assert.Equal(30, t.RowHeights[0]);
        Assert.Equal(1, t.FrozenRows);
        Assert.Equal("عنوان", t.Get(R("A1"))!.Note);
        Assert.Equal("#FF0000", t.Get(R("B2"))!.Style!.BorderColor);
        Assert.Equal(CfKind.Between, Assert.Single(t.ConditionalRules).Kind);
        Assert.Equal(ValidationKind.Decimal, Assert.Single(t.Validations).Kind);
        Assert.Equal([2], t.FilteredRows.ToArray());
        Assert.Equal(ChartKind.Pie, Assert.Single(t.Charts).Kind);
        Assert.Equal(CellRange.Parse("A1:B3"), t.PageSetup.PrintArea);
        Assert.Single(back.Pivots);
        Assert.True(t.Protection.IsProtected);
        Assert.Throws<SheetProtectedException>(() => back.Set(t, R("A1"), "x"));
        Assert.True(back.Unprotect(t, "p"));
    }

    [Fact]
    public void Json_format1_files_still_load()
    {
        const string v1 = "{\"format\":1,\"sheets\":[{\"name\":\"قديم\",\"rtl\":true,\"widths\":{\"0\":120},\"cells\":[{\"r\":0,\"c\":0,\"i\":\"5\",\"s\":{\"bold\":true}},{\"r\":1,\"c\":0,\"i\":\"=A1*2\"}]}]}";
        var wb = WorkbookIO.FromJson(v1);
        Assert.Equal(10d, wb.GetValue("قديم", "A2"));
        Assert.True(wb.Sheets[0].Get(R("A1"))!.Style!.Bold);
        Assert.Equal(120, wb.Sheets[0].ColumnWidths[0]);
    }

    [Theory]
    [InlineData("=SUMIFS(C1:C5,A1:A5,\"صنعاء\",B1:B5,\"نقد\")", 105d)]
    [InlineData("=COUNTIFS(A1:A5,\"صنعاء\",C1:C5,\">10\")", 2d)]
    [InlineData("=MINIFS(C1:C5,A1:A5,\"صنعاء\")", 5d)]
    [InlineData("=MAXIFS(C1:C5,B1:B5,\"آجل\")", 50d)]
    [InlineData("=AVERAGEIFS(C1:C5,A1:A5,\"صنعاء\")", 130d / 3)]
    [InlineData("=MAXIFS(C1:C5,A1:A5,\"تعز\")", 0d)]
    [InlineData("=LOOKUP(3,E1:E4,F1:F4)", 20d)]
    [InlineData("=LOOKUP(100,E1:E4,F1:F4)", 40d)]
    [InlineData("=LOOKUP(2,E1:F4)", 20d)]
    public void Multi_criteria_and_lookup_functions(string formula, double expected)
    {
        var (wb, s) = New(("A1", "صنعاء"), ("B1", "نقد"), ("C1", "100"), ("A2", "عدن"), ("B2", "آجل"), ("C2", "50"),
            ("A3", "صنعاء"), ("B3", "آجل"), ("C3", "25"), ("A4", "صنعاء"), ("B4", "نقد"), ("C4", "5"),
            ("E1", "1"), ("F1", "10"), ("E2", "2"), ("F2", "20"), ("E3", "5"), ("F3", "30"), ("E4", "9"), ("F4", "40"));
        wb.Set(s, R("Z1"), formula);
        Assert.Equal(expected, (double)wb.GetValue(s, R("Z1"))!, 9);
    }

    [Fact]
    public void Multi_criteria_errors()
    {
        var (wb, s) = New(("A1", "1"), ("B1", "2"), ("E1", "5"));
        wb.Set(s, R("Z1"), "=SUMIFS(A1:A3,B1:B2,\">0\")");
        Assert.Equal(FormulaError.Value, wb.GetValue(s, R("Z1"))); // shape mismatch
        wb.Set(s, R("Z2"), "=COUNTIFS(A1:A3,\">0\",B1:B3)");
        Assert.Equal(FormulaError.Value, wb.GetValue(s, R("Z2"))); // missing criterion
        wb.Set(s, R("Z3"), "=LOOKUP(1,E1:E1)");
        Assert.Equal(FormulaError.NA, wb.GetValue(s, R("Z3")));
    }

    [Fact]
    public void Print_layout_paginates_with_repeat_rows_hidden_rows_and_fit_to_width()
    {
        var (wb, s) = New();
        for (var r = 0; r < 120; r++) for (var c = 0; c < 12; c++) wb.SetNoRecalc(s, new CellRef(r, c), $"{r}-{c}");
        wb.RecalculateAll();
        s.PageSetup.FitToWidth = false;
        s.PageSetup.RepeatRows = 1;
        wb.SetRowsHidden(s, 50, 59, true);
        var plan = PrintLayout.Paginate(s);
        // A4 portrait: 12 columns × 67.5pt = 810pt do not fit in ~527pt → 2 column bands
        var bands = plan.Pages.Select(p => p.Cols[0]).Distinct().Count();
        Assert.Equal(2, bands);
        Assert.All(plan.Pages, p => Assert.Equal([0], p.RepeatRows));
        var printedRows = plan.Pages.Where(p => p.Cols[0] == 0).SelectMany(p => p.Rows).ToList();
        Assert.Equal(109, printedRows.Count); // 120 − header row − 10 hidden
        Assert.DoesNotContain(55, printedRows);
        Assert.Equal(printedRows.Count, printedRows.Distinct().Count());
        Assert.All(plan.Pages, p => Assert.True(p.Rows.Sum(r => PrintLayout.RowHeightPt(s, r)) + 18 <= plan.ContentHeight + 0.01));
        // page order: down then across
        Assert.Equal(0, plan.Pages[0].Cols[0]);
        Assert.Equal(0, plan.Pages[1].Cols[0]);

        s.PageSetup.FitToWidth = true;
        var fit = PrintLayout.Paginate(s);
        Assert.True(fit.Scale < 1);
        Assert.All(fit.Pages, p => Assert.Equal(12, p.Cols.Count));

        s.PageSetup.PrintArea = CellRange.Parse("B2:C5");
        s.PageSetup.RepeatRows = 0;
        var area = PrintLayout.Paginate(s);
        var page = Assert.Single(area.Pages);
        Assert.Equal([1, 2], page.Cols);
        Assert.Equal([1, 2, 3, 4], page.Rows);
        Assert.Equal("صفحة 2 من 7", PrintLayout.Expand("صفحة &[Page] من &[Pages]", 2, 7));
        var (w, h) = PrintLayout.PaperSize("A4", landscape: true);
        Assert.True(w > h);
    }
}
