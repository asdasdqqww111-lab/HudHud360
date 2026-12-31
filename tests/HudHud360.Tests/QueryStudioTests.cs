using System.Text.Json;
using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Design;
using HudHud360.Engines.Records;
using HudHud360.Security;

namespace HudHud360.Tests;

/// <summary>
/// Query-studio acceptance tests (real SQLite temp systems, no mocks):
/// opening a populated table returns every caption and every real record (the field defect),
/// paging/search/filter/sort/join/group-by, parameterized visual + raw-SQL runs under the read-only
/// policy, secret-field protection, saved-query persistence with studio metadata, edit-path
/// add/update/delete without partial writes, CSV/JSON export-import round trips, wrong-system
/// isolation, and source guards pinning the QueryGrid binding fix.
/// </summary>
[Trait("Category", "EngineTests")]
public sealed class QueryStudioTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private long Save(SystemServices sys, UserSession admin, TableDef t, Dictionary<string, object?> values)
    {
        // Records.Save throws ValidationFailedException on any validation error — a successful return is a clean save.
        var r = sys.Records.Save(admin, t, null, values);
        return r.Id;
    }

    private static TableDef AddTable(SystemServices sys, UserSession admin, string display, string name, bool scaffoldName = true)
    {
        var d = sys.Context.CloneDesign();
        var t = DesignOps.AddTable(d, display, name);
        if (scaffoldName) DesignOps.Scaffold(d, t);
        sys.Context.SaveDesign(d, admin);
        return sys.Context.Design.Table(name)!;
    }

    private static QueryDef TableQuery(TableDef t, int limit = 100000, params string[] fields) =>
        new()
        {
            Name = t.DisplayName,
            TableId = t.Id,
            Limit = limit,
            Columns = [new QueryColumn { Alias = "t", Field = SystemColumns.Id }, .. fields.Select(f => new QueryColumn { Alias = "t", Field = f })]
        };

    [Fact]
    public void OpenTable_with_many_records_returns_every_caption_and_every_row()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        for (var i = 0; i < 250; i++)
            Save(sys, admin, t, new() { ["Name"] = $"عميل {i:000}", ["Balance"] = i, ["Status"] = i % 2 == 0 ? "نشط" : "موقوف" });

        var q = TableQuery(t, fields: ["Name", "Balance"]);
        var seen = new HashSet<long>();
        var total = 0;
        for (var offset = 0; offset < 250; offset += 100)
        {
            var page = sys.Queries.RunPage(admin, q, offset, 100);
            Assert.Equal(3, page.Captions.Count);
            Assert.Contains(page.Columns, c => c.EndsWith(".Name"));
            foreach (var row in page.Rows) { Assert.True(seen.Add(Convert.ToInt64(row[0])), "duplicate id across pages"); total++; }
        }
        Assert.Equal(250, total);
    }

    [Fact]
    public void OpenTable_with_one_record_and_empty_table()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var q = TableQuery(t, fields: ["Name"]);

        var empty = sys.Queries.Run(admin, q);
        Assert.Equal(2, empty.Captions.Count);
        Assert.Empty(empty.Rows);

        Save(sys, admin, t, new() { ["Name"] = "وحيد" });
        var one = sys.Queries.Run(admin, q);
        Assert.Single(one.Rows);
        Assert.Equal("وحيد", one.Rows[0][1]);
    }

    [Fact]
    public void Arabic_numbers_dates_and_nulls_survive_round_trip()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        var items = DesignOps.AddTable(d, "الأصناف", "Items");
        DesignOps.AddField(d, items, "الاسم", FieldType.ShortText, name: "Name");
        DesignOps.AddField(d, items, "السعر", FieldType.Decimal, name: "Price");
        DesignOps.AddField(d, items, "الكمية", FieldType.Integer, name: "Qty");
        DesignOps.AddField(d, items, "تاريخ الشراء", FieldType.Date, name: "Day");
        DesignOps.AddField(d, items, "ملاحظة", FieldType.LongText, name: "Note");
        sys.Context.SaveDesign(d, admin);
        var t = sys.Context.Design.Table("Items")!;

        Save(sys, admin, t, new() { ["Name"] = "مطرقة حديد", ["Price"] = 12.5, ["Qty"] = 7, ["Day"] = new DateTime(2026, 1, 15), ["Note"] = "ملاحظة عربية" });
        Save(sys, admin, t, new() { ["Name"] = "مسمار", ["Price"] = 0.25 }); // Qty/Day/Note stay NULL

        var r = sys.Queries.Run(admin, TableQuery(t, fields: ["Name", "Price", "Qty", "Day", "Note"]));
        Assert.Equal(2, r.Rows.Count);
        var first = r.Rows.First(x => Equals(x[1], "مطرقة حديد"));
        Assert.Equal("مطرقة حديد", first[1]);
        Assert.Equal(12.5d, Convert.ToDouble(first[2]));
        Assert.Equal(7L, Convert.ToInt64(first[3]));
        Assert.Contains("2026-01-15", Convert.ToString(first[4]));
        var second = r.Rows.First(x => Equals(x[1], "مسمار"));
        Assert.Null(second[3]); // NULL returned as null, never invented
        Assert.Null(second[5]);
    }

    [Fact]
    public void Filter_contains_and_sort_descending()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        Save(sys, admin, t, new() { ["Name"] = "أحمد علي" });
        Save(sys, admin, t, new() { ["Name"] = "بشرى سالم" });
        Save(sys, admin, t, new() { ["Name"] = "خالد أحمد" });

        var q = TableQuery(t, fields: ["Name"]);
        q.Filters["t"] = ConditionNode.Compare("Name", CompareOp.Contains, "أحمد");
        var filtered = sys.Queries.Run(admin, q);
        Assert.Equal(2, filtered.Rows.Count);
        Assert.All(filtered.Rows, row => Assert.Contains("أحمد", Convert.ToString(row[1])));

        q.Filters.Clear();
        q.Sort.Add(new QuerySort { Alias = "t", Field = "Name", Descending = true });
        var sorted = sys.Queries.Run(admin, q);
        Assert.Equal("خالد أحمد", sorted.Rows[0][1]);
        Assert.Equal("أحمد علي", sorted.Rows[^1][1]);
    }

    [Fact]
    public void Join_with_group_by_aggregates_like_the_original_engine()
    {
        var (_, sys, admin) = _env.NewSystem();
        var customers = TestEnv.AddCustomers(sys, admin);
        var d = sys.Context.CloneDesign();
        var orders = DesignOps.AddTable(d, "الطلبات", "Orders");
        DesignOps.AddField(d, orders, "المبلغ", FieldType.Money, name: "Amount");
        var rel = DesignOps.AddField(d, orders, "العميل", FieldType.Relation, name: "Customer");
        rel.Settings.RelationTableId = customers.Id;
        sys.Context.SaveDesign(d, admin);
        var o = sys.Context.Design.Table("Orders")!;

        var a = Save(sys, admin, customers, new() { ["Name"] = "أحمد" });
        var b = Save(sys, admin, customers, new() { ["Name"] = "بشرى" });
        foreach (var (cust, amt) in new[] { (a, 10), (a, 15), (b, 100) })
            Save(sys, admin, o, new() { ["Name"] = "طلب", ["Customer"] = cust, ["Amount"] = amt });

        var relField = o.Field("Customer")!;
        var q = new QueryDef
        {
            Name = "مبيعات العملاء",
            TableId = o.Id,
            Joins = [new QueryJoin { Alias = "c", TableId = customers.Id, FromAlias = "t", RelationFieldId = relField.Id, Kind = JoinKind.Inner }],
            Columns = [new QueryColumn { Alias = "c", Field = "Name" }, new QueryColumn { Alias = "t", Field = "Amount", Aggregate = QueryAggregate.Sum }],
            Sort = [new QuerySort { Alias = "c", Field = "Name" }]
        };
        var r = sys.Queries.Run(admin, q);
        Assert.Equal(2, r.Rows.Count);
        Assert.Equal("أحمد", r.Rows[0][0]);
        Assert.Equal(25d, Convert.ToDouble(r.Rows[0][1]));
        Assert.Equal(100d, Convert.ToDouble(r.Rows[1][1]));
    }

    [Fact]
    public void Visual_parameters_substitute_filter_values_and_required_is_enforced()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        Save(sys, admin, t, new() { ["Name"] = "نشط واحد", ["Status"] = "نشط" });
        Save(sys, admin, t, new() { ["Name"] = "موقوف واحد", ["Status"] = "موقوف" });

        var q = TableQuery(t, fields: ["Name", "Status"]);
        q.Filters["t"] = ConditionNode.Compare("Status", CompareOp.Equals, "@Status");
        q.Parameters.Add(new QueryParameterDef { Name = "Status", Type = "text", DefaultValue = "نشط" });

        var byDefault = sys.Queries.Run(admin, q);
        Assert.Single(byDefault.Rows);
        Assert.Equal("نشط واحد", byDefault.Rows[0][1]);

        var overridden = sys.Queries.Run(admin, q, new Dictionary<string, object?> { ["Status"] = "موقوف" });
        Assert.Single(overridden.Rows);
        Assert.Equal("موقوف واحد", overridden.Rows[0][1]);

        q.Parameters[0].DefaultValue = null;
        q.Parameters[0].Required = true;
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.Run(admin, q));
    }

    [Fact]
    public void RunSql_reads_with_bound_parameters_and_never_inlines()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        Save(sys, admin, t, new() { ["Name"] = "أحمد محمد" });
        Save(sys, admin, t, new() { ["Name"] = "سارة خالد" });

        var liked = sys.Queries.RunSql(admin, "SELECT \"Name\" FROM \"Customers\" WHERE \"Name\" LIKE @pat ORDER BY \"Name\"",
            new Dictionary<string, object?> { ["pat"] = "%أحمد%" });
        Assert.Single(liked.Rows);
        Assert.Equal("أحمد محمد", liked.Rows[0][0]);

        var injected = sys.Queries.RunSql(admin, "SELECT \"Name\" FROM \"Customers\" WHERE \"Name\" = @n",
            new Dictionary<string, object?> { ["n"] = "x' OR 1=1 --" });
        Assert.Empty(injected.Rows);

        var limited = sys.Queries.RunSql(admin, "SELECT \"Name\" FROM \"Customers\"", null, 1);
        Assert.Single(limited.Rows);
        Assert.True(limited.Truncated);
    }

    [Fact]
    public void RunSql_rejects_writes_multiple_statements_and_preserves_data()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        Save(sys, admin, t, new() { ["Name"] = "محفوظ" });

        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "UPDATE \"Customers\" SET \"Name\" = 'x'"));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "DELETE FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "INSERT INTO \"Customers\" (\"Name\") VALUES ('x')"));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT \"Name\" FROM \"Customers\"; DELETE FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "DROP TABLE \"Customers\""));

        var after = sys.Queries.Run(admin, TableQuery(t, fields: ["Name"]));
        Assert.Single(after.Rows);
        Assert.Equal("محفوظ", after.Rows[0][1]);
    }

    [Fact]
    public void RunSql_allows_with_select_keywords_in_literals_and_system_columns()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        Save(sys, admin, t, new() { ["Name"] = "أحمد" });

        var withSelect = sys.Queries.RunSql(admin, "WITH x AS (SELECT \"Name\" FROM \"Customers\") SELECT * FROM x");
        Assert.Single(withSelect.Rows);

        var literal = sys.Queries.RunSql(admin, "SELECT 'DELETE FROM Customers' AS Note, _created_at FROM \"Customers\"");
        Assert.Single(literal.Rows);
        Assert.Equal("DELETE FROM Customers", literal.Rows[0][0]);
        Assert.NotNull(literal.Rows[0][1]);

        // leading/trailing comments (the studio template starts with one) must not break the policy check,
        // and forbidden words inside comments must not false-positive
        var commented = sys.Queries.RunSql(admin, "-- تجريبي: DELETE ممنوع من هنا\nSELECT \"Name\" FROM \"Customers\" /* UPDATE أيضاً ممنوع */");
        Assert.Single(commented.Rows);
    }

    [Fact]
    public void RunSql_never_returns_secret_columns()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        Save(sys, admin, t, new() { ["Name"] = "أحمد", ["Pin"] = "1234" });
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT \"Pin\" FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT * FROM \"Customers\""));
    }

    [Fact]
    public void RunSql_error_message_is_readable_without_stack_trace()
    {
        var (_, sys, admin) = _env.NewSystem();
        TestEnv.AddCustomers(sys, admin);
        var ex = Assert.Throws<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT \"NoSuch\" FROM \"Customers\""));
        Assert.Contains("خطأ في تنفيذ SQL", ex.Message);
        Assert.DoesNotContain("HudHud360.", ex.Message);
        Assert.DoesNotContain("\n   at ", ex.Message);
    }

    [Fact]
    public void ReferencedTables_skips_string_literals()
    {
        var tables = QueryService.ReferencedTables("SELECT * FROM \"Orders\" o JOIN \"Customers\" c ON 1=1 WHERE o.x = 'from Fake'");
        Assert.Contains("Orders", tables);
        Assert.Contains("Customers", tables);
        Assert.DoesNotContain("Fake", tables);
    }

    [Fact]
    public void GetTableInfo_reports_live_pk_fk_and_count()
    {
        var (_, sys, admin) = _env.NewSystem();
        var customers = TestEnv.AddCustomers(sys, admin);
        var d = sys.Context.CloneDesign();
        var orders = DesignOps.AddTable(d, "الطلبات", "Orders");
        DesignOps.AddField(d, orders, "المبلغ", FieldType.Money, name: "Amount");
        var rel = DesignOps.AddField(d, orders, "العميل", FieldType.Relation, name: "Customer");
        rel.Settings.RelationTableId = customers.Id;
        sys.Context.SaveDesign(d, admin);

        var info = sys.Queries.GetTableInfo(admin, orders.Id);
        Assert.True(info.HasPrimaryKey);
        Assert.Contains(info.Columns, c => c.Name == SystemColumns.Id && c.PrimaryKeyOrdinal > 0);
        Assert.Contains(info.ForeignKeys, fk => fk.FromColumn == "Customer" && fk.ReferencedTable == "Customers");
        Assert.Equal(0, info.RowCount);
        Save(sys, admin, sys.Context.Design.Table("Orders")!, new() { ["Name"] = "طلب أول", ["Amount"] = 5 });
        Assert.Equal(1, sys.Queries.GetTableInfo(admin, orders.Id).RowCount);
    }

    [Fact]
    public void Saved_query_with_studio_metadata_persists_across_reopen()
    {
        var (info, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var q = new QueryDef
        {
            Name = "عملاء نشطون",
            TableId = t.Id,
            Description = "نشطون فقط",
            Category = "مبيعات",
            Favorite = true,
            Tags = ["سوق", "تقارير"],
            Sql = "SELECT \"Name\" FROM \"Customers\" WHERE \"Status\" = @Status",
            Parameters = [new QueryParameterDef { Name = "Status", Type = "choice", Choices = "نشط,موقوف", DefaultValue = "نشط", Required = true }]
        };
        q.Columns.Add(new QueryColumn { Alias = "t", Field = "Name" });
        var d = sys.Context.CloneDesign();
        d.Queries.Add(q);
        sys.Context.SaveDesign(d, admin);
        _env.Close(sys);

        var (sys2, admin2) = _env.Open(info.SystemId);
        var loaded = sys2.Context.Design.Queries.Single(x => x.Name == "عملاء نشطون");
        Assert.Equal("مبيعات", loaded.Category);
        Assert.True(loaded.Favorite);
        Assert.Contains("سوق", loaded.Tags);
        Assert.Equal("نشط", loaded.Parameters[0].DefaultValue);
        Assert.Contains("@Status", loaded.Sql);
        var r = sys2.Queries.RunSql(admin2, loaded.Sql!, new Dictionary<string, object?> { ["Status"] = "نشط" });
        Assert.Empty(r.Rows); // table saved, no matching rows yet — runs cleanly
    }

    [Fact]
    public void Edit_path_add_update_delete_and_validation_without_partial_writes()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = Save(sys, admin, t, new() { ["Name"] = "قبل", ["Balance"] = 10 });

        var updated = sys.Records.Save(admin, t, id, new Dictionary<string, object?> { ["Name"] = "بعد", ["Balance"] = 25 });
        Assert.Equal(id, updated.Id);
        var rows = sys.Records.List(admin, new RecordQuery { Table = t, Limit = 10 }).Rows;
        Assert.Single(rows);
        Assert.Equal("بعد", rows[0]["Name"]);

        // invalid content (required Name empty) must not create or modify anything
        var countBefore = sys.Records.List(admin, new RecordQuery { Table = t, Limit = 10 }).Total;
        var rejected = false;
        try
        {
            sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "" });
        }
        catch (Exception ex) when (ex is ValidationFailedException or HudHudException) { rejected = true; }
        Assert.True(rejected);
        Assert.Equal(countBefore, sys.Records.List(admin, new RecordQuery { Table = t, Limit = 10 }).Total);

        sys.Records.Delete(admin, t, id);
        Assert.Empty(sys.Records.List(admin, new RecordQuery { Table = t, Limit = 10 }).Rows);
    }

    [Fact]
    public void Csv_export_round_trips_arabic_commas_quotes_and_newlines()
    {
        var r = new QueryResult(
            ["c1", "c2"], ["الاسم", "ملاحظة"],
            [["أحمد, علي", "قال \"مرحبا\"\nثم مضى"], [null, 12.5]],
            "SELECT", false);
        var csv = ResultExport.ToCsv(r);
        Assert.StartsWith("\uFEFF", csv);
        var parsed = ResultExport.ParseCsv(csv);
        Assert.Equal(3, parsed.Count);
        Assert.Equal("أحمد, علي", parsed[1][0]);
        Assert.Equal("قال \"مرحبا\"\nثم مضى", parsed[1][1]);
        Assert.Equal("", parsed[2][0]);
        Assert.Equal("12.5", parsed[2][1]);

        var messy = ResultExport.ParseCsv("\"a\",\"b\r\n\"\"c\"\"\",d\n1,2,3\n");
        Assert.Equal(new[] { "a", "b\r\n\"c\"", "d" }, messy[0]);
        Assert.Equal(new[] { "1", "2", "3" }, messy[1]);
    }

    [Fact]
    public void Json_export_keeps_numbers_and_import_parses_objects()
    {
        var r = new QueryResult(["n", "s"], ["العدد", "الاسم"], [[42L, "أحمد"], [null, ""]], "SELECT", false);
        using var doc = JsonDocument.Parse(ResultExport.ToJson(r));
        var first = doc.RootElement[0];
        Assert.Equal(JsonValueKind.Number, first.GetProperty("العدد").ValueKind);
        Assert.Equal(42, first.GetProperty("العدد").GetInt32());
        Assert.Equal(JsonValueKind.Null, doc.RootElement[1].GetProperty("العدد").ValueKind);

        var imported = ResultExport.ParseJson("[{\"Name\":\"أحمد\",\"Qty\":3,\"Note\":null}]");
        var row = Assert.Single(imported);
        Assert.Equal("أحمد", row["Name"]);
        Assert.Equal("3", row["Qty"]);
        Assert.Equal("", row["Note"]);
        Assert.Throws<FormatException>(() => ResultExport.ParseJson("{\"Name\":\"x\"}"));
    }

    [Fact]
    public void Wrong_system_sql_cannot_read_another_systems_table()
    {
        var (_, sys1, admin1) = _env.NewSystem("نظام أ");
        var onlyA = AddTable(sys1, admin1, "جدول أ فقط", "OnlyInA");
        Save(sys1, admin1, onlyA, new() { ["Name"] = "بيان أ" });

        var (_, sys2, admin2) = _env.NewSystem("نظام ب");
        Assert.ThrowsAny<HudHudException>(() => sys2.Queries.RunSql(admin2, "SELECT \"Name\" FROM \"OnlyInA\""));
        Assert.Equal(1, sys1.Queries.Run(admin1, TableQuery(onlyA, fields: ["Name"])).Rows.Count);
    }

    [Fact]
    public void RunPage_beyond_limit_is_a_readable_validation_error()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        Save(sys, admin, t, new() { ["Name"] = "أحمد" });
        var q = TableQuery(t, limit: 10, fields: ["Name"]);
        var ex = Assert.Throws<HudHudException>(() => sys.Queries.RunPage(admin, q, 10, 100));
        Assert.Contains("تجاوزت الصفحة", ex.Message);
    }

    // ---------------- source guards (App is not referenced by this project) ----------------

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "HudHud360.sln"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("HudHud360.sln");
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { Root() }.Concat(parts).ToArray()));

    [Fact]
    public void QueryGrid_binds_real_row_objects_not_raw_arrays()
    {
        var src = Read("src", "HudHud360.App", "Office", "OfficeViews.cs");
        Assert.Contains("class QueryGridRow", src);
        Assert.Contains("this[string key]", src);
        Assert.Contains("NullDisplayConverter", src);
        Assert.DoesNotContain("g.ItemsSource = r.Rows;", src);
    }

    [Fact]
    public void QueryStudio_wires_explorer_editor_and_readonly_sql()
    {
        var designer = Read("src", "HudHud360.App", "Studio", "QueriesDesigner.cs");
        Assert.Contains("فتح كجدول", designer);
        Assert.Contains("OpenTableAsync", designer);
        Assert.Contains("RunSql", designer);
        Assert.Contains("GetTableInfo", designer);
        Assert.Contains("RequestEditMode", designer);
        var editor = Read("src", "HudHud360.App", "Studio", "QuerySqlEditor.cs");
        Assert.Contains("RichTextBox", editor);
        Assert.Contains("CompletionProvider", editor);
    }
}
