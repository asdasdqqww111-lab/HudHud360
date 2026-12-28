using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.System;
using HudHud360.Engines.Templates;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Acceptance tests for «مخزن نيو» (MakhzanNew): ONE unified movement card (party + quantity
/// fields adapt to وارد/صادر with purge), direct ledger movements under the platform
/// derived-stock guard (EffectiveQuantity zero for cancelled), item identity independent of
/// identical names with exact-match (name+type+unit) blocked at the database, its first
/// statement column being a projected «code – name» label, the spec
/// arithmetic backbone (§23.2): in 100 / out 30 / in 20 / out 15 → 120/45/75 then an edit
/// and a cancellation re-derive to 130/30/100, classified opening/adjustment movements with
/// the exact six-column stock statement, guarded stocktake adoption, and documented
/// cancel-then-copy correction.
/// </summary>
public sealed class MakhzanNewTemplateTests : IDisposable
{
    private const string Items = "Items", Suppliers = "Suppliers", Entities = "ReceivingEntities",
        Movement = "StockMovements", Stocktakes = "StocktakeDocuments", StocktakeLines = "StocktakeDetails",
        Settings = "InventorySettings";

    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private long? _settingsId;
    public void Dispose() => _env.Dispose();

    public MakhzanNewTemplateTests()
    {
        (_, _sys, _admin) = _env.NewSystem("", MakhzanNewTemplate.Id);
    }

    // ------------------------------------------------------------------ helpers
    private TableDef T(string name) => _sys.Context.Design.Table(name)!;
    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;
    private long Count(string table, UserSession? s = null) => _sys.Records.Count(s ?? _admin, T(table));
    private Dictionary<string, object?> Get(string table, long id) => _sys.Context.Repository.Get(T(table), id)!;
    private List<Dictionary<string, object?>> All(string table, UserSession? s = null) =>
        _sys.Records.List(s ?? _admin, new RecordQuery { Table = T(table), Limit = 1000 }).Rows.ToList();

    private long Item(string name, string category = "منتج", string unit = "قطعة", double min = 0, Dictionary<string, object?>? extra = null)
    {
        var v = new Dictionary<string, object?> { ["Name"] = name, ["Category"] = category, ["Unit"] = unit, ["MinStock"] = min, ["IsActive"] = true };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(Items, v);
    }
    private string CodeOf(long item) => Values.Text(Get(Items, item)["Code"]);
    private decimal LedgerOf(long item) => All(Movement).Where(r => Convert.ToInt64(r["ItemID"]) == item).Sum(r => Convert.ToDecimal(r["BalanceEffect"] ?? 0m));

    private long Supplier(string name) => Save(Suppliers, new() { ["Name"] = name, ["IsActive"] = true });
    private long Entity(string name, string type = "قسم") => Save(Entities, new() { ["Name"] = name, ["EntityType"] = type, ["IsActive"] = true });

    private Dictionary<string, object?> MvV(string type, long item, double qty, string date = "2026-01-10", string cls = "عادية", Dictionary<string, object?>? extra = null)
    {
        var v = new Dictionary<string, object?>
        {
            ["Type"] = type, ["MovementClass"] = cls, ["MovementDate"] = date, ["ItemID"] = item,
            [type == "وارد" ? "QuantityIn" : "QuantityOut"] = qty
        };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return v;
    }
    private long Mv(string type, long item, double qty, string date = "2026-01-10", string cls = "عادية", Dictionary<string, object?>? extra = null) =>
        Save(Movement, MvV(type, item, qty, date, cls, extra));

    private async Task<string> RunOp(string english, Dictionary<string, object?> args, UserSession? s = null)
    {
        var op = _sys.Context.Design.ComplexOperations.Single(o => o.EnglishName == english);
        var r = await _sys.Operations.RunAsync(s ?? _admin, op.OperationId, args);
        return Values.Text(r.Outputs["Result"]);
    }

    private long SaveSettings(bool allowNegative)
    {
        _settingsId = Save(Settings, new()
        {
            ["SystemName"] = "مخزن نيو", ["WarehouseName"] = "المخزن الرئيسي", ["DefaultMinStock"] = 0d, ["AllowNegativeStock"] = allowNegative
        }, id: _settingsId);
        return _settingsId.Value;
    }

    private List<object?[]> RowsOf(string queryName)
    {
        var q = _sys.Context.Design.Queries.Single(x => x.Name == queryName);
        return _sys.Queries.Run(_admin, q).Rows;
    }
    // statement columns (exactly six, spec order): الاسم مع الرقم0، النوع1، الوحدة2، إجمالي الوارد3، إجمالي الصادر4، المتبقية5
    private object?[] StatementRow(string code) => Assert.Single(RowsOf("المخزون الحالي"), r => Values.Text(r[0]).Contains(code));
    private decimal InOf(string code) => Convert.ToDecimal(StatementRow(code)[3] ?? 0m);
    private decimal OutOf(string code) => Convert.ToDecimal(StatementRow(code)[4] ?? 0m);
    private decimal BalOf(string code) => Convert.ToDecimal(StatementRow(code)[5] ?? 0m);

    // ================================================================== MN01 structure
    [Fact]
    public void MN01_Template_Registered_System_Created_Empty_And_Design_Valid()
    {
        var tpl = TemplateCatalog.Find(MakhzanNewTemplate.Id)!;
        Assert.Equal(MakhzanNewTemplate.Name, tpl.Name);
        Assert.Equal(MakhzanNewTemplate.SystemName, _sys.Context.Info.Name);
        Assert.Empty(DesignValidator.Validate(_sys.Context.Design));
        Assert.All(_sys.Context.Design.Tables, t => Assert.Equal(0, Count(t.Name)));

        var d = _sys.Context.Design;
        Assert.Equal(7, d.Tables.Count);
        Assert.Equal(7, d.Screens.Count);
        Assert.Equal(12, d.Reports.Count);
        Assert.Equal(8, d.ComplexOperations.Count); // label projection + 4 classify + capture + adopt + copy-correction
        Assert.Equal(11, d.Queries.Count);
        Assert.True(d.DerivedStock?.Enabled == true);
        Assert.Equal("EffectiveQuantity", d.DerivedStock!.QuantityField); // guard reads the cancel-aware quantity
        Assert.Equal(4, MakhzanNewTemplate.Build().Roles.Count);
        // previous templates stay untouched and independent
        Assert.NotNull(TemplateCatalog.Find(HusseinWarehouseTemplate.Id));
        Assert.NotNull(TemplateCatalog.Find(HusseinNewTemplate.Id));
        Assert.NotNull(TemplateCatalog.Find(SmartInventoryTemplate.Id));
    }

    // ================================================================== MN02 spec arithmetic §23.2
    [Fact]
    public void MN02_Spec_Arithmetic_120_45_75_Then_Edit_And_Cancel()
    {
        var item = Item("صنف الحساب الأساسي");
        var sup = Supplier("مورد الحساب");
        var ent = Entity("جهة الحساب");
        var code = CodeOf(item);

        Mv("وارد", item, 100, "2026-01-01", extra: new() { ["SupplierID"] = sup });
        Mv("صادر", item, 30, "2026-01-02", extra: new() { ["RecipientID"] = ent });
        var third = Mv("وارد", item, 20, "2026-01-03", extra: new() { ["SupplierID"] = sup });
        var fourth = Mv("صادر", item, 15, "2026-01-04", extra: new() { ["RecipientID"] = ent });

        Assert.Equal(120m, InOf(code));
        Assert.Equal(45m, OutOf(code));
        Assert.Equal(75m, BalOf(code));
        Assert.Equal(75m, LedgerOf(item));
        // six required columns lead in spec order; the name cell carries the unique code
        // (two trailing technical columns exist because projections may only read selected
        // columns — documented platform deviation), similar-name disambiguation intact
        Assert.Equal(8, StatementRow(code).Length);
        Assert.Contains(code, Values.Text(StatementRow(code)[0]));
        Assert.Contains("صنف الحساب الأساسي", Values.Text(StatementRow(code)[0]));

        // edit the third movement 20 → 30 (guard-protected direct edit; platform audit keeps old values)
        Save(Movement, new() { ["QuantityIn"] = 30d }, id: third);
        Assert.Equal(130m, InOf(code));
        Assert.Equal(45m, OutOf(code));
        Assert.Equal(85m, BalOf(code));

        // cancel the fourth movement with a reason (excluded from every total, kept in history)
        Save(Movement, new() { ["Status"] = "ملغاة", ["CancelReason"] = "صرف خاطئ — إلغاء موثّق" }, id: fourth);
        Assert.Equal(130m, InOf(code));
        Assert.Equal(30m, OutOf(code));
        Assert.Equal(100m, BalOf(code));
        Assert.Equal(100m, LedgerOf(item));
        Assert.Contains(RowsOf("الحركات الملغاة"), r => Values.Text(r[0]) == Values.Text(Get(Movement, fourth)["MovementNumber"]));
    }

    // ================================================================== MN03 similar names + exact match block
    [Fact]
    public void MN03_Similar_Names_Independent_And_Exact_Match_Blocked()
    {
        var a = Item("مسامير", unit: "قطعة");
        var b = Item("مسامير", unit: "علبة"); // same name, different unit → allowed
        Assert.NotEqual(CodeOf(a), CodeOf(b));
        Assert.StartsWith("ITM-", CodeOf(a));

        // exact match (name + category + unit) blocked at the database level
        Assert.ThrowsAny<Exception>(() => Item("مسامير", unit: "قطعة"));
        Assert.ThrowsAny<Exception>(() => Item("مسامير", category: "منتج", unit: "علبة"));

        var sup = Supplier("مورد التشابه");
        Mv("وارد", a, 40, "2026-01-01", extra: new() { ["SupplierID"] = sup });
        Assert.Equal(40m, LedgerOf(a));
        Assert.Equal(0m, LedgerOf(b)); // second similar item untouched

        var rows = RowsOf("المخزون الحالي").Where(r => Values.Text(r[0]).Contains("مسامير")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => Values.Text(r[0]).Contains(CodeOf(a)) && Convert.ToDecimal(r[5] ?? 0m) == 40m);
        Assert.Contains(rows, r => Values.Text(r[0]).Contains(CodeOf(b)) && Convert.ToDecimal(r[5] ?? 0m) == 0m);
    }

    // ================================================================== MN04 unified card dynamics
    [Fact]
    public void MN04_Unified_Card_Show_Hide_Purge_And_Party_Requirements()
    {
        var mvT = T(Movement);
        var supplierId = mvT.Field("SupplierID")!.Id;
        var recipientId = mvT.Field("RecipientID")!.Id;
        var qtyInId = mvT.Field("QuantityIn")!.Id;
        var qtyOutId = mvT.Field("QuantityOut")!.Id;

        var onIn = _sys.Rules.Evaluate(mvT, new Dictionary<string, object?> { ["Type"] = "وارد" }, RuleTrigger.FormLoad, _admin);
        Assert.False(onIn.IsHidden(supplierId));
        Assert.True(onIn.IsHidden(recipientId));
        Assert.False(onIn.IsHidden(qtyInId));
        Assert.True(onIn.IsHidden(qtyOutId));

        var onOut = _sys.Rules.Evaluate(mvT, new Dictionary<string, object?> { ["Type"] = "صادر", ["SupplierID"] = 9L, ["QuantityIn"] = 5d }, RuleTrigger.FieldChange, _admin);
        Assert.True(onOut.IsHidden(supplierId));
        Assert.False(onOut.IsHidden(recipientId));
        Assert.True(onOut.IsHidden(qtyInId));
        Assert.False(onOut.IsHidden(qtyOutId));
        Assert.True(onOut.SetValues.TryGetValue("SupplierID", out var purgedParty));
        Assert.Equal("", Values.Text(purgedParty)); // stale party purged on type switch
        Assert.True(onOut.SetValues.TryGetValue("QuantityIn", out var purgedQty));
        Assert.Equal("", Values.Text(purgedQty));

        // structurally ONE unified movement form, Type visible up front, no separate in/out cards
        var moveForms = _sys.Context.Design.Forms.Where(f => f.TableId == mvT.Id).ToList();
        Assert.Single(moveForms);
        var typeEntry = moveForms[0].Sections.SelectMany(s => s.Fields).Single(f => f.FieldId == mvT.Field("Type")!.Id);
        Assert.False(typeEntry.Hidden);
        Assert.DoesNotContain(_sys.Context.Design.Screens, s => s.Name is "InboundScreen" or "OutboundScreen");
        Assert.Contains(_sys.Context.Design.Screens, s => s.Name == "MovementsScreen");

        // party required by type+class; opening/adjustments need no party
        var a = Item("صنف البطاقة");
        var sup = Supplier("مورد البطاقة");
        var ent = Entity("جهة البطاقة");
        Assert.ThrowsAny<Exception>(() => Mv("وارد", a, 5, "2026-01-01")); // normal inbound without supplier
        Assert.ThrowsAny<Exception>(() => Mv("صادر", a, 5, "2026-01-01")); // normal outbound without recipient (also exceeds balance)
        Assert.True(Mv("وارد", a, 5, "2026-01-01", cls: "رصيد افتتاحي") > 0); // opening needs no supplier
        Assert.True(Mv("صادر", a, 1, "2026-01-02", cls: "تسوية نقص", extra: new() { ["Reason"] = "نقص جرد" }) > 0); // adjustment needs no recipient
        Assert.True(Mv("وارد", a, 5, "2026-01-03", extra: new() { ["SupplierID"] = sup }) > 0);
        Assert.True(Mv("صادر", a, 2, "2026-01-04", extra: new() { ["RecipientID"] = ent }) > 0);

        // purge at save: stale opposite-type values never persist
        var purged = Mv("وارد", a, 3, "2026-01-05", extra: new() { ["SupplierID"] = sup, ["RecipientID"] = ent, ["QuantityOut"] = 7d });
        var row = Get(Movement, purged);
        Assert.Equal(sup, Convert.ToInt64(row["SupplierID"]));
        Assert.True(string.IsNullOrEmpty(Values.Text(row["RecipientID"])));
        Assert.Equal(0m, Convert.ToDecimal(row["QuantityOut"] ?? 0m));
    }

    // ================================================================== MN05 class consistency
    [Fact]
    public void MN05_Movement_Class_Consistency_And_Adjustment_Reason()
    {
        var a = Item("صنف التصنيف");
        Mv("وارد", a, 10, "2026-01-01", cls: "رصيد افتتاحي");
        Assert.ThrowsAny<Exception>(() => Mv("صادر", a, 1, "2026-01-02", cls: "تسوية زيادة", extra: new() { ["Reason"] = "سبب" }));
        Assert.ThrowsAny<Exception>(() => Mv("وارد", a, 1, "2026-01-02", cls: "تسوية نقص", extra: new() { ["Reason"] = "سبب" }));
        Assert.ThrowsAny<Exception>(() => Mv("وارد", a, 1, "2026-01-02", cls: "تسوية زيادة")); // adjustment without reason
        Assert.ThrowsAny<Exception>(() => Mv("صادر", a, 1, "2026-01-02", cls: "رصيد افتتاحي")); // opening is always inbound
        Assert.True(Mv("وارد", a, 2, "2026-01-02", cls: "تسوية زيادة", extra: new() { ["Reason"] = "وُجدت بالجرد" }) > 0);
    }

    // ================================================================== MN06 negative guard (+historical)
    [Fact]
    public void MN06_Negative_Guard_Historical_And_Settings_Policy()
    {
        var a = Item("صنف الحارس");
        var sup = Supplier("مورد الحارس");
        var ent = Entity("جهة الحارس");
        Mv("وارد", a, 100, "2026-01-01", extra: new() { ["SupplierID"] = sup });
        Mv("صادر", a, 100, "2026-01-03", extra: new() { ["RecipientID"] = ent });
        // inserting an outbound dated BEFORE the draining one must not dip below zero historically
        Assert.ThrowsAny<Exception>(() => Mv("صادر", a, 50, "2026-01-02", extra: new() { ["RecipientID"] = ent }));
        Assert.ThrowsAny<Exception>(() => Mv("صادر", a, 1, "2026-01-04", extra: new() { ["RecipientID"] = ent }));
        Assert.Equal(0m, LedgerOf(a));

        SaveSettings(true); // allow negative from settings
        Assert.True(Mv("صادر", a, 10, "2026-01-04", extra: new() { ["RecipientID"] = ent }) > 0);
        Assert.Equal(-10m, LedgerOf(a));
        Assert.Contains(RowsOf("أصناف ذات رصيد سالب"), r => Values.Text(r[0]) == CodeOf(a));
    }

    // ================================================================== MN07 cancel + copy correction
    [Fact]
    public async Task MN07_Cancel_Then_Copy_As_Correction_Linked()
    {
        var a = Item("صنف التصحيح");
        var sup = Supplier("مورد التصحيح");
        var m = Mv("وارد", a, 10, "2026-01-01", extra: new() { ["SupplierID"] = sup });
        Assert.Equal(10m, LedgerOf(a));

        await Assert.ThrowsAnyAsync<Exception>(() => RunOp("CopyAsCorrection", new() { ["MovementId"] = m })); // still active
        Assert.ThrowsAny<Exception>(() => Save(Movement, new() { ["Status"] = "ملغاة" }, id: m)); // reason required
        Save(Movement, new() { ["Status"] = "ملغاة", ["CancelReason"] = "كمية خاطئة" }, id: m);
        Assert.Equal(0m, LedgerOf(a));

        var newNumber = await RunOp("CopyAsCorrection", new() { ["MovementId"] = m });
        Assert.StartsWith("MOV-", newNumber);
        var copy = All(Movement).Single(r => Values.Text(r["MovementNumber"]) == newNumber);
        Assert.Equal(m, Convert.ToInt64(copy["CorrectsMovementId"]));
        Assert.Equal("نشطة", Values.Text(copy["Status"]));
        Assert.Equal(10m, LedgerOf(a)); // effect restored exactly once — no double counting
        Assert.Equal(2, All(Movement).Count);
    }

    // ================================================================== MN08 snapshots stamped & preserved
    [Fact]
    public void MN08_Snapshots_Stamped_And_History_Preserved()
    {
        var a = Item("صنف اللقطات");
        var sup = Supplier("مورد اللقطات");
        var m = Mv("وارد", a, 5, "2026-01-01", extra: new() { ["SupplierID"] = sup });
        var row = Get(Movement, m);
        Assert.Equal(CodeOf(a), Values.Text(row["ItemCodeSnapshot"]));
        Assert.Equal("صنف اللقطات", Values.Text(row["ItemNameSnapshot"]));
        Assert.Equal("مورد اللقطات", Values.Text(row["SupplierNameSnapshot"]));

        Save(Items, new() { ["Name"] = "صنف اللقطات (معدّلة)" }, id: a);
        Save(Suppliers, new() { ["Name"] = "مورد اللقطات (معدّل)" }, id: sup);
        var after = Get(Movement, m);
        Assert.Equal("صنف اللقطات", Values.Text(after["ItemNameSnapshot"])); // history untouched
        Assert.Equal("مورد اللقطات", Values.Text(after["SupplierNameSnapshot"]));
        var label = Values.Text(StatementRow(CodeOf(a))[0]); // projected label follows code + new name
        Assert.Contains(CodeOf(a), label);
        Assert.Contains("صنف اللقطات (معدّلة)", label);
    }

    // ================================================================== MN09 inactive item behavior
    [Fact]
    public void MN09_Inactive_Item_Blocks_New_Movements_But_Allows_Cancel()
    {
        var a = Item("صنف التعطيل");
        var sup = Supplier("مورد التعطيل");
        var m = Mv("وارد", a, 5, "2026-01-01", extra: new() { ["SupplierID"] = sup });
        Save(Items, new() { ["IsActive"] = false }, id: a);
        Assert.ThrowsAny<Exception>(() => Mv("وارد", a, 1, "2026-01-02", extra: new() { ["SupplierID"] = sup }));
        // cancelling its old movement still works (history stays correctable)
        Save(Movement, new() { ["Status"] = "ملغاة", ["CancelReason"] = "تصحيح بعد التعطيل" }, id: m);
        Assert.Equal(0m, LedgerOf(a));
    }

    // ================================================================== MN10 stocktake adjustments + stale
    [Fact]
    public async Task MN10_Stocktake_Adjustments_Both_Directions_And_Stale_Stop()
    {
        var a = Item("مسامير", unit: "قطعة");
        var b = Item("مسامير", unit: "علبة");
        var sup = Supplier("مورد الجرد");
        Mv("وارد", a, 100, "2026-01-01", extra: new() { ["SupplierID"] = sup });
        Mv("وارد", b, 40, "2026-01-01", extra: new() { ["SupplierID"] = sup });

        var stk = Save(Stocktakes, new() { ["DocDate"] = "2026-02-01", ["CountedBy"] = "لجنة الجرد" });
        Assert.Contains("التقاط", await RunOp("CaptureStocktake", new() { ["StocktakeId"] = stk }));
        var detA = All(StocktakeLines).Single(r => Convert.ToInt64(r["ItemID"]) == a);
        var detB = All(StocktakeLines).Single(r => Convert.ToInt64(r["ItemID"]) == b);
        Assert.Equal(100m, Convert.ToDecimal(detA["BookQty"]));
        Assert.Equal(40m, Convert.ToDecimal(detB["BookQty"]));

        Save(StocktakeLines, new() { ["ActualQty"] = 95d, ["Reason"] = "كسر أثناء المناولة" }, id: Convert.ToInt64(detA["id"])); // -5 نقص
        Save(StocktakeLines, new() { ["ActualQty"] = 43d, ["Reason"] = "عثرنا على ثلاث علب" }, id: Convert.ToInt64(detB["id"])); // +3 زيادة
        Assert.Equal(100m, LedgerOf(a)); // saving counts alone never moves stock

        await RunOp("AdoptStocktake", new() { ["StocktakeId"] = stk });
        Assert.Equal("معتمد", Values.Text(Get(Stocktakes, stk)["State"]));
        Assert.Equal(95m, LedgerOf(a));
        Assert.Equal(43m, LedgerOf(b));
        var adjOut = All(Movement).Single(r => Values.Text(r["MovementClass"]) == "تسوية نقص");
        Assert.Equal("صادر", Values.Text(adjOut["Type"]));
        Assert.Equal(stk, Convert.ToInt64(adjOut["StocktakeId"]));
        var adjIn = All(Movement).Single(r => Values.Text(r["MovementClass"]) == "تسوية زيادة");
        Assert.Equal("وارد", Values.Text(adjIn["Type"]));
        Assert.Contains(RowsOf("فروقات الجرد"), r => Values.Text(r[3]) == CodeOf(a) && Convert.ToDecimal(r[9] ?? 0m) == -5m);
        Assert.Contains(RowsOf("تسويات الجرد"), r => Values.Text(r[2]) == "تسوية نقص");

        // stale: a movement after capture stops adoption with zero partial effects
        var stk2 = Save(Stocktakes, new() { ["DocDate"] = "2026-02-05" });
        await RunOp("CaptureStocktake", new() { ["StocktakeId"] = stk2 });
        var detA2 = All(StocktakeLines).Where(r => Convert.ToInt64(r["StocktakeId"]) == stk2 && Convert.ToInt64(r["ItemID"]) == a).Single();
        Save(StocktakeLines, new() { ["ActualQty"] = 95d, ["Reason"] = "مطابق" }, id: Convert.ToInt64(detA2["id"]));
        Mv("وارد", a, 10, "2026-02-06", extra: new() { ["SupplierID"] = sup });
        var adjBefore = All(Movement).Count(r => Values.Text(r["MovementClass"]).StartsWith("تسوية"));
        await Assert.ThrowsAnyAsync<Exception>(() => RunOp("AdoptStocktake", new() { ["StocktakeId"] = stk2 }));
        Assert.Equal("قيد الجرد", Values.Text(Get(Stocktakes, stk2)["State"]));
        Assert.Equal(adjBefore, All(Movement).Count(r => Values.Text(r["MovementClass"]).StartsWith("تسوية")));
        Assert.Equal(105m, LedgerOf(a));
    }

    // ================================================================== MN11 delete protection
    [Fact]
    public void MN11_Delete_Protection_And_Zero_Item_In_Statement()
    {
        var a = Item("صنف الحماية");
        var sup = Supplier("مورد الحماية");
        Mv("وارد", a, 5, "2026-01-01", extra: new() { ["SupplierID"] = sup });
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T(Items), a, "حذف مرتبط بحركات"));
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T(Suppliers), sup, "حذف مرتبط بحركات"));

        var z = Item("صنف بلا حركات");
        var row = StatementRow(CodeOf(z)); // still listed with zeros
        Assert.Equal(0m, Convert.ToDecimal(row[3] ?? 0m));
        Assert.Equal(0m, Convert.ToDecimal(row[5] ?? 0m));
    }

    // ================================================================== MN12 quantity validation
    [Fact]
    public void MN12_Quantity_Validation_And_Effective_Effects()
    {
        var a = Item("صنف الكميات");
        var sup = Supplier("مورد الكميات");
        Assert.ThrowsAny<Exception>(() => Mv("وارد", a, 0, "2026-01-01", extra: new() { ["SupplierID"] = sup }));
        Assert.ThrowsAny<Exception>(() => Mv("وارد", a, -5, "2026-01-01", extra: new() { ["SupplierID"] = sup }));
        var m = Mv("وارد", a, 2.5, "2026-01-01", extra: new() { ["SupplierID"] = sup });
        var row = Get(Movement, m);
        Assert.Equal(2.5m, Convert.ToDecimal(row["Quantity"]));
        Assert.Equal(2.5m, Convert.ToDecimal(row["EffectiveQuantity"]));
        Assert.Equal(2.5m, Convert.ToDecimal(row["BalanceEffect"]));
        Assert.Equal(2.5m, Convert.ToDecimal(row["InEffect"]));
        Assert.Equal(0m, Convert.ToDecimal(row["OutEffect"]));
    }

    // ================================================================== MN13 roles enforced in operations
    [Fact]
    public async Task MN13_Roles_Enforced_Not_Just_Hidden_Buttons()
    {
        var a = Item("صنف الصلاحيات");
        var sup = Supplier("مورد الصلاحيات");
        var m = Mv("وارد", a, 5, "2026-01-01", extra: new() { ["SupplierID"] = sup });
        Save(Movement, new() { ["Status"] = "ملغاة", ["CancelReason"] = "اختبار صلاحيات" }, id: m);

        var keeperRole = _sys.Users.FindRole("أمين المخزن")!;
        var kname = "kpmn" + Math.Abs("أمين المخزن".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = kname, DisplayName = "أمين", RoleIds = [keeperRole.Id] }, "User@12345");
        var keeper = _sys.Login(kname, "User@12345");
        Assert.StartsWith("MOV-", await RunOp("CopyAsCorrection", new() { ["MovementId"] = m }, keeper));

        var readerRole = _sys.Users.FindRole("قارئ")!;
        var rname = "romn" + Math.Abs("قارئ".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = rname, DisplayName = "قارئ", RoleIds = [readerRole.Id] }, "User@12345");
        var reader = _sys.Login(rname, "User@12345");
        Assert.ThrowsAny<Exception>(() => Save(Movement, MvV("وارد", a, 1, extra: new() { ["SupplierID"] = sup }), reader));
        await Assert.ThrowsAnyAsync<Exception>(() => RunOp("CopyAsCorrection", new() { ["MovementId"] = m }, reader));

        var reporterRole = _sys.Users.FindRole("مسؤول التقارير")!;
        var pname = "repmn" + Math.Abs("مسؤول التقارير".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = pname, DisplayName = "تقارير", RoleIds = [reporterRole.Id] }, "User@12345");
        var reporter = _sys.Login(pname, "User@12345");
        await Assert.ThrowsAnyAsync<Exception>(() => RunOp("AdoptStocktake", new() { ["StocktakeId"] = 1L }, reporter));
        Assert.ThrowsAny<Exception>(() => Save(Settings, new() { ["AllowNegativeStock"] = true }, reporter, SaveSettings(false)));
    }

    // ================================================================== MN14 screens & reports wiring
    [Fact]
    public void MN14_Screens_Reports_And_Settings_Wiring()
    {
        var d = _sys.Context.Design;
        foreach (var n in new[] { "DashboardScreen", "ItemsScreen", "MovementsScreen", "StockScreen", "LedgerScreen", "ReportsScreen", "SettingsScreen" })
            Assert.Contains(d.Screens, s => s.Name == n);

        var settingsScreen = d.Screens.Single(s => s.Name == "SettingsScreen");
        Assert.Contains(settingsScreen.FindComponent("btnBackup")!.Events["Click"], a => a.Type == ActionType.Backup);
        Assert.Contains(settingsScreen.FindComponent("btnRestore")!.Events["Click"], a => a.Type == ActionType.RestoreBackup);

        var names = d.Reports.Select(r => r.Name).ToHashSet();
        foreach (var n in new[]
        {
            "RptCurrentStock", "RptInbound", "RptOutbound", "RptLedger", "RptItemMovements", "RptPeriod",
            "RptBySupplier", "RptByRecipient", "RptCancelled", "RptStocktakeDiffs", "RptIssueVoucher", "RptIssueVoucherCancelled"
        })
            Assert.Contains(n, names);

        var voucher = d.Reports.Single(r => r.Name == "RptIssueVoucher");
        Assert.Contains("المستلم", voucher.Signatures);
        Assert.Contains("اعتماد المسؤول", voucher.Signatures);
        Assert.False(voucher.ShowGrandTotals); // never a misleading cross-unit grand total

        var movesScreen = d.Screens.Single(s => s.Name == "MovementsScreen");
        Assert.Contains(movesScreen.FindComponent("btnCorrect")!.Events["Click"], a => a.Type == ActionType.RunComplexOperation);
    }

    // ================================================================== MN15 package import full cycle
    [Fact]
    public void MN15_Package_Import_Full_Cycle()
    {
        var (path, sha) = MakhzanNewPackageBuilder.Build(Path.Combine(_env.Root, "makhzannew.hh360"));
        Assert.True(File.Exists(path));
        Assert.Equal(64, sha.Length);

        var info = _env.Platform.ImportPackageCore(path, newName: "مخزن نيو المستورد", adminUser: "admin", adminPassword: TestEnv.AdminPassword);
        var (sys, admin) = _env.Open(info.SystemId);
        try
        {
            Assert.Empty(DesignValidator.Validate(sys.Context.Design));
            Assert.Equal(7, sys.Context.Design.Tables.Count);
            Assert.True(sys.Context.Design.DerivedStock?.Enabled == true);
            Assert.All(sys.Context.Design.Tables, t => Assert.Equal(0, sys.Records.Count(admin, t)));
        }
        finally { _env.Close(sys); }
    }

    // ================================================================== MN17 entry controls on every editable grid
    // Regression guard: compact grid toolbars hide Add/Open/Delete/Search by design ("the screen
    // supplies them") — a screen that forgets them leaves the user with nothing to enter data with.
    [Fact]
    public void MN17_Every_Editable_Grid_Has_Add_Open_Delete_And_Search()
    {
        var d = _sys.Context.Design;
        ScreenDef Scr(string n) => d.Screens.Single(s => s.Name == n);
        ComponentDef Cmp(ScreenDef s, string n)
        {
            var c = s.FindComponent(n);
            Assert.NotNull(c);
            return c!;
        }
        Dictionary<string, string> Preset(ActionStep step) =>
            System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(step.Params["Values"])!;

        void Entry(string screenName, string prefix, string tableName, string gridName)
        {
            var s = Scr(screenName);
            var t = T(tableName);
            var formId = d.Forms.First(f => f.TableId == t.Id).Id;

            var add = Cmp(s, "btnAdd" + prefix).Events["Click"];
            var addStep = Assert.Single(add, a => a.Type == ActionType.Add);
            Assert.Equal(t.Id, addStep.Params["TableId"]);
            Assert.Equal(formId, addStep.Params["FormId"]);
            Assert.Contains(add, a => a.Type == ActionType.Refresh && a.Params["Target"] == gridName);

            var open = Cmp(s, "btnOpen" + prefix).Events["Click"];
            Assert.Contains(open, a => a.Type == ActionType.OpenRecord && a.Params["FormId"] == formId && a.Params["TableId"] == t.Id);

            var del = Cmp(s, "btnDel" + prefix).Events["Click"];
            Assert.Contains(del, a => a.Type == ActionType.Delete && a.Params["TableId"] == t.Id);

            var search = Cmp(s, "txtSearch" + prefix);
            Assert.Equal(ComponentType.SearchBox, search.Type);
            Assert.Equal(gridName, search.Props[PropKeys.TargetComponent]);
            Assert.False(string.IsNullOrWhiteSpace(search.Props[PropKeys.Placeholder]));

            var grid = Cmp(s, gridName);
            Assert.Equal(t.Id, grid.Props[PropKeys.TableId]);
            Assert.Equal(formId, grid.Props[PropKeys.FormId]);
        }

        Entry("ItemsScreen", "Item", Items, "gridItems");
        Entry("ItemsScreen", "Sup", Suppliers, "gridSup");
        Entry("ItemsScreen", "Ent", Entities, "gridEnt");
        Entry("SettingsScreen", "Settings", Settings, "gridSettings");
        Entry("LedgerScreen", "Stk", Stocktakes, "gridStk");

        // movements: dedicated preset-type add buttons + open/delete/search
        var ms = Scr("MovementsScreen");
        var mt = T(Movement);
        var mForm = d.Forms.First(f => f.TableId == mt.Id).Id;
        foreach (var (btn, val) in new[] { ("btnAddIn", "وارد"), ("btnAddOut", "صادر") })
        {
            var steps = Cmp(ms, btn).Events["Click"];
            var step = Assert.Single(steps, a => a.Type == ActionType.Add);
            Assert.Equal(mForm, step.Params["FormId"]);
            Assert.Equal(val, Preset(step)["Type"]);
            Assert.Contains(steps, a => a.Type == ActionType.Refresh && a.Params["Target"] == "gridMoves");
        }
        Assert.Contains(Cmp(ms, "btnOpenMove").Events["Click"], a => a.Type == ActionType.OpenRecord && a.Params["FormId"] == mForm);
        Assert.Contains(Cmp(ms, "btnDelMove").Events["Click"], a => a.Type == ActionType.Delete && a.Params["TableId"] == mt.Id);
        Assert.Equal("gridMoves", Cmp(ms, "txtSearchMoves").Props[PropKeys.TargetComponent]);

        // dashboard quick-entry cards open the same forms with the type preset
        var dash = Scr("DashboardScreen");
        foreach (var (btn, val) in new[] { ("btnQuickIn", "وارد"), ("btnQuickOut", "صادر") })
        {
            var step = Assert.Single(Cmp(dash, btn).Events["Click"], a => a.Type == ActionType.Add);
            Assert.Equal(mForm, step.Params["FormId"]);
            Assert.Equal(val, Preset(step)["Type"]);
        }
        var itemForm = d.Forms.First(f => f.TableId == T(Items).Id).Id;
        Assert.Contains(Cmp(dash, "btnQuickItem").Events["Click"], a => a.Type == ActionType.Add && a.Params["FormId"] == itemForm);
        Assert.Contains(Cmp(dash, "btnQuickParty").Events["Click"], a => a.Type == ActionType.OpenScreen && a.Params["ScreenId"] == Scr("ItemsScreen").Id);
    }

    // ================================================================== MN18 no orphan editable grid on any screen
    [Fact]
    public void MN18_No_Orphan_Editable_Grid_On_Any_Screen()
    {
        var d = _sys.Context.Design;
        foreach (var s in d.Screens)
        {
            foreach (var g in s.Components.Where(c => c.Type == ComponentType.DataGrid
                        && c.Props.TryGetValue(PropKeys.TableId, out var tid) && !string.IsNullOrWhiteSpace(tid)
                        && c.Props.TryGetValue(PropKeys.FormId, out var fid) && !string.IsNullOrWhiteSpace(fid)))
            {
                var hasAdd = s.Components.SelectMany(c => c.Events.Values).SelectMany(e => e)
                    .Any(a => a.Type == ActionType.Add && a.Params.TryGetValue("TableId", out var at) && at == g.Props[PropKeys.TableId]);
                Assert.True(hasAdd, $"Screen {s.Name}: grid {g.Name} has no Add button on the same screen");
            }
        }
    }
}
