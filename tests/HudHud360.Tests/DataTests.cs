using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Design;
using HudHud360.Engines.Records;
using HudHud360.Engines.System;

namespace HudHud360.Tests;

[Trait("Category", "IntegrationTests")]
public class SchemaAndRecordTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private static List<string> Columns(SystemServices sys, string table)
    {
        using var c = sys.Context.Db.Open();
        return c.Query<string>($"SELECT name FROM pragma_table_info('{table}')").ToList();
    }

    [Fact]
    public void Creating_a_table_creates_a_real_sqlite_table_with_columns()
    {
        var (_, sys, admin) = _env.NewSystem();
        TestEnv.AddCustomers(sys, admin);
        var cols = Columns(sys, "Customers");
        Assert.Contains("Name", cols); Assert.Contains("Phone", cols); Assert.Contains("Balance", cols);
        Assert.Contains(SystemColumns.CreatedAt, cols); Assert.Contains(SystemColumns.Id, cols);
    }

    [Fact]
    public void Crud_with_validation_audit_and_secret_encryption()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "شركة الأمل", ["Phone"] = "0555123456", ["Balance"] = "1500.5", ["Status"] = "نشط", ["Pin"] = "9876" }).Id;
        var row = sys.Records.Get(admin, t, id)!;
        Assert.Equal("شركة الأمل", row["Name"]);
        Assert.Equal(1500.5m, Convert.ToDecimal(row["Balance"]));
        Assert.Equal(RecordService.Mask, row["Pin"]);
        using (var c = sys.Context.Db.Open())
            Assert.StartsWith("enc1:", c.ExecuteScalar<string>("SELECT Pin FROM Customers WHERE id = @id", new { id }));
        Assert.Equal("9876", sys.Records.RevealSecret(admin, t, id, t.Field("Pin")!.Id));

        sys.Records.Save(admin, t, id, new Dictionary<string, object?> { ["Balance"] = 2000 });
        Assert.Equal(2000m, Convert.ToDecimal(sys.Records.Get(admin, t, id)!["Balance"]));

        var ex = Assert.Throws<ValidationFailedException>(() => sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Phone"] = "123" }));
        Assert.Contains(ex.Errors, e => e.Message.Contains("رقم هاتف غير صالح"));
        var ex2 = Assert.Throws<ValidationFailedException>(() => sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Phone"] = "0555123456" }));
        Assert.Contains(ex2.Errors, e => e.Message.Contains("مطلوب"));

        sys.Records.Delete(admin, t, id, "اختبار");
        Assert.Null(sys.Records.Get(admin, t, id));
        var ops = sys.Audit.Query(new AuditFilter(), admin).Select(a => a.Operation).ToList();
        Assert.Contains("إضافة", ops); Assert.Contains("تعديل", ops); Assert.Contains("حذف", ops);
        Assert.True(sys.Audit.VerifyChain().Intact);
    }

    [Fact]
    public void Renaming_a_field_and_changing_its_type_preserves_data()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أ", ["Phone"] = "0500000001" }).Id;
        var d = sys.Context.CloneDesign();
        var dt = d.Table("Customers")!;
        dt.Field("Phone")!.Name = "Mobile";
        dt.Field("Balance")!.Type = FieldType.Decimal;
        var plan = sys.Context.SaveDesign(d, admin.UserName);
        Assert.True(plan.HasChanges);
        var cols = Columns(sys, "Customers");
        Assert.Contains("Mobile", cols); Assert.DoesNotContain("Phone", cols);
        Assert.Equal("0500000001", sys.Records.Get(admin, sys.Context.Design.Table("Customers")!, id)!["Mobile"]);
    }

    [Fact]
    public void Removing_a_field_retires_the_column_instead_of_dropping_data()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "ب", ["Phone"] = "0500000002" });
        var d = sys.Context.CloneDesign();
        d.Table("Customers")!.Fields.RemoveAll(f => f.Name == "Phone");
        var plan = sys.Context.Schema.Plan(d);
        Assert.True(plan.RequiresBackup);
        sys.Context.SaveDesign(d, admin.UserName, approvedPlan: plan);
        var cols = Columns(sys, "Customers");
        Assert.DoesNotContain("Phone", cols);
        Assert.Contains(cols, c => c.StartsWith("_retired_") && c.Contains("Phone"));
    }

    [Fact]
    public void Relations_enforce_restrict_and_cascade()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        var cust = DesignOps.AddTable(d, "العملاء", "Customers");
        var inv = DesignOps.AddTable(d, "الفواتير", "Invoices");
        var line = DesignOps.AddTable(d, "البنود", "Lines");
        DesignOps.AddRelation(d, cust, inv, RelationType.OneToMany, ReferentialAction.Restrict);
        DesignOps.AddRelation(d, inv, line, RelationType.OneToMany, ReferentialAction.Cascade);
        sys.Context.SaveDesign(d, admin.UserName);
        var D = sys.Context.Design;
        var c1 = sys.Records.Save(admin, D.Table("Customers")!, null, new Dictionary<string, object?> { ["Name"] = "عميل" }).Id;
        var i1 = sys.Records.Save(admin, D.Table("Invoices")!, null, new Dictionary<string, object?> { ["Name"] = "ف1", ["CustomersId"] = c1 }).Id;
        sys.Records.Save(admin, D.Table("Lines")!, null, new Dictionary<string, object?> { ["Name"] = "بند", ["InvoicesId"] = i1 });
        Assert.False(sys.Records.AnalyzeDelete(D.Table("Customers")!, c1).CanDelete);
        Assert.ThrowsAny<HudHudException>(() => sys.Records.Delete(admin, D.Table("Customers")!, c1));
        sys.Records.Delete(admin, D.Table("Invoices")!, i1);
        Assert.Equal(0, sys.Records.Count(admin, D.Table("Lines")!));
        Assert.ThrowsAny<HudHudException>(() => sys.Records.Save(admin, D.Table("Invoices")!, null, new Dictionary<string, object?> { ["Name"] = "x", ["CustomersId"] = 999 }));
    }

    [Fact]
    public void Many_to_many_creates_junction_table_with_unique_pair()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        var a = DesignOps.AddTable(d, "الكتب", "Books"); var b = DesignOps.AddTable(d, "المؤلفون", "Authors");
        var rel = DesignOps.AddRelation(d, a, b, RelationType.ManyToMany);
        sys.Context.SaveDesign(d, admin.UserName);
        var j = sys.Context.Design.Table(rel.JunctionTableId)!;
        Assert.True(j.IsJunction);
        var bk = sys.Records.Save(admin, sys.Context.Design.Table("Books")!, null, new Dictionary<string, object?> { ["Name"] = "ك" }).Id;
        var au = sys.Records.Save(admin, sys.Context.Design.Table("Authors")!, null, new Dictionary<string, object?> { ["Name"] = "م" }).Id;
        sys.Records.Save(admin, j, null, new Dictionary<string, object?> { ["BooksId"] = bk, ["AuthorsId"] = au });
        Assert.ThrowsAny<HudHudException>(() => sys.Records.Save(admin, j, null, new Dictionary<string, object?> { ["BooksId"] = bk, ["AuthorsId"] = au }));
    }

    [Fact]
    public void Unique_field_rejects_duplicates_and_autonumber_increments()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        var t = DesignOps.AddTable(d, "الأصناف", "Items");
        var code = DesignOps.AddField(d, t, "الكود", FieldType.ShortText, name: "Code"); code.Unique = true;
        var no = DesignOps.AddField(d, t, "الرقم", FieldType.AutoNumber, name: "No"); no.Settings.AutoNumberPrefix = "IT-";
        sys.Context.SaveDesign(d, admin.UserName);
        var items = sys.Context.Design.Table("Items")!;
        var a = sys.Records.Save(admin, items, null, new Dictionary<string, object?> { ["Name"] = "1", ["Code"] = "A1" }).Id;
        var b = sys.Records.Save(admin, items, null, new Dictionary<string, object?> { ["Name"] = "2", ["Code"] = "A2" }).Id;
        Assert.ThrowsAny<HudHudException>(() => sys.Records.Save(admin, items, null, new Dictionary<string, object?> { ["Name"] = "3", ["Code"] = "A1" }));
        Assert.Equal("IT-00001", sys.Records.Get(admin, items, a)!["No"]);
        Assert.Equal("IT-00002", sys.Records.Get(admin, items, b)!["No"]);
    }

    [Fact]
    public void Secret_fields_only_allow_emptiness_filters()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        var t = DesignOps.AddTable(d, "الحسابات", "Accounts");
        DesignOps.AddField(d, t, "الرمز السري", FieldType.Secret, name: "Pin");
        sys.Context.SaveDesign(d, admin.UserName);
        var acc = sys.Context.Design.Table("Accounts")!;
        sys.Records.Save(admin, acc, null, new Dictionary<string, object?> { ["Name"] = "أ", ["Pin"] = "1234" });
        sys.Records.Save(admin, acc, null, new Dictionary<string, object?> { ["Name"] = "ب" });
        // comparing ciphertext would silently return nothing: it is rejected with a clear validation error
        var ex = Assert.ThrowsAny<HudHudException>(() => sys.Records.List(admin, new RecordQuery { Table = acc, Filter = ConditionNode.Compare("Pin", CompareOp.Equals, "1234") }));
        Assert.Equal(ErrorCategory.Validation, ex.Category);
        Assert.ThrowsAny<HudHudException>(() => sys.Records.List(admin, new RecordQuery { Table = acc, Filter = ConditionNode.Compare("Pin", CompareOp.StartsWith, "1") }));
        Assert.Single(sys.Records.List(admin, new RecordQuery { Table = acc, Filter = ConditionNode.Compare("Pin", CompareOp.IsNotEmpty, null) }).Rows);
        Assert.Single(sys.Records.List(admin, new RecordQuery { Table = acc, Filter = ConditionNode.Compare("Pin", CompareOp.IsEmpty, null) }).Rows);
    }

    [Fact]
    public void Sql_injection_in_values_and_search_is_harmless()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var evil = "x'); DROP TABLE Customers; --";
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = evil }).Id;
        Assert.Equal(evil, sys.Records.Get(admin, t, id)!["Name"]);
        var r = sys.Records.List(admin, new RecordQuery { Table = t, SearchText = "' OR 1=1 --" });
        Assert.Empty(r.Rows);
        var r2 = sys.Records.List(admin, new RecordQuery { Table = t, Filter = ConditionNode.Compare("Name", CompareOp.Equals, "' OR '1'='1") });
        Assert.Empty(r2.Rows);
        Assert.Equal(1, sys.Records.Count(admin, t));
    }

    [Fact]
    public void Archive_restore_duplicate_and_bulk_update()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "ج", ["Status"] = "نشط" }).Id;
        var dup = sys.Records.Duplicate(admin, t, id);
        Assert.Equal(2, sys.Records.Count(admin, t));
        sys.Records.SetArchived(admin, t, id, true);
        Assert.Equal(1, sys.Records.List(admin, new RecordQuery { Table = t }).Total);
        sys.Records.SetArchived(admin, t, id, false);
        Assert.Equal(2, sys.Records.BulkUpdate(admin, t, [id, dup], t.Field("Status")!.Id, "موقوف"));
        Assert.All(sys.Records.List(admin, new RecordQuery { Table = t }).Rows, r => Assert.Equal("موقوف", r["Status"]));
    }
}
