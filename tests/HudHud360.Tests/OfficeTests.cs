using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Design;
using HudHud360.Office.Documents;
using HudHud360.Office.Formulas;
using HudHud360.Office.Presentations;
using HudHud360.Office.Sheets;
using HudHud360.Security;

namespace HudHud360.Tests;

[Trait("Category", "EngineTests")]
public class FormulaEngineTests
{
    private static object? Eval(string formula, params (string Cell, string Input)[] cells)
    {
        var wb = new Workbook();
        foreach (var (c, i) in cells) wb.Set("ورقة1", c, i);
        wb.Set("ورقة1", "Z1", formula);
        return wb.GetValue("ورقة1", "Z1");
    }

    [Theory]
    [InlineData("=1+2*3", 7d)]
    [InlineData("=(1+2)*3", 9d)]
    [InlineData("=2^3^2", 64d)] // left-assoc like Excel
    [InlineData("=-2^2", 4d)]   // unary binds tighter than ^ like Excel
    [InlineData("=50%", 0.5d)]
    [InlineData("=10/4", 2.5d)]
    [InlineData("=ROUND(2.345,2)", 2.35d)]
    [InlineData("=ROUND(-2.5,0)", -3d)]
    [InlineData("=MOD(-3,2)", 1d)]
    [InlineData("=LEN(\"هدهد\")", 4d)]
    [InlineData("=SUM(1,2;3)", 6d)]          // ; separator accepted
    [InlineData("=SUM(1،2،3)", 6d)]          // Arabic comma separator accepted
    [InlineData("=IF(1>2,\"a\",5)", 5d)]
    [InlineData("=DATE(2026,12,2)", 46358d)]
    [InlineData("=YEAR(46358)", 2026d)]
    public void Arithmetic_functions_and_precedence(string f, double expected) => Assert.Equal(expected, (double)Eval(f)!, 9);

    [Fact]
    public void Text_and_logic()
    {
        Assert.Equal("هدهد 360", Eval("=A1&\" \"&A2", ("A1", "هدهد"), ("A2", "360")));
        Assert.Equal("AB", Eval("=UPPER(CONCAT(\"a\",\"b\"))"));
        Assert.Equal("a b", Eval("=TRIM(\"  a   b \")"));
        Assert.Equal(true, Eval("=AND(TRUE,1,NOT(FALSE))"));
        Assert.Equal("نعم", Eval("=IF(A1>=10,\"نعم\",\"لا\")", ("A1", "10")));
        Assert.Equal(true, Eval("=\"abc\"=\"ABC\""));
    }

    [Fact]
    public void Errors_are_values_and_propagate()
    {
        Assert.Equal(FormulaError.Div0, Eval("=1/0"));
        Assert.Equal(FormulaError.Div0, Eval("=SUM(A1,1)", ("A1", "=1/0")));
        Assert.Equal(FormulaError.Value, Eval("=\"x\"+1"));
        Assert.Equal(FormulaError.Name, Eval("=NOPE(1)"));
        Assert.Equal(FormulaError.Parse, Eval("=1+"));
        Assert.Equal(FormulaError.Ref, Eval("=Missing!A1"));
        Assert.Equal("بديل", Eval("=IFERROR(1/0,\"بديل\")"));
        Assert.Equal(FormulaError.NA, Eval("=VLOOKUP(\"z\",A1:B2,2,FALSE)", ("A1", "a"), ("B1", "1")));
    }

    [Fact]
    public void Ranges_aggregates_and_lookups()
    {
        var cells = new[] { ("A1", "تفاح"), ("B1", "5"), ("A2", "موز"), ("B2", "7"), ("A3", "تفاح"), ("B3", "3"), ("A4", "نص"), ("B4", "") };
        Assert.Equal(15d, Eval("=SUM(B1:B4)", cells));
        Assert.Equal(5d, Eval("=AVERAGE(B1:B3)", cells));
        Assert.Equal(3d, Eval("=COUNT(B1:B4)", cells));
        Assert.Equal(4d, Eval("=COUNTA(A1:A4)", cells));
        Assert.Equal(2d, Eval("=COUNTIF(A1:A4,\"تفاح\")", cells));
        Assert.Equal(8d, Eval("=SUMIF(A1:A4,\"تفاح\",B1:B4)", cells));
        Assert.Equal(2d, Eval("=COUNTIF(B1:B4,\">4\")", cells));
        Assert.Equal(7d, Eval("=VLOOKUP(\"موز\",A1:B4,2,FALSE)", cells));
        Assert.Equal(7d, Eval("=INDEX(B1:B4,MATCH(\"موز\",A1:A4,0))", cells));
        Assert.Equal(7d, Eval("=MAX(B1:B4)", cells));
    }

    [Fact]
    public void Sumproduct_exact()
    {
        Assert.Equal(83d, Eval("=SUMPRODUCT(B1:B3,B1:B3)", ("B1", "5"), ("B2", "7"), ("B3", "3")));
    }
}

[Trait("Category", "EngineTests")]
public class WorkbookTests
{
    [Theory]
    [InlineData("=A1+$B$2+B$3+$C4", 2, 1, "=B3+$B$2+C$3+$C6")]
    [InlineData("=SUM(A1:A10)*\"A1\"", 1, 0, "=SUM(A2:A11)*\"A1\"")] // strings untouched
    [InlineData("=LOG10(A1)", 1, 0, "=LOG10(A2)")]                   // function names that look like refs untouched
    [InlineData("='My Sheet'!A1+Sheet2!B2", 1, 1, "='My Sheet'!B2+Sheet2!C3")]
    [InlineData("=A1", -1, 0, "=#REF!")]
    public void Fill_shifts_relative_references_only(string input, int dr, int dc, string expected) =>
        Assert.Equal(expected, FormulaShift.Shift(input, dr, dc));

    [Fact]
    public void Renaming_a_sheet_rewrites_dependent_formulas()
    {
        var wb = new Workbook();
        var data = wb.AddSheet("بيانات");
        wb.Set(data, CellRef.Parse("A1"), "5");
        wb.Set("ورقة1", "A1", "=بيانات!A1*2");
        wb.Set("ورقة1", "A2", "=\"بيانات!A1\"");
        wb.RenameSheet(data, "My Data");
        Assert.Equal("='My Data'!A1*2", wb.GetInput(wb.Sheets[0], CellRef.Parse("A1")));
        Assert.Equal(10d, wb.GetValue("ورقة1", "A1"));
        Assert.Equal("بيانات!A1", wb.GetValue("ورقة1", "A2"));
        Assert.Throws<ArgumentException>(() => wb.RenameSheet(data, "ورقة1"));
    }

    [Fact]
    public void Dependents_recalculate_incrementally_and_only_affected_cells_run()
    {
        var wb = new Workbook();
        var s = wb.Sheets[0];
        for (var r = 1; r <= 100; r++) wb.Set(s.Name, $"A{r}", r.ToString());
        wb.Set(s.Name, "B1", "=SUM(A1:A100)");
        wb.Set(s.Name, "C1", "=B1*2");
        wb.Set(s.Name, "D1", "=A50+1");      // depends on A50 only
        wb.Set(s.Name, "E1", "=LEN(\"x\")"); // independent
        Assert.Equal(5050d, wb.GetValue(s.Name, "B1"));
        Assert.Equal(10100d, wb.GetValue(s.Name, "C1"));

        wb.Set(s.Name, "A1", "1001");
        Assert.Equal(6050d, wb.GetValue(s.Name, "B1"));
        Assert.Equal(12100d, wb.GetValue(s.Name, "C1"));
        Assert.Equal(2, wb.LastRecalcCount); // B1 and C1 only – not D1 / E1
        Assert.Equal(51d, wb.GetValue(s.Name, "D1"));
    }

    [Fact]
    public void Cycles_are_detected_and_recover_when_broken()
    {
        var wb = new Workbook();
        wb.Set("ورقة1", "A1", "=B1+1");
        wb.Set("ورقة1", "B1", "=C1+1");
        wb.Set("ورقة1", "C1", "=A1+1");
        wb.Set("ورقة1", "D1", "=A1*0+5"); // depends on the cycle
        Assert.Equal(FormulaError.Cycle, wb.GetValue("ورقة1", "A1"));
        Assert.Equal(FormulaError.Cycle, wb.GetValue("ورقة1", "C1"));
        wb.Set("ورقة1", "A1", "=Z1"); // break the loop (Z1 is empty)
        Assert.Equal(0d, wb.GetValue("ورقة1", "A1"));
        Assert.Equal(2d, wb.GetValue("ورقة1", "B1"));
        Assert.Equal(1d, wb.GetValue("ورقة1", "C1"));
        Assert.Equal(5d, wb.GetValue("ورقة1", "D1"));
        wb.Set("ورقة1", "E1", "=E1");
        Assert.Equal(FormulaError.Cycle, wb.GetValue("ورقة1", "E1"));
    }

    [Fact]
    public void Cross_sheet_references_and_sheet_add_remove()
    {
        var wb = new Workbook();
        wb.Set("ورقة1", "A1", "='المبيعات'!B2*2");
        Assert.Equal(FormulaError.Ref, wb.GetValue("ورقة1", "A1"));
        var sales = wb.AddSheet("المبيعات");
        Assert.Equal(0d, wb.GetValue("ورقة1", "A1"));
        wb.Set(sales, CellRef.Parse("B2"), "21");
        Assert.Equal(42d, wb.GetValue("ورقة1", "A1"));
        wb.RemoveSheet("المبيعات");
        Assert.Equal(FormulaError.Ref, wb.GetValue("ورقة1", "A1"));
        Assert.Throws<ArgumentException>(() => wb.AddSheet("ورقة1"));
    }

    [Fact]
    public void Json_round_trip_preserves_inputs_styles_and_values()
    {
        var wb = new Workbook();
        wb.Set("ورقة1", "A1", "10"); wb.Set("ورقة1", "A2", "=A1*3"); wb.Set("ورقة1", "A3", "'00123");
        wb.Sheets[0].Get(CellRef.Parse("A2"))!.Style = new CellStyle { Bold = true, Format = "N2" };
        wb.AddSheet("ثانية").RightToLeft = false;
        var back = WorkbookIO.FromJson(WorkbookIO.ToJson(wb));
        Assert.Equal(30d, back.GetValue("ورقة1", "A2"));
        Assert.Equal("=A1*3", back.GetInput(back.Sheets[0], CellRef.Parse("A2")));
        Assert.Equal("00123", back.GetValue("ورقة1", "A3"));
        Assert.True(back.Sheets[0].Get(CellRef.Parse("A2"))!.Style!.Bold);
        Assert.False(back.Sheet("ثانية")!.RightToLeft);
        Assert.Equal("30.00", Workbook.Display(30d, new CellStyle { Format = "N2" }));
    }

    [Fact]
    public void Xlsx_export_import_round_trip_keeps_formulas()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hh-{Guid.NewGuid():N}.xlsx");
        try
        {
            var wb = new Workbook();
            wb.Set("ورقة1", "A1", "5"); wb.Set("ورقة1", "A2", "7"); wb.Set("ورقة1", "A3", "=SUM(A1:A2)"); wb.Set("ورقة1", "B1", "نص عربي");
            WorkbookIO.ExportXlsx(wb, path);
            var back = WorkbookIO.ImportXlsx(path);
            Assert.Equal("=SUM(A1:A2)", back.GetInput(back.Sheets[0], CellRef.Parse("A3")));
            Assert.Equal(12d, back.GetValue("ورقة1", "A3"));
            Assert.Equal("نص عربي", back.GetValue("ورقة1", "B1"));
            Assert.True(back.Sheets[0].RightToLeft);
        }
        finally { File.Delete(path); }
    }
}

[Trait("Category", "CompatibilityTests")]
public class DocumentModelTests
{
    [Fact]
    public void Docx_round_trip_keeps_structure_formatting_and_rtl()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hh-{Guid.NewGuid():N}.docx");
        try
        {
            var d = new DocModel { Title = "تقرير", RightToLeft = true };
            d.Blocks.Add(DocBlock.P("العنوان الرئيسي", ParaStyle.Heading1));
            d.Blocks.Add(new DocBlock { Runs = [new DocRun { Text = "نص " }, new DocRun { Text = "عريض", Bold = true }, new DocRun { Text = " ومائل", Italic = true, Color = "#C00000" }], Align = ParaAlign.Justify });
            d.Blocks.Add(new DocBlock { List = ListKind.Bullet, Runs = [new DocRun { Text = "بند أول" }] });
            d.Blocks.Add(new DocBlock { List = ListKind.Number, Runs = [new DocRun { Text = "خطوة" }] });
            d.Blocks.Add(new DocBlock { Kind = BlockKind.PageBreak });
            d.Blocks.Add(new DocBlock { Kind = BlockKind.Table, Rows = [[[DocBlock.P("الاسم")], [DocBlock.P("القيمة")]], [[DocBlock.P("أ")], [DocBlock.P("1")]]] });
            d.ExportDocx(path);

            var back = DocModel.ImportDocx(path);
            Assert.True(back.RightToLeft);
            Assert.Equal("تقرير", back.Title);
            Assert.Equal(ParaStyle.Heading1, back.Blocks[0].Style);
            Assert.Equal("نص عريض ومائل", back.Blocks[1].PlainText);
            Assert.True(back.Blocks[1].Runs[1].Bold);
            Assert.True(back.Blocks[1].Runs[2].Italic);
            Assert.Equal("#C00000", back.Blocks[1].Runs[2].Color);
            Assert.Equal(ParaAlign.Justify, back.Blocks[1].Align);
            Assert.Equal(ListKind.Bullet, back.Blocks[2].List);
            Assert.Equal(ListKind.Number, back.Blocks[3].List);
            Assert.Equal(BlockKind.PageBreak, back.Blocks[4].Kind);
            Assert.Equal("أ", back.Blocks[5].Rows![1][0][0].PlainText);
            Assert.True(back.Blocks[0].RightToLeft);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Json_round_trip_word_count_and_replace()
    {
        var d = new DocModel();
        d.Blocks.Add(DocBlock.P("مرحبا بالعالم مرحبا"));
        d.Blocks.Add(new DocBlock { Kind = BlockKind.Table, Rows = [[[DocBlock.P("مرحبا")]]] });
        Assert.Equal(4, d.WordCount());
        Assert.Equal(3, d.Replace("مرحبا", "أهلاً"));
        var back = DocModel.FromJson(d.ToJson());
        Assert.Equal("أهلاً بالعالم أهلاً\nأهلاً", back.PlainText());
        Assert.Throws<InvalidDataException>(() => DocModel.FromJson("{\"format\":99}"));
    }
}

/// <summary>Service-layer enforcement for the office files and the join query designer.</summary>
[Trait("Category", "SecurityTests")]
public class OfficeServiceAndQueryTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private static UserSession User(SystemServices sys, UserSession admin, string name, RoleDef role)
    {
        sys.Users.SaveRole(admin, role);
        sys.Users.SaveUser(admin, new UserAccount { UserName = name, DisplayName = name, RoleIds = [role.Id] }, "User@12345");
        return sys.Login(name, "User@12345");
    }

    [Fact]
    public void Office_files_enforce_permissions_audit_and_survive_backup_restore()
    {
        var (info, sys, admin) = _env.NewSystem();
        var wb = new Workbook(); wb.Set("ورقة1", "A1", "2"); wb.Set("ورقة1", "A2", "=A1*21");
        var sheetId = sys.Office.SaveSheet(admin, null, "ميزانية", wb);
        var doc = new DocModel(); doc.Blocks.Add(DocBlock.P("محضر اجتماع"));
        var docId = sys.Office.SaveDocument(admin, null, "محضر", doc);
        Assert.Equal(2, sys.Office.List(admin).Count);

        var readOnly = new RoleDef { Name = "قارئ" };
        readOnly.Permissions.Actions[UserSession.ActionKeys.OfficeEdit] = false;
        var reader = User(sys, admin, "reader", readOnly);
        Assert.Equal(42d, sys.Office.OpenSheet(reader, sheetId).GetValue("ورقة1", "A2"));
        Assert.Throws<PermissionDeniedException>(() => sys.Office.SaveSheet(reader, sheetId, "x", new Workbook()));
        Assert.Throws<PermissionDeniedException>(() => sys.Office.Delete(reader, docId));

        var none = new RoleDef { Name = "ممنوع" };
        none.Permissions.Actions[UserSession.ActionKeys.OfficeView] = false;
        none.Permissions.Actions[UserSession.ActionKeys.OfficeEdit] = false;
        var blocked = User(sys, admin, "blocked", none);
        Assert.Throws<PermissionDeniedException>(() => sys.Office.List(blocked));
        Assert.Throws<PermissionDeniedException>(() => sys.Office.OpenDocument(blocked, docId));
        // path traversal through the id is rejected
        Assert.ThrowsAny<HudHudException>(() => sys.Office.OpenSheet(admin, "../../System"));

        Assert.Contains(sys.Audit.Query(new Engines.System.AuditFilter { Limit = 50 }, admin), e => e.Operation == "إنشاء مستند");

        _env.Close(sys);
        var backup = _env.Platform.Backup(_env.PlatformAdmin, info.SystemId);
        var (sys2, admin2) = _env.Open(info.SystemId);
        sys2.Office.Delete(admin2, sheetId);
        Assert.Single(sys2.Office.List(admin2));
        _env.Close(sys2);
        _env.Platform.Restore(_env.PlatformAdmin, info.SystemId, backup.Path);
        var (sys3, admin3) = _env.Open(info.SystemId);
        Assert.Equal(2, sys3.Office.List(admin3).Count);
        Assert.Equal(42d, sys3.Office.OpenSheet(admin3, sheetId).GetValue("ورقة1", "A2"));
        Assert.Equal("محضر اجتماع", sys3.Office.OpenDocument(admin3, docId).PlainText());
    }

    private static (TableDef Customers, TableDef Orders) Schema(SystemServices sys, UserSession admin)
    {
        var customers = TestEnv.AddCustomers(sys, admin);
        var d = sys.Context.CloneDesign();
        var o = DesignOps.AddTable(d, "الطلبات", "Orders");
        DesignOps.AddField(d, o, "المبلغ", FieldType.Money, name: "Amount");
        var rel = DesignOps.AddField(d, o, "العميل", FieldType.Relation, name: "Customer");
        rel.Settings.RelationTableId = customers.Id;
        sys.Context.SaveDesign(d, admin.UserName);
        return (sys.Context.Design.Table("Customers")!, sys.Context.Design.Table("Orders")!);
    }

    [Fact]
    public void Join_query_groups_and_respects_table_record_and_field_security()
    {
        var (_, sys, admin) = _env.NewSystem();
        var (c, o) = Schema(sys, admin);
        var a = sys.Records.Save(admin, c, null, new Dictionary<string, object?> { ["Name"] = "أحمد", ["Status"] = "نشط", ["Pin"] = "1234" }).Id;
        var b = sys.Records.Save(admin, c, null, new Dictionary<string, object?> { ["Name"] = "بشرى", ["Status"] = "موقوف" }).Id;
        foreach (var (cust, amt) in new[] { (a, 10), (a, 15), (b, 100) })
            sys.Records.Save(admin, o, null, new Dictionary<string, object?> { ["Name"] = $"طلب {amt}", ["Customer"] = cust, ["Amount"] = amt });

        var rel = o.Field("Customer")!;
        var q = new QueryDef
        {
            Name = "مبيعات العملاء", TableId = o.Id,
            Joins = [new QueryJoin { Alias = "c", TableId = c.Id, FromAlias = "t", RelationFieldId = rel.Id, Kind = JoinKind.Inner }],
            Columns = [new QueryColumn { Alias = "c", Field = "Name" }, new QueryColumn { Alias = "t", Field = "Amount", Aggregate = QueryAggregate.Sum }],
            Sort = [new QuerySort { Alias = "c", Field = "Name" }]
        };
        var r = sys.Queries.Run(admin, q);
        Assert.Equal(2, r.Rows.Count);
        Assert.Equal("أحمد", r.Rows[0][0]); Assert.Equal(25d, Convert.ToDouble(r.Rows[0][1]));
        Assert.Equal(100d, Convert.ToDouble(r.Rows[1][1]));
        Assert.DoesNotContain("أحمد", r.Sql); // values never inlined

        // reverse join (customers → orders) with a filter value that is an injection attempt
        var rev = new QueryDef
        {
            TableId = c.Id,
            Joins = [new QueryJoin { Alias = "o", TableId = o.Id, FromAlias = "t", RelationFieldId = rel.Id }],
            Columns = [new QueryColumn { Field = "Name" }, new QueryColumn { Alias = "o", Field = "id", Aggregate = QueryAggregate.Count }],
            Filters = { ["t"] = ConditionNode.Compare("Name", CompareOp.Equals, "x' OR 1=1 --") }
        };
        Assert.DoesNotContain(sys.Queries.Run(admin, rev).Rows, row => row[0] is not null);

        // secret field cannot be selected; unknown alias / bad alias rejected
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.Run(admin, new QueryDef { TableId = c.Id, Columns = [new QueryColumn { Field = "Pin" }] }));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.Run(admin, new QueryDef { TableId = c.Id, Columns = [new QueryColumn { Alias = "zz", Field = "Name" }] }));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.Run(admin, new QueryDef { TableId = o.Id, Columns = [new QueryColumn { Field = "Amount" }], Joins = [new QueryJoin { Alias = "c;DROP", TableId = c.Id, RelationFieldId = rel.Id }] }));

        // user without view on Customers cannot join to it
        var ordersOnly = new RoleDef { Name = "طلبات فقط" };
        ordersOnly.Permissions.Tables[o.Id] = new TableAccess { Permissions = TablePermission.View };
        ordersOnly.Permissions.Tables[c.Id] = new TableAccess { Permissions = TablePermission.None };
        var u1 = User(sys, admin, "orders", ordersOnly);
        Assert.Throws<PermissionDeniedException>(() => sys.Queries.Run(u1, q));

        // record-level scope on the joined table: user sees only active customers; LEFT join must not leak the other name
        var scoped = new RoleDef { Name = "نشطون فقط" };
        scoped.Permissions.Tables[o.Id] = new TableAccess { Permissions = TablePermission.View };
        scoped.Permissions.Tables[c.Id] = new TableAccess { Permissions = TablePermission.View, Scope = RecordScope.FieldMatchesUserAttribute, ScopeFieldId = c.Field("Status")!.Id, ScopeUserAttribute = "status" };
        sys.Users.SaveRole(admin, scoped);
        sys.Users.SaveUser(admin, new UserAccount { UserName = "scoped", DisplayName = "scoped", RoleIds = [scoped.Id], Attributes = { ["status"] = "نشط" } }, "User@12345");
        var u2 = sys.Login("scoped", "User@12345");
        var left = new QueryDef
        {
            TableId = o.Id,
            Joins = [new QueryJoin { Alias = "c", TableId = c.Id, RelationFieldId = rel.Id, Kind = JoinKind.Left }],
            Columns = [new QueryColumn { Alias = "c", Field = "Name" }, new QueryColumn { Field = "Amount" }]
        };
        var names = sys.Queries.Run(u2, left).Rows.Select(row => row[0] as string).ToList();
        Assert.Equal(3, names.Count);
        Assert.DoesNotContain("بشرى", names);
        Assert.Equal(2, names.Count(n => n == "أحمد"));

        // hidden field cannot be used
        var hidden = new RoleDef { Name = "بلا رصيد" };
        hidden.Permissions.Tables[c.Id] = new TableAccess { Permissions = TablePermission.View, Fields = { [c.Field("Balance")!.Id] = FieldAccess.Hidden } };
        var u3 = User(sys, admin, "nobalance", hidden);
        Assert.Throws<PermissionDeniedException>(() => sys.Queries.Run(u3, new QueryDef { TableId = c.Id, Columns = [new QueryColumn { Field = "Balance" }] }));
        Assert.Throws<PermissionDeniedException>(() => sys.Queries.Run(u3, new QueryDef { TableId = c.Id, Columns = [new QueryColumn { Field = "Name" }], Sort = [new QuerySort { Field = "Balance" }] }));

        // action permission
        var noQuery = new RoleDef { Name = "بلا استعلامات" };
        noQuery.Permissions.Tables[c.Id] = new TableAccess { Permissions = TablePermission.All };
        noQuery.Permissions.Actions[UserSession.ActionKeys.QueryRun] = false;
        var u4 = User(sys, admin, "noquery", noQuery);
        Assert.Throws<PermissionDeniedException>(() => sys.Queries.Run(u4, new QueryDef { TableId = c.Id, Columns = [new QueryColumn { Field = "Name" }] }));
    }
}

[Trait("Category", "EngineTests")]
public class PowerPointServiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hh360-pptx-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Create_writes_valid_package_and_reads_back_titles_and_bullets()
    {
        var path = Path.Combine(_dir, "عرض اختبار.pptx");
        PowerPointService.Create(path, "عرض العملاء", [
            new PowerPointService.SlideSpec("الملخص", ["سطر واحد", "سطر ثانٍ"]),
            new PowerPointService.SlideSpec("التفاصيل", ["أ"]),
        ]);
        Assert.True(new FileInfo(path).Length > 0);
        var slides = PowerPointService.Read(path);
        Assert.Equal("عرض العملاء", slides[0].Title);
        Assert.Equal("الملخص", slides[1].Title);
        Assert.Contains("سطر واحد", slides[1].Bullets);
        Assert.Equal("التفاصيل", slides[2].Title);
    }
}

[Trait("Category", "UnitTests")]
public class LicenseConfigTests
{
    [Fact]
    public void QuestPdf_license_tier_comes_from_the_build_property_and_defaults_to_community() =>
        Assert.Equal(QuestPDF.Infrastructure.LicenseType.Community, HudHud360.Reporting.PdfRenderer.ConfiguredLicense);
}
