using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.System;
using HudHud360.Engines.Templates;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Acceptance tests for «نظام حسين الجديد» (HusseinNew): the real document architecture —
/// headers + detail lines, approval/cancellation through published operations inside one
/// transaction (validate-all → stamp lines → create ledger movements → update balances →
/// mark header), official numbering IN/OUT/OPEN/ADJ-YYYY-NNNN at approval with no reuse,
/// per-item identity (internal id + unique auto code) fully independent of identical names,
/// negative-stock policy from settings, stocktake capture/adopt with freshness checks,
/// ledger-derived balances (originals + reversals), and the platform package cycle.
/// </summary>
public sealed class HusseinNewTemplateTests : IDisposable
{
    private const string Items = "Items", Suppliers = "Suppliers", Entities = "ReceivingEntities",
        Docs = "StockDocuments", DocLines = "StockDocumentDetails", Movements = "StockMovements",
        Stocktakes = "StocktakeDocuments", StocktakeLines = "StocktakeDetails", Settings = "InventorySettings";

    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private long? _settingsId;
    public void Dispose() => _env.Dispose();

    public HusseinNewTemplateTests()
    {
        (_, _sys, _admin) = _env.NewSystem("", HusseinNewTemplate.Id);
    }

    // ------------------------------------------------------------------ helpers
    private TableDef T(string name) => _sys.Context.Design.Table(name)!;
    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;
    private long Count(string table, UserSession? s = null) => _sys.Records.Count(s ?? _admin, T(table));
    private Dictionary<string, object?> Get(string table, long id) => _sys.Context.Repository.Get(T(table), id)!;
    private List<Dictionary<string, object?>> All(string table, UserSession? s = null) =>
        _sys.Records.List(s ?? _admin, new RecordQuery { Table = T(table), Limit = 1000 }).Rows.ToList();

    private long Item(string name, string category = "قطع غيار", string unit = "قطعة", double min = 0, Dictionary<string, object?>? extra = null)
    {
        var v = new Dictionary<string, object?> { ["Name"] = name, ["Category"] = category, ["Unit"] = unit, ["MinQty"] = min, ["IsActive"] = true };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(Items, v);
    }
    private string CodeOf(long item) => Values.Text(Get(Items, item)["Code"]);
    private decimal CacheOf(long item) => Convert.ToDecimal(Get(Items, item)["BalanceCache"] ?? 0m);
    private decimal LedgerOf(long item) => All(Movements).Where(r => Convert.ToInt64(r["Item"]) == item).Sum(r => Convert.ToDecimal(r["SignedQty"] ?? 0m));

    private long Supplier(string name) => Save(Suppliers, new() { ["Name"] = name, ["IsActive"] = true });
    private long Entity(string name, string type = "قسم") => Save(Entities, new() { ["Name"] = name, ["EntityType"] = type, ["IsActive"] = true });

    private long Doc(string type, string date, Dictionary<string, object?>? extra = null)
    {
        var v = new Dictionary<string, object?> { ["DocType"] = type, ["DocDate"] = date };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(Docs, v);
    }
    private long Line(long doc, long item, double qty, double? adj = null)
    {
        var v = new Dictionary<string, object?> { ["DocumentId"] = doc, ["Item"] = item, ["Quantity"] = qty };
        if (adj is not null) v["AdjustmentQty"] = adj.Value;
        return Save(DocLines, v);
    }
    private string StateOf(long doc) => Values.Text(Get(Docs, doc)["State"]);
    private string DocNoOf(long doc) => Values.Text(Get(Docs, doc)["DocNo"]);

    private async Task<string> RunOp(string english, Dictionary<string, object?> args, UserSession? s = null)
    {
        var op = _sys.Context.Design.ComplexOperations.Single(o => o.EnglishName == english);
        var r = await _sys.Operations.RunAsync(s ?? _admin, op.OperationId, args);
        return Values.Text(r.Outputs["Result"]);
    }
    private Task<string> Approve(long doc, UserSession? s = null) => RunOp("ApproveDocument", new() { ["DocId"] = doc }, s);
    private Task<string> Cancel(long doc, string reason, UserSession? s = null) => RunOp("CancelDocument", new() { ["DocId"] = doc, ["CancelReason"] = reason }, s);

    private long SaveSettings(bool allowNegative)
    {
        _settingsId = Save(Settings, new()
        {
            ["SystemName"] = "نظام حسين الجديد", ["WarehouseName"] = "المخزن الرئيسي", ["AllowNegativeStock"] = allowNegative
        }, id: _settingsId);
        return _settingsId.Value;
    }

    private List<object?[]> RowsOf(string queryName)
    {
        var q = _sys.Context.Design.Queries.Single(x => x.Name == queryName);
        return _sys.Queries.Run(_admin, q).Rows;
    }

    // ================================================================== HN01 structure
    [Fact]
    public void HN01_Template_Registered_System_Created_Empty_And_Design_Valid()
    {
        var tpl = TemplateCatalog.Find(HusseinNewTemplate.Id)!;
        Assert.Equal(HusseinNewTemplate.Name, tpl.Name);
        Assert.Equal(HusseinNewTemplate.SystemName, _sys.Context.Info.Name);
        Assert.Empty(DesignValidator.Validate(_sys.Context.Design));
        Assert.All(_sys.Context.Design.Tables, t => Assert.Equal(0, Count(t.Name)));

        var d = _sys.Context.Design;
        Assert.Equal(9, d.Tables.Count);
        Assert.Equal(8, d.Screens.Count);
        Assert.Equal(9, d.Reports.Count);
        Assert.Equal(8, d.ComplexOperations.Count); // 4 classify + approve + cancel + capture + adopt
        Assert.Equal(14, d.Queries.Count);
        Assert.Equal(4, HusseinNewTemplate.Build().Roles.Count);
        Assert.NotNull(TemplateCatalog.Find(HusseinWarehouseTemplate.Id)); // previous templates untouched
        Assert.NotNull(TemplateCatalog.Find(SmartInventoryTemplate.Id));
    }

    // ================================================================== HN02 similar names, independent balances (appendix core)
    [Fact]
    public async Task HN02_Two_Items_Same_Name_Independent_Codes_And_Balances()
    {
        var a = Item("مسامير", unit: "قطعة");
        var b = Item("مسامير", unit: "علبة");
        Assert.NotEqual(CodeOf(a), CodeOf(b)); // same name, distinct unique codes
        Assert.StartsWith("ITM-", CodeOf(a));

        var sup = Supplier("مورد عام");
        var ent = Entity("قسم الصيانة");

        var open = Doc("رصيد افتتاحي", "2026-01-01", new() { ["SourceNote"] = "جرد افتتاحي" });
        Line(open, a, 100);
        Assert.Equal("OPEN-2026-0001", await Approve(open));

        var inA = Doc("وارد", "2026-01-02", new() { ["SupplierId"] = sup });
        Line(inA, a, 20);
        Assert.Equal("IN-2026-0001", await Approve(inA));

        var inB = Doc("وارد", "2026-01-02", new() { ["SupplierId"] = sup });
        Line(inB, b, 50);
        Assert.Equal("IN-2026-0002", await Approve(inB));

        var outA = Doc("صادر", "2026-01-03", new() { ["EntityId"] = ent, ["ReceiverEmployee"] = "موظف الاستلام" });
        Line(outA, a, 30);
        Assert.Equal("OUT-2026-0001", await Approve(outA));

        Assert.Equal(90m, CacheOf(a));
        Assert.Equal(90m, LedgerOf(a));
        Assert.Equal(50m, CacheOf(b));
        Assert.Equal(50m, LedgerOf(b));

        // search/report by code returns two distinct rows with the same name
        var rows = RowsOf("المخزون الحالي").Where(r => Values.Text(r[1]) == "مسامير").ToList();
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => Values.Text(r[0]) == CodeOf(a) && Convert.ToDecimal(r[6] ?? 0m) == 90m);
        Assert.Contains(rows, r => Values.Text(r[0]) == CodeOf(b) && Convert.ToDecimal(r[6] ?? 0m) == 50m);

        // snapshots stamped at approval (code/name/type/unit), party name on header
        var lineA = All(DocLines).Single(r => Convert.ToInt64(r["DocumentId"]) == inA);
        Assert.Equal(CodeOf(a), Values.Text(lineA["ItemCode"]));
        Assert.Equal("قطعة", Values.Text(lineA["Unit"]));
        Assert.Equal("مورد عام", Values.Text(Get(Docs, inA)["PartyName"]));
        Assert.Equal("قسم الصيانة", Values.Text(Get(Docs, outA)["PartyName"]));
    }

    // ================================================================== HN03 code uniqueness
    [Fact]
    public void HN03_Duplicate_Item_Code_Rejected_At_Database_Level()
    {
        var a = Item("صنف أول");
        var code = CodeOf(a);
        Assert.ThrowsAny<Exception>(() => Save(Items, new Dictionary<string, object?>
            { ["Code"] = code, ["Name"] = "صنف ثان", ["Category"] = "أخرى", ["Unit"] = "قطعة" }));
        // duplicate explicit code also rejected
        Save(Items, new() { ["Code"] = "ITM-7777", ["Name"] = "يدوي", ["Category"] = "أخرى", ["Unit"] = "قطعة" });
        Assert.ThrowsAny<Exception>(() => Save(Items, new Dictionary<string, object?>
            { ["Code"] = "ITM-7777", ["Name"] = "يدوي ثان", ["Category"] = "أخرى", ["Unit"] = "قطعة" }));
    }

    // ================================================================== HN04 opening-document rules
    [Fact]
    public async Task HN04_Opening_Blocked_After_Any_Approved_Movement_And_Zero_Qty_Blocked()
    {
        var a = Item("صنف افتتاحي");
        var sup = Supplier("مورد الافتتاح");

        var zero = Doc("رصيد افتتاحي", "2026-01-01");
        Assert.ThrowsAny<Exception>(() => Line(zero, a, 0)); // zero quantity line blocked by rule

        var open = Doc("رصيد افتتاحي", "2026-01-01");
        Line(open, a, 10);
        await Approve(open);

        var late = Doc("رصيد افتتاحي", "2026-01-05");
        Line(late, a, 5);
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(late)); // already has approved movements
        Assert.Equal("مسودة", StateOf(late));
        Assert.Equal(10m, LedgerOf(a));

        var inn = Doc("وارد", "2026-01-06", new() { ["SupplierId"] = sup });
        Line(inn, a, 1);
        await Approve(inn);
        var late2 = Doc("رصيد افتتاحي", "2026-01-07");
        Line(late2, a, 1);
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(late2));
    }

    // ================================================================== HN05 approval validations & atomicity
    [Fact]
    public async Task HN05_Approve_Validations_And_Atomic_No_Partial_Effects()
    {
        var a = Item("صنف أ");
        var b = Item("صنف ب");
        var sup = Supplier("مورد أ");
        var ent = Entity("جهة أ");

        // no lines
        var empty = Doc("وارد", "2026-01-01", new() { ["SupplierId"] = sup });
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(empty));

        // inbound without supplier
        var noSup = Doc("وارد", "2026-01-01");
        Line(noSup, a, 5);
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(noSup));
        Assert.Equal("مسودة", StateOf(noSup));
        Assert.Equal(0, All(Movements).Count);

        // duplicate item inside one document
        var dup = Doc("وارد", "2026-01-01", new() { ["SupplierId"] = sup });
        Line(dup, a, 5); Line(dup, a, 3);
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(dup));
        Assert.Equal(0, All(Movements).Count);

        // inactive item
        var inact = Item("صنف معطل");
        var dInact = Doc("وارد", "2026-01-01", new() { ["SupplierId"] = sup });
        Line(dInact, inact, 5);
        Save(Items, new() { ["IsActive"] = false }, id: inact);
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(dInact));
        Assert.Equal(0, All(Movements).Count);

        // outbound beyond balance (negative forbidden by default, no settings row yet)
        var open = Doc("رصيد افتتاحي", "2026-01-01");
        Line(open, a, 10);
        await Approve(open);
        var outDoc = Doc("صادر", "2026-01-02", new() { ["EntityId"] = ent });
        Line(outDoc, a, 15);
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(outDoc));
        Assert.Equal(10m, LedgerOf(a)); // unchanged
        Assert.Equal("مسودة", StateOf(outDoc));
        Assert.Equal(1, All(Movements).Count); // only the opening movement

        // backdated approval (older than last approved movement of the item) rejected
        var backdated = Doc("وارد", "2025-12-01", new() { ["SupplierId"] = sup });
        Line(backdated, a, 1);
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(backdated));
        Assert.Equal(10m, LedgerOf(a));

        // double approval prevented
        var good = Doc("وارد", "2026-01-03", new() { ["SupplierId"] = sup });
        Line(good, a, 2);
        await Approve(good);
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(good));
        Assert.Equal(12m, LedgerOf(a));
    }

    // ================================================================== HN06 negative policy allowed
    [Fact]
    public async Task HN06_Negative_Allowed_Requires_Reason_And_Classifies_Negative()
    {
        SaveSettings(true);
        var a = Item("صنف سالب");
        var ent = Entity("جهة سالبة");
        var open = Doc("رصيد افتتاحي", "2026-01-01");
        Line(open, a, 5);
        await Approve(open);

        var noReason = Doc("صادر", "2026-01-02", new() { ["EntityId"] = ent });
        Line(noReason, a, 8);
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(noReason));

        var withReason = Doc("صادر", "2026-01-02", new() { ["EntityId"] = ent, ["Reason"] = "صرف عاجل بموجب طلب إداري" });
        Line(withReason, a, 8);
        await Approve(withReason);
        Assert.Equal(-3m, LedgerOf(a));
        Assert.Equal(-3m, CacheOf(a));
        Assert.Contains(RowsOf("أصناف ذات رصيد سالب"), r => Values.Text(r[0]) == CodeOf(a));
    }

    // ================================================================== HN07 cancellation with reversals
    [Fact]
    public async Task HN07_Cancel_Creates_Reversals_Keeps_History_And_Enforces_Policy()
    {
        var a = Item("صنف إلغاء");
        var sup = Supplier("مورد إلغاء");
        var ent = Entity("جهة إلغاء");

        var open = Doc("رصيد افتتاحي", "2026-01-01");
        Line(open, a, 100);
        await Approve(open);

        var inn = Doc("وارد", "2026-01-02", new() { ["SupplierId"] = sup });
        Line(inn, a, 20);
        await Approve(inn);

        await Assert.ThrowsAnyAsync<Exception>(() => Cancel(inn, "")); // reason required
        Assert.Equal("معتمد", StateOf(inn));

        Assert.Contains("إلغاء", await Cancel(inn, "وارد مكرر — إلغاء محاسبي"));
        Assert.Equal("ملغى", StateOf(inn));
        Assert.Equal("وارد مكرر — إلغاء محاسبي", Values.Text(Get(Docs, inn)["CancelReason"]));
        Assert.Equal(100m, LedgerOf(a)); // original + reversal net zero effect of the cancelled doc

        var reversal = All(Movements).Single(r => Values.Text(r["MovementType"]) == "عكس إلغاء");
        Assert.Equal(-20m, Convert.ToDecimal(reversal["SignedQty"]));
        Assert.True(Convert.ToInt64(reversal["OriginalMovementId"]) > 0);
        Assert.Equal("IN-2026-0001", Values.Text(reversal["DocumentNo"]));

        await Assert.ThrowsAnyAsync<Exception>(() => Cancel(inn, "مرة أخرى")); // double cancel rejected
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(inn));          // cancelled cannot be approved

        // cancelling an inbound whose stock already left violates the negative policy (forbidden by default)
        var inn2 = Doc("وارد", "2026-01-03", new() { ["SupplierId"] = sup });
        Line(inn2, a, 10);
        await Approve(inn2);
        var outDoc = Doc("صادر", "2026-01-04", new() { ["EntityId"] = ent });
        Line(outDoc, a, 105);
        await Approve(outDoc);
        Assert.Equal(5m, LedgerOf(a));
        await Assert.ThrowsAnyAsync<Exception>(() => Cancel(inn2, "إلغاء متأخر"));
        Assert.Equal("معتمد", StateOf(inn2));
        Assert.Equal(5m, LedgerOf(a));

        Assert.Contains(RowsOf("المستندات الملغاة"), r => Values.Text(r[0]) == "IN-2026-0001");
    }

    // ================================================================== HN08 numbering
    [Fact]
    public async Task HN08_Numbering_Per_Type_No_Reuse_After_Cancel()
    {
        var a = Item("صنف ترقيم");
        var sup = Supplier("مورد ترقيم");
        long NewIn()
        {
            var d = Doc("وارد", "2026-01-01", new() { ["SupplierId"] = sup });
            Line(d, a, 1);
            Assert.True(string.IsNullOrEmpty(DocNoOf(d))); // draft carries no official number
            return d;
        }
        var i1 = NewIn(); Assert.Equal("IN-2026-0001", await Approve(i1));
        var i2 = NewIn(); Assert.Equal("IN-2026-0002", await Approve(i2));
        await Cancel(i1, "إلغاء أول");
        var i3 = NewIn(); Assert.Equal("IN-2026-0003", await Approve(i3)); // cancelled number never reused
        Assert.Equal("IN-2026-0001", DocNoOf(i1)); // history keeps its number
    }

    // ================================================================== HN09 stocktake capture/adopt/stale
    [Fact]
    public async Task HN09_Stocktake_Capture_Diff_Adopt_And_Stale_After_Later_Movement()
    {
        var a = Item("مسامير", unit: "قطعة");
        var b = Item("مسامير", unit: "علبة"); // similar name, independent stocktake lines
        var sup = Supplier("مورد جرد");
        var open = Doc("رصيد افتتاحي", "2026-01-01");
        Line(open, a, 100); Line(open, b, 40);
        await Approve(open);

        var stk = Save(Stocktakes, new() { ["DocDate"] = "2026-02-01", ["Scope"] = "شامل", ["CountedBy"] = "لجنة الجرد" });
        Assert.Contains("التقاط", await RunOp("CaptureStocktake", new() { ["StocktakeId"] = stk }));
        Assert.Equal("قيد الجرد", Values.Text(Get(Stocktakes, stk)["State"]));

        var detA = All(StocktakeLines).Single(r => Convert.ToInt64(r["Item"]) == a);
        Assert.Equal(100m, Convert.ToDecimal(detA["BookQty"]));
        var detB = All(StocktakeLines).Single(r => Convert.ToInt64(r["Item"]) == b);
        Assert.Equal(40m, Convert.ToDecimal(detB["BookQty"]));

        // count A short by 5 with reason; leave B uncounted (empty = not counted, not zero)
        Save(StocktakeLines, new() { ["ActualQty"] = 95d, ["Reason"] = "كسر أثناء المناولة" }, id: Convert.ToInt64(detA["id"]));
        Assert.Equal(-5m, Convert.ToDecimal(Get(StocktakeLines, Convert.ToInt64(detA["id"]))["DiffQty"]));
        Assert.Equal(100m, LedgerOf(a)); // saving alone never changes balances

        await RunOp("AdoptStocktake", new() { ["StocktakeId"] = stk });
        var stkAfter = Get(Stocktakes, stk);
        Assert.Equal("معتمد", Values.Text(stkAfter["State"]));
        var adjId = Convert.ToInt64(stkAfter["AdjustmentDocId"]);
        Assert.True(adjId > 0);
        Assert.Equal("تسوية جرد", Values.Text(Get(Docs, adjId)["DocType"]));
        Assert.Equal("معتمد", StateOf(adjId));
        Assert.Equal(95m, LedgerOf(a));
        Assert.Equal(40m, LedgerOf(b)); // uncounted untouched
        Assert.Contains(RowsOf("فروقات الجرد"), r => Values.Text(r[3]) == CodeOf(a) && Convert.ToDecimal(r[9] ?? 0m) == -5m);

        // stale: movement after capture stops adoption until re-review
        var stk2 = Save(Stocktakes, new() { ["DocDate"] = "2026-02-05", ["Scope"] = "شامل" });
        await RunOp("CaptureStocktake", new() { ["StocktakeId"] = stk2 });
        var detA2 = All(StocktakeLines).Where(r => Convert.ToInt64(r["StocktakeId"]) == stk2 && Convert.ToInt64(r["Item"]) == a).Single();
        Save(StocktakeLines, new() { ["ActualQty"] = 95d, ["Reason"] = "مطابق" }, id: Convert.ToInt64(detA2["id"]));
        var inn = Doc("وارد", "2026-02-06", new() { ["SupplierId"] = sup });
        Line(inn, a, 10);
        await Approve(inn);
        var adjDocsBefore = All(Docs).Count(r => Values.Text(r["DocType"]) == "تسوية جرد");
        await Assert.ThrowsAnyAsync<Exception>(() => RunOp("AdoptStocktake", new() { ["StocktakeId"] = stk2 }));
        Assert.Equal("قيد الجرد", Values.Text(Get(Stocktakes, stk2)["State"]));
        Assert.Equal(adjDocsBefore, All(Docs).Count(r => Values.Text(r["DocType"]) == "تسوية جرد")); // no partial adoption
        Assert.Equal(105m, LedgerOf(a));
    }

    // ================================================================== HN10 delete protection & deactivation
    [Fact]
    public async Task HN10_Delete_Protection_And_Deactivation_Rules()
    {
        var a = Item("صنف محمي");
        var sup = Supplier("مورد محمي");

        var open = Doc("رصيد افتتاحي", "2026-01-01");
        Line(open, a, 7);
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T(Items), a, "حذف مرتبط بسطور"));
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T(Docs), open, "حذف مرتبط بتفاصيل"));
        await Approve(open);
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T(Items), a, "حذف مرتبط بحركات"));
        Assert.ThrowsAny<Exception>(() => Save(Items, new() { ["IsActive"] = false }, id: a)); // balance > 0: deactivation blocked

        var inn = Doc("وارد", "2026-01-02", new() { ["SupplierId"] = sup });
        Line(inn, a, 1);
        await Approve(inn);
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T(Suppliers), sup, "حذف مرتبط بواردات"));

        var c = Item("صنف فارغ");
        Assert.True(Save(Items, new() { ["IsActive"] = false }, id: c) > 0); // zero balance: deactivation allowed
    }

    // ================================================================== HN11 reports & classification queries
    [Fact]
    public async Task HN11_Queries_Totals_Classification_And_Unit_Separation()
    {
        var low = Item("صنف منخفض", min: 50);
        var empty = Item("صنف نافد");
        var sup = Supplier("مورد تقارير");
        var open = Doc("رصيد افتتاحي", "2026-01-01");
        Line(open, low, 40);
        await Approve(open);
        var inn = Doc("وارد", "2026-01-02", new() { ["SupplierId"] = sup });
        Line(inn, low, 20);
        await Approve(inn);
        Assert.Equal(60m, LedgerOf(low)); // above min 50 → not low

        var outDoc = Doc("صادر", "2026-01-03", new() { ["EntityId"] = Entity("جهة تقارير") });
        Line(outDoc, low, 15);
        await Approve(outDoc); // balance 45 ≤ min 50 → low
        Assert.Contains(RowsOf("أصناف منخفضة الرصيد"), r => Values.Text(r[0]) == CodeOf(low));
        Assert.Contains(RowsOf("أصناف نافدة"), r => Values.Text(r[0]) == CodeOf(empty));

        var inRows = RowsOf("إجمالي الوارد").Single(r => Values.Text(r[0]) == CodeOf(low));
        Assert.Equal(20m, Convert.ToDecimal(inRows[4] ?? 0m));
        var openRows = RowsOf("إجمالي الافتتاحي").Single(r => Values.Text(r[0]) == CodeOf(low));
        Assert.Equal(40m, Convert.ToDecimal(openRows[4] ?? 0m));
        var bySup = RowsOf("الوارد حسب المورد").Single(r => Values.Text(r[0]) == "مورد تقارير");
        Assert.Equal(20m, Convert.ToDecimal(bySup[2] ?? 0m));

        // snapshots on movements survive later item edits (name change does not rewrite history)
        var before = All(Movements).First(r => Values.Text(r["ItemName"]) == "صنف منخفض");
        var beforeId = Convert.ToInt64(before["id"]);
        Save(Items, new() { ["Name"] = "صنف منخفض (معدل)" }, id: low);
        var after = All(Movements).Single(r => Convert.ToInt64(r["id"]) == beforeId);
        Assert.Equal("صنف منخفض", Values.Text(after["ItemName"])); // stamped snapshot preserved
    }

    // ================================================================== HN12 roles & operation permissions
    [Fact]
    public async Task HN12_Roles_Enforced_In_Operations_Not_Just_UI()
    {
        var a = Item("صنف صلاحيات");
        var sup = Supplier("مورد صلاحيات");
        var open = Doc("رصيد افتتاحي", "2026-01-01");
        Line(open, a, 10);

        var keeperRole = _sys.Users.FindRole("أمين المخزن")!;
        var kname = "kpnew" + Math.Abs("أمين المخزن".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = kname, DisplayName = "أمين", RoleIds = [keeperRole.Id] }, "User@12345");
        var keeper = _sys.Login(kname, "User@12345");
        Assert.Equal("OPEN-2026-0001", await Approve(open, keeper)); // keeper may approve

        var readerRole = _sys.Users.FindRole("قارئ")!;
        var rname = "ronew" + Math.Abs("قارئ".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = rname, DisplayName = "قارئ", RoleIds = [readerRole.Id] }, "User@12345");
        var reader = _sys.Login(rname, "User@12345");
        var inn = Doc("وارد", "2026-01-02", new() { ["SupplierId"] = sup });
        Save(DocLines, new() { ["DocumentId"] = inn, ["Item"] = a, ["Quantity"] = 1d });
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(inn, reader)); // no operation permission
        Assert.ThrowsAny<Exception>(() => Save(Items, new Dictionary<string, object?> { ["Name"] = "ممنوع", ["Category"] = "أخرى", ["Unit"] = "قطعة" }, reader));

        var reporterRole = _sys.Users.FindRole("مسؤول تقارير")!;
        var pname = "repnew" + Math.Abs("مسؤول تقارير".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = pname, DisplayName = "تقارير", RoleIds = [reporterRole.Id] }, "User@12345");
        var reporter = _sys.Login(pname, "User@12345");
        await Assert.ThrowsAnyAsync<Exception>(() => Cancel(inn, "محاولة", reporter));
    }

    // ================================================================== HN13 screens/reports wiring
    [Fact]
    public void HN13_Screens_And_Reports_Wired()
    {
        var d = _sys.Context.Design;
        foreach (var n in new[] { "DashboardScreen", "ItemsScreen", "StockScreen", "DocumentsScreen", "StocktakeScreen", "PartiesScreen", "ReportsScreen", "SettingsScreen" })
            Assert.Contains(d.Screens, s => s.Name == n);

        var settingsScreen = d.Screens.Single(s => s.Name == "SettingsScreen");
        Assert.Contains(settingsScreen.FindComponent("btnBackup")!.Events["Click"], a => a.Type == ActionType.Backup);
        Assert.Contains(settingsScreen.FindComponent("btnRestore")!.Events["Click"], a => a.Type == ActionType.RestoreBackup);

        // documents screen approve/cancel buttons run the published operations
        var docsScreen = d.Screens.Single(s => s.Name == "DocumentsScreen");
        var approveBtn = docsScreen.FindComponent("btnApprove")!;
        Assert.Contains(approveBtn.Events["Click"], a => a.Type == ActionType.RunComplexOperation);
        var voucher = d.Reports.Single(r => r.Name == "RptIssueVoucher");
        Assert.Contains(voucher.Signatures, s => s == "المستلم");
        Assert.NotNull(voucher.Filter);
        Assert.Equal("صادر", voucher.Filter!.Value);
    }

    // ================================================================== HN14 package import full cycle
    [Fact]
    public void HN14_Package_Import_Full_Cycle()
    {
        var (path, sha) = HusseinNewPackageBuilder.Build(Path.Combine(_env.Root, "husseinnew.hh360"));
        Assert.True(File.Exists(path));
        Assert.Equal(64, sha.Length);

        var info = _env.Platform.ImportPackageCore(path, newName: "نظام حسين الجديد المستورد", adminUser: "admin", adminPassword: TestEnv.AdminPassword);
        var (sys, admin) = _env.Open(info.SystemId);
        try
        {
            Assert.Empty(DesignValidator.Validate(sys.Context.Design));
            Assert.Equal(9, sys.Context.Design.Tables.Count);
            Assert.Equal(8, sys.Context.Design.ComplexOperations.Count);
            Assert.All(sys.Context.Design.Tables, t => Assert.Equal(0, sys.Records.Count(admin, t)));
        }
        finally { _env.Close(sys); }
    }
}
