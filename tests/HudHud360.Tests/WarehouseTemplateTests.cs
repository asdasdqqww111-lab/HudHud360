using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Inventory;
using HudHud360.Engines.System;
using HudHud360.Engines.Templates;
using HudHud360.Security;
using Xunit;
using S = HudHud360.Domain.Platform.InventorySchema;

namespace HudHud360.Tests;

/// <summary>Template «هدهد — إدارة المخازن» (warehouse-pro): 35 scenarios against a real system database, the real engine and the platform RBAC.</summary>
public sealed class WarehouseTemplateTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private InventoryService Inv => _sys.Inventory;
    public void Dispose() => _env.Dispose();

    public WarehouseTemplateTests()
    {
        (_, _sys, _admin) = _env.NewSystem("", WarehouseTemplate.Id);
    }

    // ------------------------------------------------------------------ helpers
    private TableDef T(string name) => _sys.Context.Design.Table(name)!;

    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;

    private long Unit(string name) => Save(S.Units, new() { ["Name"] = name, ["IsActive"] = true });
    private long Item(string code, long baseUnit, double? reorder = null) =>
        Save(S.Items, new() { ["Code"] = code, ["Name"] = "صنف " + code, ["ItemType"] = "مخزني", ["BaseUnitID"] = baseUnit, ["IsActive"] = true, ["ReorderLevel"] = reorder });
    private long ItemUnit(long item, long unit, double factor, bool isBase = false) =>
        Save(S.ItemUnits, new() { ["ItemID"] = item, ["UnitID"] = unit, ["ConversionFactor"] = factor, ["IsBaseUnit"] = isBase, ["IsActive"] = true });
    private long Warehouse(string name) => Save(S.Warehouses, new() { ["Code"] = name, ["Name"] = name, ["IsActive"] = true });

    private long Doc(string type, long? wh = null, long? src = null, long? dst = null, string date = "2026-01-10", UserSession? s = null) =>
        Save(S.Documents, new() { ["DocumentType"] = type, ["DocumentDate"] = date, ["WarehouseID"] = wh, ["SourceWarehouseID"] = src, ["DestinationWarehouseID"] = dst }, s);

    private long Line(long doc, long item, long unit, double qty, UserSession? s = null) =>
        Save(S.DocumentLines, new() { ["DocumentID"] = doc, ["ItemID"] = item, ["UnitID"] = unit, ["EnteredQuantity"] = qty }, s);

    private PostResult Flow(long doc, UserSession? s = null) { Inv.Submit(s ?? _admin, doc); Inv.Approve(s ?? _admin, doc); return Inv.Post(s ?? _admin, doc); }

    private long PostSimple(string type, long wh, long item, long unit, double qty, string date = "2026-01-10")
    {
        var d = Doc(type, wh, date: date); Line(d, item, unit, qty); Flow(d); return d;
    }

    private decimal Bal(long item, long wh) => Inv.Balance(item, wh);
    private string Status(long doc) => Values.Text(Inv.Document(doc)["Status"]);

    private void Setting(bool? allowNegative = null, int? decimals = null, bool? requireApproval = null) =>
        Save(S.Settings, new() { ["Name"] = "الإعدادات", ["AllowNegativeStock"] = allowNegative ?? true, ["QuantityDecimals"] = (long)(decimals ?? 3), ["RequireApproval"] = requireApproval ?? true, ["EnableAlerts"] = true });

    private long CountRows(string table, string where = "1=1", object? p = null)
    {
        using var c = _sys.Context.Db.Open();
        return c.ExecuteScalar<long>($"SELECT COUNT(*) FROM \"{T(table).Name}\" WHERE {where}", p);
    }

    private UserSession User(string roleName)
    {
        var role = _sys.Users.FindRole(roleName) ?? throw new InvalidOperationException(roleName);
        var name = "u" + Math.Abs(roleName.GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = name, DisplayName = roleName, RoleIds = [role.Id] }, "User@12345");
        return _sys.Login(name, "User@12345");
    }

    private (long Pcs, long Box, long Item, long A, long B) Basic()
    {
        var pcs = Unit("حبة"); var box = Unit("كرتون");
        var item = Item("A1", pcs);
        ItemUnit(item, pcs, 1, true); ItemUnit(item, box, 12);
        return (pcs, box, item, Warehouse("الرئيسي"), Warehouse("الفرعي"));
    }

    // ------------------------------------------------------------------ 01–05 template, structure, isolation
    [Fact]
    public void W01_Template_Registered_And_System_Created_Empty_With_Default_Name()
    {
        var tpl = TemplateCatalog.Find(WarehouseTemplate.Id)!;
        Assert.Equal("هدهد — إدارة المخازن", tpl.Name);
        Assert.Equal("هدهد لإدارة المخازن", tpl.DefaultSystemName);
        Assert.Equal("هدهد لإدارة المخازن", _sys.Context.Info.Name);
        Assert.True(_sys.Context.Design.Inventory?.Enabled);
        Assert.Empty(DesignValidator.Validate(_sys.Context.Design));
        Assert.All(_sys.Context.Design.Tables, t => Assert.Equal(0, _sys.Records.Count(_admin, t)));   // no demo data
    }

    [Fact]
    public void W02_Required_Tables_Fields_And_No_EAV()
    {
        foreach (var (table, fields) in S.Required)
        {
            var t = T(table);
            Assert.NotNull(t);
            foreach (var (f, type) in fields) Assert.Equal(type, t.Field(f)?.Type);
        }
        foreach (var n in new[] { S.Items, S.Categories, S.Warehouses, S.Units, S.ItemUnits, S.Suppliers, S.Recipients, S.Documents, S.DocumentLines, S.StockMovements,
                     S.StockCounts, S.StockCountLines, S.StockAdjustments, S.Settings, S.NumberSeries, S.AlertRules, S.Alerts, S.CustomLists })
            Assert.NotNull(T(n));
        Assert.DoesNotContain(_sys.Context.Design.Tables, t => t.Fields.Count(f => f.Name is "AttributeName" or "AttributeValue" or "EntityName") >= 2);
        var lines = T(S.DocumentLines);
        foreach (var f in new[] { "ItemID", "UnitID", "EnteredQuantity", "ConversionFactor", "BaseQuantity" }) Assert.NotNull(lines.Field(f));
        var mv = T(S.StockMovements);
        foreach (var f in new[] { "MovementNumber", "DocumentID", "DocumentLineID", "ItemID", "WarehouseID", "MovementType", "Quantity", "BaseQuantity", "UnitID", "ConversionFactor", "MovementDate", "PostedAt", "ReversalOfMovementID" })
            Assert.NotNull(mv.Field(f));
    }

    [Fact]
    public void W03_Relations_Are_Real_Foreign_Keys()
    {
        using var c = _sys.Context.Db.Open();
        var fks = c.Query<string>($"SELECT \"from\" FROM pragma_foreign_key_list('{T(S.DocumentLines).Name}')").ToList();
        Assert.Contains("DocumentID", fks); Assert.Contains("ItemID", fks); Assert.Contains("UnitID", fks);
        var mfks = c.Query<string>($"SELECT \"from\" FROM pragma_foreign_key_list('{T(S.StockMovements).Name}')").ToList();
        Assert.Contains("ReversalOfMovementID", mfks); Assert.Contains("WarehouseID", mfks);
        Assert.Contains("ParentCategoryID", c.Query<string>($"SELECT \"from\" FROM pragma_foreign_key_list('{T(S.Categories).Name}')"));
        Assert.True(_sys.Context.Design.Relations.Count >= 30);
    }

    [Fact]
    public void W04_Each_System_Has_Own_Database_And_Template_Is_Untouched()
    {
        var (_, other, otherAdmin) = _env.NewSystem("مخازن ٢", WarehouseTemplate.Id);
        Unit("حبة");
        Assert.Equal(1, _sys.Records.Count(_admin, T(S.Units)));
        Assert.Equal(0, other.Records.Count(otherAdmin, other.Context.Design.Table(S.Units)!));
        Assert.NotEqual(_sys.Context.Paths.Database, other.Context.Paths.Database);
        var fresh = TemplateCatalog.Find(WarehouseTemplate.Id)!.Build();
        Assert.Equal(fresh.Design.Tables.Select(t => t.Name).OrderBy(n => n), other.Context.Design.Tables.Select(t => t.Name).OrderBy(n => n));
        _env.Close(other);
    }

    [Fact]
    public void W05_Unlimited_Warehouses()
    {
        for (var i = 1; i <= 7; i++) Warehouse("مخزن " + i);
        Assert.Equal(7, _sys.Records.Count(_admin, T(S.Warehouses)));
    }

    // ------------------------------------------------------------------ 06–08 units
    [Fact]
    public void W06_Invalid_Factors_Are_Refused()
    {
        var pcs = Unit("حبة"); var box = Unit("كرتون"); var item = Item("A1", pcs);
        Assert.ThrowsAny<HudHudException>(() => ItemUnit(item, box, 0));
        Assert.ThrowsAny<HudHudException>(() => ItemUnit(item, box, -3));
        Assert.ThrowsAny<HudHudException>(() => ItemUnit(item, pcs, 5, isBase: true));   // base unit factor must be 1
        ItemUnit(item, box, 12);
        Assert.ThrowsAny<Exception>(() => ItemUnit(item, box, 24));                     // duplicate item/unit
    }

    [Fact]
    public void W07_Unit_Not_Defined_For_Item_Is_Refused()
    {
        var (pcs, _, item, a, _) = Basic();
        var kg = Unit("كيلو");
        var d = Doc(S.TypeIn, a);
        Assert.ThrowsAny<HudHudException>(() => Line(d, item, kg, 5));
        Line(d, item, pcs, 5);
    }

    [Fact]
    public void W08_Conversion_To_Base_Quantity_On_Entry()
    {
        var (_, box, item, a, _) = Basic();
        var d = Doc(S.TypeIn, a); var l = Line(d, item, box, 3);
        var row = _sys.Context.Repository.Get(T(S.DocumentLines), l)!;
        Assert.Equal(12m, Convert.ToDecimal(row["ConversionFactor"]));
        Assert.Equal(36m, Convert.ToDecimal(row["BaseQuantity"]));
        Flow(d);
        Assert.Equal(36m, Bal(item, a));
    }

    // ------------------------------------------------------------------ 09–15 balance engine
    [Fact]
    public void W09_Balances_Start_At_Zero_Inbound_Adds_Outbound_Subtracts()
    {
        var (pcs, _, item, a, _) = Basic();
        Assert.Equal(0m, Bal(item, a));
        PostSimple(S.TypeIn, a, item, pcs, 10);
        PostSimple(S.TypeOut, a, item, pcs, 4);
        Assert.Equal(6m, Bal(item, a));
    }

    [Fact]
    public void W10_Negative_Quantity_Inverts_Effect()
    {
        var (pcs, _, item, a, _) = Basic();
        PostSimple(S.TypeIn, a, item, pcs, 10);
        PostSimple(S.TypeIn, a, item, pcs, -3);    // negative inbound reduces
        PostSimple(S.TypeOut, a, item, pcs, -2);   // negative outbound increases
        Assert.Equal(9m, Bal(item, a));
    }

    [Fact]
    public void W11_Zero_Quantity_Has_No_Effect()
    {
        var (pcs, _, item, a, _) = Basic();
        var d = Doc(S.TypeIn, a); Line(d, item, pcs, 0); Line(d, item, pcs, 5);
        var r = Flow(d);
        Assert.Equal(1, r.SkippedZeroLines);
        Assert.Single(r.MovementIds);
        Assert.Equal(5m, Bal(item, a));
    }

    [Fact]
    public void W12_Negative_Balance_Allowed_By_Default()
    {
        var (pcs, _, item, a, _) = Basic();
        PostSimple(S.TypeOut, a, item, pcs, 7);
        Assert.Equal(-7m, Bal(item, a));
        Assert.Equal(1, Inv.Stats(_admin).NegativeBalances);
    }

    [Fact]
    public void W13_Negative_Balance_Blocked_When_Setting_Disabled()
    {
        var (pcs, _, item, a, _) = Basic();
        Setting(allowNegative: false);
        PostSimple(S.TypeIn, a, item, pcs, 5);
        var d = Doc(S.TypeOut, a); Line(d, item, pcs, 8);
        Inv.Submit(_admin, d); Inv.Approve(_admin, d);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(_admin, d));
        Assert.Equal(5m, Bal(item, a));
        Assert.Equal(S.Approved, Status(d));
    }

    [Fact]
    public void W14_Only_Posted_Documents_Count()
    {
        var (pcs, _, item, a, _) = Basic();
        var d1 = Doc(S.TypeIn, a); Line(d1, item, pcs, 5);                                  // draft
        var d2 = Doc(S.TypeIn, a); Line(d2, item, pcs, 6); Inv.Submit(_admin, d2);          // pending
        var d3 = Doc(S.TypeIn, a); Line(d3, item, pcs, 7); Inv.Submit(_admin, d3); Inv.Approve(_admin, d3);   // approved
        Assert.Equal(0m, Bal(item, a));
        Assert.Equal(0, CountRows(S.StockMovements));
        Inv.Post(_admin, d3);
        Assert.Equal(7m, Bal(item, a));
    }

    [Fact]
    public void W15_Central_Rounding_From_Settings()
    {
        var (pcs, _, item, a, _) = Basic();
        Setting(decimals: 2);
        var d = Doc(S.TypeIn, a); var l = Line(d, item, pcs, 1.23456);
        Assert.Equal(1.23m, Convert.ToDecimal(_sys.Context.Repository.Get(T(S.DocumentLines), l)!["BaseQuantity"]));
        Flow(d);
        Assert.Equal(1.23m, Bal(item, a));
        Assert.ThrowsAny<HudHudException>(() => Setting(decimals: 9));
    }

    // ------------------------------------------------------------------ 16–21 workflow, immutability, reversal
    [Fact]
    public void W16_Only_Valid_Transitions()
    {
        var (pcs, _, item, a, _) = Basic();
        var d = Doc(S.TypeIn, a); Line(d, item, pcs, 5);
        Assert.Equal(S.Draft, Status(d));
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(_admin, d));       // approval required
        Assert.ThrowsAny<HudHudException>(() => Inv.Approve(_admin, d));    // not submitted
        Inv.Submit(_admin, d);
        Assert.ThrowsAny<HudHudException>(() => Inv.Reject(_admin, d, ""));   // reason required
        Inv.Reject(_admin, d, "كمية خاطئة");
        Assert.Equal(S.Rejected, Status(d));
        Inv.Reopen(_admin, d); Inv.Submit(_admin, d); Inv.Approve(_admin, d); Inv.Post(_admin, d);
        Assert.Equal(S.Posted, Status(d));
        Assert.ThrowsAny<HudHudException>(() => Inv.Cancel(_admin, d, "x"));  // posted cannot be cancelled
        var c = Doc(S.TypeIn, a); Line(c, item, pcs, 1);
        Inv.Cancel(_admin, c, "مكرر");
        Assert.Equal(S.Cancelled, Status(c));
        Assert.ThrowsAny<HudHudException>(() => Inv.Submit(_admin, c));
    }

    [Fact]
    public void W17_No_Double_Posting()
    {
        var (pcs, _, item, a, _) = Basic();
        var d = PostSimple(S.TypeIn, a, item, pcs, 5);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(_admin, d));
        Assert.Equal(5m, Bal(item, a));
        Assert.Equal(1, CountRows(S.StockMovements));
    }

    [Fact]
    public void W18_Posted_Documents_And_Movements_Are_Immutable()
    {
        var (pcs, _, item, a, _) = Basic();
        var d = Doc(S.TypeIn, a); var l = Line(d, item, pcs, 5); var r = Flow(d);
        Assert.ThrowsAny<HudHudException>(() => Save(S.Documents, new() { ["Notes"] = "تعديل" }, id: d));
        Assert.ThrowsAny<HudHudException>(() => Save(S.DocumentLines, new() { ["EnteredQuantity"] = 50d }, id: l));
        Assert.ThrowsAny<HudHudException>(() => Line(d, item, pcs, 1));
        Assert.ThrowsAny<HudHudException>(() => _sys.Records.Delete(_admin, T(S.Documents), d));
        Assert.ThrowsAny<HudHudException>(() => _sys.Records.Delete(_admin, T(S.DocumentLines), l));
        var m = r.MovementIds[0];
        Assert.ThrowsAny<HudHudException>(() => Save(S.StockMovements, new() { ["Quantity"] = 99d }, id: m));
        Assert.ThrowsAny<HudHudException>(() => _sys.Records.Delete(_admin, T(S.StockMovements), m));
        Assert.ThrowsAny<HudHudException>(() => _sys.Records.SetArchived(_admin, T(S.StockMovements), m, true));
        Assert.Equal(5m, Bal(item, a));
    }

    [Fact]
    public void W19_Engine_Only_Tables_Refuse_Manual_Writes()
    {
        var (_, _, item, a, _) = Basic();
        Assert.ThrowsAny<HudHudException>(() => Save(S.StockMovements, new() { ["ItemID"] = item, ["WarehouseID"] = a, ["Quantity"] = 5d, ["BalanceEffect"] = 5d }));
        Assert.ThrowsAny<HudHudException>(() => Save(S.StockBalances, new() { ["ItemID"] = item, ["WarehouseID"] = a, ["Quantity"] = 5d }));
        Assert.ThrowsAny<HudHudException>(() => Save(S.Alerts, new() { ["Message"] = "x" }));
        Assert.Equal(0m, Bal(item, a));
    }

    [Fact]
    public void W20_Reversal_Restores_Balance_And_Is_Once_Only()
    {
        var (pcs, _, item, a, _) = Basic();
        PostSimple(S.TypeIn, a, item, pcs, 10);
        var d = PostSimple(S.TypeOut, a, item, pcs, 4);
        Assert.ThrowsAny<HudHudException>(() => Inv.Reverse(_admin, d, ""));
        var r = Inv.Reverse(_admin, d, "صرف خاطئ");
        Assert.Equal(10m, Bal(item, a));
        Assert.Equal(S.Reversed, Status(d));
        Assert.Single(r.MovementIds);
        Assert.Equal(1, CountRows(S.StockMovements, "\"IsReversal\" = 1 AND \"ReversalOfMovementID\" IS NOT NULL"));
        Assert.ThrowsAny<HudHudException>(() => Inv.Reverse(_admin, d, "مرة أخرى"));
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(_admin, d));
        Assert.Equal(3, CountRows(S.StockMovements));   // nothing deleted: original + reversal kept
    }

    [Fact]
    public void W21_Document_Type_Is_Immutable_And_Numbers_Are_Independent()
    {
        var (pcs, _, item, a, _) = Basic();
        var d1 = Doc(S.TypeIn, a); var d2 = Doc(S.TypeIn, a); var o1 = Doc(S.TypeOut, a);
        Assert.Equal("IN-000001", Values.Text(Inv.Document(d1)["DocumentNumber"]));
        Assert.Equal("IN-000002", Values.Text(Inv.Document(d2)["DocumentNumber"]));
        Assert.Equal("OUT-000001", Values.Text(Inv.Document(o1)["DocumentNumber"]));
        Assert.ThrowsAny<HudHudException>(() => Save(S.Documents, new() { ["DocumentType"] = S.TypeOut }, id: d1));
        Save(S.NumberSeries, new() { ["DocumentType"] = S.TypeIn, ["Prefix"] = "W-", ["Padding"] = 3L });
        var d3 = Doc(S.TypeIn, a);
        Assert.Equal("W-003", Values.Text(Inv.Document(d3)["DocumentNumber"]));
        try { Save(S.Documents, new() { ["DocumentNumber"] = "X-1" }, id: d3); } catch (HudHudException) { }
        Assert.Equal("W-003", Values.Text(Inv.Document(d3)["DocumentNumber"]));   // engine field is never user-editable
        Line(d1, item, pcs, 1); var r = Flow(d1);
        Assert.NotEqual(d1.ToString(), Values.Text(Inv.Document(d1)["DocumentNumber"]));
        Assert.StartsWith("MOV-", Values.Text(_sys.Context.Repository.Get(T(S.StockMovements), r.MovementIds[0])!["MovementNumber"]));
    }

    // ------------------------------------------------------------------ 22–24 transfers
    [Fact]
    public void W22_Transfer_Requires_Different_Warehouses_And_Positive_Quantity()
    {
        var (pcs, _, item, a, _) = Basic();
        Assert.ThrowsAny<HudHudException>(() => Doc(S.TypeTransfer, src: a, dst: a));
        var t = Doc(S.TypeTransfer, src: a, dst: Warehouse("ثالث"));
        Assert.ThrowsAny<HudHudException>(() => Line(t, item, pcs, 0));
        Assert.ThrowsAny<HudHudException>(() => Line(t, item, pcs, -2));
    }

    [Fact]
    public void W23_Transfer_Moves_Stock_And_Is_Excluded_From_Inbound_Outbound_Stats()
    {
        var (pcs, box, item, a, b) = Basic();
        PostSimple(S.TypeIn, a, item, pcs, 30);
        var t = Doc(S.TypeTransfer, src: a, dst: b); Line(t, item, box, 2);
        var r = Flow(t);
        Assert.Equal(2, r.MovementIds.Count);
        Assert.Equal(6m, Bal(item, a)); Assert.Equal(24m, Bal(item, b));
        Assert.Equal(30m, Inv.Balance(item));
        var st = Inv.Stats(_admin);
        Assert.Equal(30m, st.Inbound); Assert.Equal(0m, st.Outbound); Assert.Equal(24m, st.Transfers);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(_admin, t));
    }

    [Fact]
    public void W24_Transfer_Is_Atomic()
    {
        var (pcs, _, item, a, b) = Basic();
        var item2 = Item("B2", pcs); ItemUnit(item2, pcs, 1, true);
        PostSimple(S.TypeIn, a, item, pcs, 5);
        var t = Doc(S.TypeTransfer, src: a, dst: b); Line(t, item, pcs, 3); Line(t, item2, pcs, 10);
        Inv.Submit(_admin, t); Inv.Approve(_admin, t);
        Setting(allowNegative: false);
        var before = CountRows(S.StockMovements);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(_admin, t));
        Assert.Equal(before, CountRows(S.StockMovements));
        Assert.Equal(5m, Bal(item, a)); Assert.Equal(0m, Bal(item, b)); Assert.Equal(0m, Bal(item2, b));
        Assert.Equal(S.Approved, Status(t));
        var failed = _sys.Audit.Query(new AuditFilter { TableId = T(S.Documents).Id, RecordId = t }, _admin);
        Assert.Contains(failed, e => e.Result == "فشل");
    }

    // ------------------------------------------------------------------ 25–26 counts & adjustments
    [Fact]
    public void W25_Count_Approval_Does_Not_Change_Balance_Only_Posted_Adjustment_Does()
    {
        var (pcs, _, item, a, _) = Basic();
        PostSimple(S.TypeIn, a, item, pcs, 20);
        var cnt = Save(S.StockCounts, new() { ["WarehouseID"] = a, ["CountDate"] = "2026-01-15" });
        Assert.StartsWith("CNT-", Values.Text(Inv.Count(cnt)["CountNumber"]));
        Assert.True(Inv.LoadCount(_admin, cnt) >= 1);
        long line; using (var c = _sys.Context.Db.Open())
            line = c.ExecuteScalar<long>($"SELECT \"id\" FROM \"{T(S.StockCountLines).Name}\" WHERE \"StockCountID\" = @cnt AND \"ItemID\" = @item", new { cnt, item });
        Assert.Equal(20m, Convert.ToDecimal(_sys.Context.Repository.Get(T(S.StockCountLines), line)!["BookQuantity"]));
        Save(S.StockCountLines, new() { ["ActualQuantity"] = 17d, ["BookQuantity"] = 999d }, id: line);   // book quantity is engine-computed
        var row = _sys.Context.Repository.Get(T(S.StockCountLines), line)!;
        Assert.Equal(20m, Convert.ToDecimal(row["BookQuantity"]));
        Assert.Equal(-3m, Convert.ToDecimal(row["DifferenceQuantity"]));
        Inv.SubmitCount(_admin, cnt); Inv.ApproveCount(_admin, cnt);
        Assert.Equal(20m, Bal(item, a));                                   // approval alone changes nothing
        var adj = Inv.AdjustFromCount(_admin, cnt);
        Assert.Equal(S.TypeAdjust, Values.Text(Inv.Document(adj)["DocumentType"]));
        Assert.Equal(20m, Bal(item, a));
        Assert.ThrowsAny<HudHudException>(() => Inv.AdjustFromCount(_admin, cnt));   // once only
        Flow(adj);
        Assert.Equal(17m, Bal(item, a));
        Assert.Equal(1, CountRows(S.StockAdjustments, "\"DocumentID\" = @adj", new { adj }));
        Assert.Equal(-3m, Inv.Stats(_admin).AdjustmentsNet);
    }

    [Fact]
    public void W26_Submitted_Count_Is_Locked()
    {
        var (pcs, _, item, a, _) = Basic();
        var cnt = Save(S.StockCounts, new() { ["WarehouseID"] = a, ["CountDate"] = "2026-01-15" });
        Inv.LoadCount(_admin, cnt);
        Assert.ThrowsAny<HudHudException>(() => Inv.SubmitCount(_admin, cnt));   // every line needs an actual quantity
        using (var c = _sys.Context.Db.Open())
            foreach (var id in c.Query<long>($"SELECT \"id\" FROM \"{T(S.StockCountLines).Name}\" WHERE \"StockCountID\" = @cnt", new { cnt }).ToList())
                Save(S.StockCountLines, new() { ["ActualQuantity"] = 0d }, id: id);
        Inv.SubmitCount(_admin, cnt);
        Assert.ThrowsAny<HudHudException>(() => Inv.LoadCount(_admin, cnt));
        Assert.ThrowsAny<HudHudException>(() => Save(S.StockCounts, new() { ["Notes"] = "x" }, id: cnt));
        Assert.ThrowsAny<HudHudException>(() => _sys.Records.Delete(_admin, T(S.StockCounts), cnt));
        Inv.RejectCount(_admin, cnt);
        Save(S.StockCounts, new() { ["Notes"] = "تصحيح" }, id: cnt);
    }

    // ------------------------------------------------------------------ 27–28 item card
    [Fact]
    public void W27_Item_Card_Running_Balance_Order_And_Opening()
    {
        var (pcs, _, item, a, b) = Basic();
        PostSimple(S.TypeIn, a, item, pcs, 10, "2026-01-10");
        PostSimple(S.TypeOut, a, item, pcs, 3, "2026-01-05");     // posted later, dated earlier
        PostSimple(S.TypeIn, a, item, pcs, 5, "2026-01-20");
        PostSimple(S.TypeIn, b, item, pcs, 100, "2026-01-01");
        var card = Inv.ItemCard(_admin, item, a);
        Assert.Equal(new[] { "2026-01-05", "2026-01-10", "2026-01-20" }, card.Rows.Select(r => r.Date).ToArray());
        Assert.Equal(new[] { -3m, 7m, 12m }, card.Rows.Select(r => r.Balance).ToArray());
        Assert.Equal(12m, card.Closing);
        var period = Inv.ItemCard(_admin, item, a, new DateTime(2026, 1, 8), new DateTime(2026, 1, 31));
        Assert.Equal(-3m, period.Opening);
        Assert.Equal(2, period.Rows.Count);
        Assert.Equal(12m, period.Closing);
        Assert.Equal(112m, Inv.ItemCard(_admin, item).Closing);
    }

    [Fact]
    public void W28_Item_Card_Export_Csv_Xlsx_Pdf_Audited()
    {
        var (pcs, _, item, a, _) = Basic();
        PostSimple(S.TypeIn, a, item, pcs, 10);
        var card = Inv.ItemCard(_admin, item, a);
        var dir = Path.Combine(_env.Root, "exports"); Directory.CreateDirectory(dir);
        var csv = Inv.ExportItemCard(_admin, card, "csv", Path.Combine(dir, "card.csv"));
        Assert.True(File.Exists(csv));
        var text = File.ReadAllText(csv);
        Assert.Contains("رصيد افتتاحي", text);
        Assert.Contains(card.Rows[0].MovementNumber, text);
        Assert.Contains("الرصيد", text);
        var xlsx = Inv.ExportItemCard(_admin, card, "xlsx", Path.Combine(dir, "card.xlsx"));
        Assert.True(new FileInfo(xlsx).Length > 0);
        var pdf = Inv.ExportItemCard(_admin, card, "pdf", Path.Combine(dir, "card.pdf"));
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(pdf), 0, 4));
        Assert.Contains(_sys.Audit.Query(new AuditFilter { Operation = "تصدير كرت صنف" }, _admin), e => e.RecordId == item);
    }

    // ------------------------------------------------------------------ 29–30 maintenance, items, historical factors
    [Fact]
    public void W29_Rebuild_Compare_And_Integrity()
    {
        var (pcs, _, item, a, _) = Basic();
        PostSimple(S.TypeIn, a, item, pcs, 10);
        Assert.Empty(Inv.Rebuild(_admin, apply: false));
        Assert.True(Inv.IntegrityCheck(_admin).Healthy);
        using (var c = _sys.Context.Db.Open()) c.Execute($"UPDATE \"{T(S.StockBalances).Name}\" SET \"Quantity\" = 999");   // simulate a corrupted cache
        var diff = Inv.Rebuild(_admin, apply: false);
        Assert.Single(diff);
        Assert.Equal(10m, diff[0].FromMovements);
        Assert.False(Inv.IntegrityCheck(_admin).Healthy);
        Inv.Rebuild(_admin, apply: true);
        Assert.Empty(Inv.Rebuild(_admin, apply: false));
        Assert.Equal(10m, Convert.ToDecimal(_sys.Context.Db.Open().ExecuteScalar<double>($"SELECT \"Quantity\" FROM \"{T(S.StockBalances).Name}\"")));
    }

    [Fact]
    public void W30_Used_Item_Cannot_Be_Deleted_Only_Deactivated_And_Historical_Factor_Kept()
    {
        var (pcs, box, item, a, _) = Basic();
        var d = Doc(S.TypeIn, a); var l = Line(d, item, box, 2); Flow(d);
        Assert.ThrowsAny<HudHudException>(() => _sys.Records.Delete(_admin, T(S.Items), item));
        Assert.ThrowsAny<HudHudException>(() => Save(S.Items, new() { ["BaseUnitID"] = box }, id: item));
        Assert.ThrowsAny<HudHudException>(() => _sys.Records.Delete(_admin, T(S.Warehouses), a));
        // change the factor later: history keeps the factor stored at entry time
        long iu; using (var c = _sys.Context.Db.Open())
            iu = c.ExecuteScalar<long>($"SELECT \"id\" FROM \"{T(S.ItemUnits).Name}\" WHERE \"ItemID\" = @item AND \"UnitID\" = @box", new { item, box });
        Save(S.ItemUnits, new() { ["ConversionFactor"] = 10d }, id: iu);
        Assert.Equal(12m, Convert.ToDecimal(_sys.Context.Repository.Get(T(S.DocumentLines), l)!["ConversionFactor"]));
        Assert.Equal(24m, Bal(item, a));
        Inv.Rebuild(_admin, true);
        Assert.Equal(24m, Bal(item, a));
        Save(S.Items, new() { ["IsActive"] = false }, id: item);
        var d2 = Doc(S.TypeIn, a);
        Assert.ThrowsAny<HudHudException>(() => Line(d2, item, pcs, 1));   // inactive item cannot be used
        var unused = Item("Z9", pcs);
        _sys.Records.Delete(_admin, T(S.Items), unused);                     // an unused item can be deleted
    }

    // ------------------------------------------------------------------ 31 alerts
    [Fact]
    public void W31_Reorder_And_Negative_Alerts_From_Real_Balances()
    {
        var pcs = Unit("حبة"); var item = Item("R1", pcs, reorder: 10); ItemUnit(item, pcs, 1, true);
        var a = Warehouse("الرئيسي");
        PostSimple(S.TypeIn, a, item, pcs, 4);
        Assert.Equal(1, CountRows(S.Alerts, "\"Status\" = @st AND \"AlertType\" = @t", new { st = S.AlertNew, t = S.AlertReorder }));
        PostSimple(S.TypeIn, a, item, pcs, 20);
        Assert.Equal(0, CountRows(S.Alerts, "\"Status\" = @st", new { st = S.AlertNew }));
        PostSimple(S.TypeOut, a, item, pcs, 30);
        Assert.Equal(1, CountRows(S.Alerts, "\"Status\" = @st AND \"AlertType\" = @t", new { st = S.AlertNew, t = S.AlertNegative }));
        Assert.Equal(1, Inv.Stats(_admin).OpenAlerts);
    }

    // ------------------------------------------------------------------ 32–34 permissions (platform RBAC, enforced in the engine)
    [Fact]
    public void W32_Seven_Roles_And_Operational_Admin_Is_Not_Platform_Admin()
    {
        var names = new[] { "مدير النظام التشغيلي", "أمين المخزن", "مسؤول الوارد", "مسؤول الصادر", "مسؤول الجرد", "المراجع/المعتمد", "قراءة فقط" };
        foreach (var n in names) Assert.NotNull(_sys.Users.FindRole(n));
        var (pcs, _, item, a, _) = Basic();
        var op = User("مدير النظام التشغيلي");
        Assert.False(op.IsAdmin); Assert.False(op.IsPlatformAdmin);
        Assert.False(op.Has(SystemPermission.Design)); Assert.False(op.Has(SystemPermission.Restore));
        Assert.True(op.Has(SystemPermission.ManageUsers));
        var d = Doc(S.TypeIn, a, s: op); Line(d, item, pcs, 5, op); Flow(d, op);
        Inv.Reverse(op, d, "اختبار");
        Assert.Empty(Inv.Rebuild(op, false));
    }

    [Fact]
    public void W33_Inbound_Officer_And_Reviewer_Separation()
    {
        var (pcs, _, item, a, _) = Basic();
        var inbound = User("مسؤول الوارد"); var reviewer = User("المراجع/المعتمد");
        Assert.ThrowsAny<HudHudException>(() => Doc(S.TypeOut, a, s: inbound));          // not his document type
        var d = Doc(S.TypeIn, a, s: inbound); Line(d, item, pcs, 5, inbound);
        Inv.Submit(inbound, d);
        Assert.ThrowsAny<HudHudException>(() => Inv.Approve(inbound, d));                // cannot approve own work
        Assert.ThrowsAny<HudHudException>(() => Doc(S.TypeIn, a, s: reviewer));          // reviewer cannot create
        Inv.Approve(reviewer, d);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(reviewer, d));                  // reviewer cannot post
        Inv.Post(inbound, d);
        Assert.ThrowsAny<HudHudException>(() => Inv.Reverse(inbound, d, "x"));           // reversal is not granted
        Assert.Equal(5m, Bal(item, a));
    }

    [Fact]
    public void W34_Read_Only_And_Outbound_Officer_Limits()
    {
        var (pcs, _, item, a, _) = Basic();
        var reader = User("قراءة فقط"); var outbound = User("مسؤول الصادر");
        Assert.ThrowsAny<HudHudException>(() => Doc(S.TypeIn, a, s: reader));
        Assert.ThrowsAny<HudHudException>(() => Save(S.Items, new() { ["Code"] = "X", ["Name"] = "x", ["ItemType"] = "مخزني", ["BaseUnitID"] = pcs }, reader));
        Assert.ThrowsAny<HudHudException>(() => Inv.Rebuild(reader, false));
        var d = PostSimple(S.TypeIn, a, item, pcs, 5);
        Assert.ThrowsAny<HudHudException>(() => Inv.Reverse(reader, d, "x"));
        Assert.Equal(5m, Inv.ItemCard(reader, item, a).Closing);                           // reading is allowed
        Assert.ThrowsAny<HudHudException>(() => Doc(S.TypeIn, a, s: outbound));
        var o = Doc(S.TypeOut, a, s: outbound); Line(o, item, pcs, 2, outbound);
        Inv.Submit(outbound, o);
        Assert.ThrowsAny<HudHudException>(() => Inv.Approve(outbound, o));
        Inv.Approve(_admin, o);
        Inv.Post(outbound, o);
        Assert.Equal(3m, Bal(item, a));
        var counter = User("مسؤول الجرد");
        Assert.ThrowsAny<HudHudException>(() => Doc(S.TypeOut, a, s: counter));
    }

    // ------------------------------------------------------------------ 35 audit, design safety, UI wiring
    [Fact]
    public void W35_Audit_Trail_Design_Safety_And_Native_Wiring()
    {
        var (pcs, _, item, a, _) = Basic();
        var d = PostSimple(S.TypeIn, a, item, pcs, 5);
        var entries = _sys.Audit.Query(new AuditFilter { TableId = T(S.Documents).Id, RecordId = d }, _admin);
        var post = Assert.Single(entries, e => e.Operation.Contains("ترحيل"));
        Assert.Equal(_admin.UserName, post.UserName);
        Assert.Equal("نجاح", post.Result);
        Assert.Contains(S.Posted, post.NewValues ?? "");
        Assert.Contains(S.Approved, post.OldValues ?? "");
        Assert.True(_sys.Audit.VerifyChain().Intact);

        // safe customization: removing or retyping an engine field is refused by the validator
        var design = _sys.Context.CloneDesign();
        var lines = design.Table(S.DocumentLines)!;
        lines.Fields.Remove(lines.Field("BaseQuantity")!);
        Assert.NotEmpty(DesignValidator.Validate(design));
        var design2 = _sys.Context.CloneDesign();
        design2.Table(S.StockMovements)!.Field("BalanceEffect")!.Type = FieldType.ShortText;
        Assert.NotEmpty(DesignValidator.Validate(design2));

        // screens, buttons, reports, dashboard and navigation are native and reference real objects only
        var dsg = _sys.Context.Design;
        Assert.True(dsg.Reports.Count >= 19);
        Assert.All(dsg.Reports, r => Assert.NotNull(dsg.Table(r.TableId)));
        var buttons = dsg.Screens.SelectMany(s => s.AllComponents()).SelectMany(c => c.Events.Values).SelectMany(v => v).ToList();
        Assert.Contains(buttons, b => b.Type == ActionType.InventoryPost);
        Assert.Contains(buttons, b => b.Type == ActionType.InventoryItemCard);
        Assert.Contains(buttons, b => b.Type == ActionType.InventoryAdjustFromCount);
        Assert.All(buttons.Where(b => b.Params.TryGetValue("TableId", out _)), b => Assert.NotNull(dsg.Table(b.Params["TableId"])));
        var dash = dsg.Screens.Single(s => s.Kind == Domain.Ui.ScreenKind.Dashboard);
        Assert.Equal(dsg.HomeScreenId, dash.Id);
        Assert.True(dash.AllComponents().Count(c => c.Type == Domain.Ui.ComponentType.Kpi) >= 8);
        var inbound = dsg.Forms.Single(f => f.Name == "InboundForm");
        var labels = inbound.Sections[0].Fields.Where(f => !f.Hidden).Select(f => f.Label).ToList();
        Assert.Equal(new[] { "رقم الحركة", "التاريخ", "المخزن", "المورد", "الملاحظة" }, labels);
        Assert.Equal("#F5A623", dsg.Theme?.Primary);
    }
    // ------------------------------------------------------------------ 36 screen buttons drive the engine through the ActionEngine
    [Fact]
    public async Task W36_Template_Buttons_Run_Through_ActionEngine()
    {
        var (pcs, _, item, a, _) = Basic();
        var d = Doc(S.TypeIn, a); Line(d, item, pcs, 8);
        var screen = _sys.Context.Design.Screens.Single(x => x.Name == "InboundScreen");
        ActionStep First(string button) => screen.FindComponent(button)!.Events["Click"][0];
        foreach (var b in new[] { "btnSubmit", "btnApprove", "btnPost" })
        {
            var r = await _sys.Actions.ExecuteAsync([First(b)], new ActionContext { Session = _admin, Table = T(S.Documents), RecordId = d });
            Assert.True(r.Success, b);
        }
        Assert.Equal(S.Posted, Status(d));
        Assert.Equal(8m, Bal(item, a));
        var denied = await _sys.Actions.ExecuteAsync([First("btnReverse")], new ActionContext { Session = User("قراءة فقط"), Table = T(S.Documents), RecordId = d });
        Assert.False(denied.Success);
        Assert.Equal(S.Posted, Status(d));

        // dashboard period/warehouse filter: empty filter values are skipped, filled ones become conditions
        var apply = _sys.Context.Design.Screens.Single(x => x.Kind == Domain.Ui.ScreenKind.Dashboard).FindComponent("btnApply")!.Events["Click"][0];
        var vars = new ActionContext { Session = _admin };   // ScreenView registers every control as a variable (empty until chosen)
        vars.Variables["cmbWarehouse"] = null; vars.Variables["dtFrom"] = null; vars.Variables["dtTo"] = null;
        Assert.Null(_sys.Actions.Conditions(apply.Params["Conditions"], vars));
        vars.Variables["cmbWarehouse"] = (decimal)a; vars.Variables["dtFrom"] = "2026-01-01";
        Assert.Equal(2, _sys.Actions.Conditions(apply.Params["Conditions"], vars)!.Children.Count);
        var cond = _sys.Actions.Conditions("""[{"Field":"WarehouseID","Operator":"Equals","Value":"5"},{"Field":"MovementDate","Operator":"GreaterOrEqual","Value":"2026-01-01"},{"Field":"MovementDate","Operator":"LessOrEqual","Value":""}]""",
            new ActionContext { Session = _admin });
        Assert.Equal(2, cond!.Children.Count);
    }
}
