using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Blocks;
using HudHud360.Engines.Design;
using HudHud360.Engines.System;
using HudHud360.Engines.Tasks;
using HudHud360.Engines.Templates;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Acceptance tests for the importable template «نظام هدهد الذكي لإدارة المخزون» (SmartInventory):
/// structure on the platform's real engines, derived balances (وارد − صادر + تسويات, never stored),
/// the engine-enforced negative-balance guard, quantity/reason validation rules, item snapshots and
/// unregistered-item movements, supplier auto-fill (LOOKUP), grouped queries (supplier/recipient/top
/// issued/documents/daily), duplicate detection, low-stock alerts, adjustment-review workflow,
/// block-graph scan + count, roles, inactive-item history, restart/import cycles.
/// Arithmetic backbone: in 100+50, out 60, adjustments +10/−5 → 150/60/+5 → balance 95.
/// </summary>
public sealed class SmartInventoryTemplateTests : IDisposable
{
    private const string Items = "Items", Movement = "StockMovements",
        Settings = "InventorySettings", OperationLog = "OperationLog";

    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private long? _settingsId;
    public void Dispose() => _env.Dispose();

    public SmartInventoryTemplateTests()
    {
        (_, _sys, _admin) = _env.NewSystem("", SmartInventoryTemplate.Id);
    }

    // ------------------------------------------------------------------ helpers
    private TableDef T(string name) => _sys.Context.Design.Table(name)!;
    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;
    private long Count(string table, UserSession? s = null) => _sys.Records.Count(s ?? _admin, T(table));
    private Dictionary<string, object?> Get(string table, long id) => _sys.Context.Repository.Get(T(table), id)!;

    private long Item(string name, string unit = "قطعة", double min = 0, double reorder = 0, Dictionary<string, object?>? extra = null)
    {
        var v = new Dictionary<string, object?> { ["Name"] = name, ["ItemType"] = "منتج", ["Unit"] = unit, ["MinStock"] = min, ["ReorderPoint"] = reorder, ["IsActive"] = true };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(Items, v);
    }
    private string CodeOf(long item) => Values.Text(Get(Items, item)["Code"]);

    private long Mv(string type, long item, double qty, string date = "2026-01-10", Dictionary<string, object?>? extra = null)
    {
        var v = new Dictionary<string, object?> { ["Type"] = type, ["ItemID"] = item, ["MovementDate"] = date, ["Quantity"] = qty };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(Movement, v);
    }

    private List<object?[]> RowsOf(string queryName)
    {
        var q = _sys.Context.Design.Queries.Single(x => x.Name == queryName);
        return _sys.Queries.Run(_admin, q).Rows;
    }
    private object?[] RowByCode(string queryName, string code) =>
        Assert.Single(RowsOf(queryName), r => Values.Text(r[0]) == code);
    private decimal BalanceOf(long item) => Convert.ToDecimal(RowByCode("رصيد الصنف", CodeOf(item))[4] ?? 0m);
    private HashSet<string> CodesOf(string queryName) => RowsOf(queryName).Select(r => Values.Text(r[0])).ToHashSet();

    private long SaveSettings(bool allowNegative)
    {
        _settingsId = Save(Settings, new()
        {
            ["WarehouseName"] = "المخزن الرئيسي", ["DefaultMinStock"] = 0d, ["AllowNegativeStock"] = allowNegative
        }, id: _settingsId);
        return _settingsId.Value;
    }

    // ================================================================== S01 structure
    [Fact]
    public void S01_Template_Registered_System_Created_Empty_And_Design_Valid()
    {
        var tpl = TemplateCatalog.Find(SmartInventoryTemplate.Id)!;
        Assert.Equal(SmartInventoryTemplate.Name, tpl.Name);
        Assert.Equal(SmartInventoryTemplate.SystemName, _sys.Context.Info.Name);
        Assert.Empty(DesignValidator.Validate(_sys.Context.Design));
        Assert.All(_sys.Context.Design.Tables, t => Assert.Equal(0, Count(t.Name))); // structure only, no data

        var d = _sys.Context.Design;
        Assert.Equal(6, d.Tables.Count);
        Assert.Equal(10, d.Screens.Count);
        Assert.Equal(18, d.Reports.Count);
        Assert.Equal(10, d.Rules.Count);
        Assert.Equal(5, d.ComplexOperations.Count);
        Assert.Equal(2, d.Workflows.Count);
        Assert.Equal(2, d.BlockGraphs.Count);
        Assert.Equal(21, d.Queries.Count);
        Assert.True(d.DerivedStock?.Enabled == true);
        Assert.Equal(6, SmartInventoryTemplate.Build().Roles.Count);
    }

    [Fact]
    public void S02_Balance_Totals_Counts_LastDates_And_Statement_Status()
    {
        var item = Item("صنف الاختبار الرئيسي");
        Mv("وارد", item, 100, "2026-01-05");
        Mv("وارد", item, 50, "2026-01-20");
        Mv("صادر", item, 60, "2026-02-01");
        Mv("تسوية", item, 10, "2026-02-02", new() { ["AdjustmentReason"] = "جرد فعلي أكبر" });
        Mv("تسوية", item, -5, "2026-02-03", new() { ["AdjustmentReason"] = "تصحيح خطأ إدخال" });

        Assert.Equal(95m, BalanceOf(item)); // 150 − 60 + (10 − 5)

        var inRow = RowByCode("إجمالي الوارد للصنف", CodeOf(item));
        Assert.Equal(150m, Convert.ToDecimal(inRow[2] ?? 0m));
        Assert.Equal(2m, Convert.ToDecimal(inRow[3] ?? 0m));
        Assert.Contains("2026-01-20", Values.Text(inRow[4]));

        var outRow = RowByCode("إجمالي الصادر للصنف", CodeOf(item));
        Assert.Equal(60m, Convert.ToDecimal(outRow[2] ?? 0m));
        Assert.Equal(1m, Convert.ToDecimal(outRow[3] ?? 0m));
        Assert.Contains("2026-02-01", Values.Text(outRow[4]));

        var adjRow = RowByCode("صافي تسويات الصنف", CodeOf(item));
        Assert.Equal(5m, Convert.ToDecimal(adjRow[2] ?? 0m));
        Assert.Equal(2m, Convert.ToDecimal(adjRow[3] ?? 0m));

        var st = RowByCode("كشف المخزون", CodeOf(item));
        Assert.Equal(95m, Convert.ToDecimal(st[8] ?? 0m));        // الكمية المتبقية
        Assert.Equal("متوفر", Values.Text(st[10]));               // حالة المخزون (عملية إسقاط)
    }

    [Fact]
    public void S03_OverIssue_Blocked_By_Guard_Adjustments_Bounded()
    {
        var item = Item("صنف الحارس");
        Mv("وارد", item, 10);
        Assert.ThrowsAny<HudHudException>(() => Mv("صادر", item, 11)); // صرف يتجاوز الرصيد
        Mv("صادر", item, 10);
        Assert.Equal(0m, BalanceOf(item));
        Assert.ThrowsAny<HudHudException>(() =>                          // تسوية سالبة تكسر الرصيد
            Mv("تسوية", item, -1, extra: new() { ["AdjustmentReason"] = "تصحيح" }));
        Mv("تسوية", item, 5, extra: new() { ["AdjustmentReason"] = "جرد" });
        Assert.Equal(5m, BalanceOf(item));
    }

    [Fact]
    public void S04_Quantity_And_Reason_Rules_Block_Invalid_Movements()
    {
        var item = Item("صنف القواعد");
        Assert.ThrowsAny<HudHudException>(() => Mv("وارد", item, 0));
        Assert.ThrowsAny<HudHudException>(() => Mv("وارد", item, -3));
        Assert.ThrowsAny<HudHudException>(() => Mv("صادر", item, 0));
        Assert.ThrowsAny<HudHudException>(() =>                          // تسوية صفرية
            Mv("تسوية", item, 0, extra: new() { ["AdjustmentReason"] = "سبب" }));
        Assert.ThrowsAny<HudHudException>(() => Mv("تسوية", item, 5));  // تسوية بلا سبب
        Assert.True(Mv("تسوية", item, 5, extra: new() { ["AdjustmentReason"] = "موثّقة" }) > 0);
    }

    [Fact]
    public void S05_Snapshots_Stamped_Unregistered_Allowed_Itemless_Blocked()
    {
        var item = Item("برغي قياس", unit: "علبة", extra: new() { ["ItemType"] = "قطع غيار" });
        var mvId = Mv("وارد", item, 7);
        var mv = Get(Movement, mvId);
        Assert.Equal(CodeOf(item), Values.Text(mv["ItemCodeSnapshot"]));
        Assert.Equal("برغي قياس", Values.Text(mv["ItemNameSnapshot"]));
        Assert.Equal("قطع غيار", Values.Text(mv["ItemTypeSnapshot"]));
        Assert.Equal("علبة", Values.Text(mv["UnitSnapshot"]));
        Assert.False(string.IsNullOrWhiteSpace(Values.Text(mv["CreatedAt"])));       // تاريخ التسجيل تلقائي
        Assert.Contains("MOV", Values.Text(mv["MovementNumber"]));                    // رقم حركة تلقائي

        var freeId = Save(Movement, new Dictionary<string, object?>
        {
            ["Type"] = "وارد", ["MovementDate"] = "2026-01-12", ["Quantity"] = 3d, ["ItemNameSnapshot"] = "صنف غير مسجل"
        });
        Assert.True(freeId > 0);
        Assert.Single(RowsOf("كشف المخزون")); // الكشف للأصناف المسجلة فقط

        Assert.ThrowsAny<HudHudException>(() => Save(Movement, new Dictionary<string, object?>
        {
            ["Type"] = "وارد", ["MovementDate"] = "2026-01-12", ["Quantity"] = 1d // بلا صنف ولا اسم
        }));
    }

    [Fact]
    public void S06_Supplier_AutoFilled_From_Item_Default()
    {
        var item = Item("صنف التعبئة", extra: new() { ["DefaultSupplier"] = "مورد ألف" });
        var outcome = _sys.Rules.Evaluate(T(Movement), new Dictionary<string, object?>
        {
            ["Type"] = "وارد", ["ItemID"] = item, ["MovementDate"] = "2026-01-10", ["Quantity"] = 5d
        }, RuleTrigger.BeforeSave, _admin);
        Assert.True(outcome.SetValues.TryGetValue("Supplier", out var supplier));
        Assert.Equal("مورد ألف", Values.Text(supplier));

        var mvId = Mv("وارد", item, 5);
        Assert.Equal("مورد ألف", Values.Text(Get(Movement, mvId)["Supplier"]));
    }

    [Fact]
    public void S07_Grouped_By_Supplier_And_By_Recipient()
    {
        var a = Item("صنف المجموعات أ"); var b = Item("صنف المجموعات ب");
        Mv("وارد", a, 100, extra: new() { ["Supplier"] = "مورد الشمال" });
        Mv("وارد", a, 50, extra: new() { ["Supplier"] = "مورد الجنوب" });
        Mv("وارد", b, 30, extra: new() { ["Supplier"] = "مورد الشمال" });
        Mv("صادر", a, 20, extra: new() { ["Recipient"] = "فرع صنعاء" });
        Mv("صادر", a, 5, extra: new() { ["Recipient"] = "فرع عدن" });
        Mv("صادر", b, 7, extra: new() { ["Recipient"] = "فرع صنعاء" });

        var bySupplier = RowsOf("الوارد حسب المورد").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal(130m, Convert.ToDecimal(bySupplier["مورد الشمال"][1] ?? 0m));
        Assert.Equal(2m, Convert.ToDecimal(bySupplier["مورد الشمال"][2] ?? 0m));
        Assert.Equal(50m, Convert.ToDecimal(bySupplier["مورد الجنوب"][1] ?? 0m));

        var byRecipient = RowsOf("الصادر حسب الجهة المستلمة").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal(27m, Convert.ToDecimal(byRecipient["فرع صنعاء"][1] ?? 0m));
        Assert.Equal(2m, Convert.ToDecimal(byRecipient["فرع صنعاء"][2] ?? 0m));
        Assert.Equal(5m, Convert.ToDecimal(byRecipient["فرع عدن"][1] ?? 0m));
    }

    [Fact]
    public void S08_Top_Issued_First_Row_Is_The_Most_Issued_Item()
    {
        var a = Item("الأكثر صرفًا"); var b = Item("الأقل صرفًا");
        Mv("وارد", a, 100); Mv("وارد", b, 100);
        Mv("صادر", a, 30); Mv("صادر", b, 10);
        var rows = RowsOf("الأصناف الأكثر صرفًا");
        Assert.True(rows.Count >= 2);
        Assert.Equal("الأكثر صرفًا", Values.Text(rows[0][0]));
        Assert.Equal(30m, Convert.ToDecimal(rows[0][1] ?? 0m));
    }

    [Fact]
    public void S09_Low_Stock_Alerts_And_Statement_Status()
    {
        var low = Item("صنف منخفض", min: 10, reorder: 20);
        var reord = Item("صنف إعادة طلب", min: 10, reorder: 20);
        var zero = Item("صنف صفري", min: 5, reorder: 5);
        var ok = Item("صنف مريح");
        Mv("وارد", low, 5);
        Mv("وارد", reord, 15);
        Mv("وارد", ok, 3);

        Assert.Contains(CodeOf(low), CodesOf("أصناف منخفضة المخزون"));
        Assert.DoesNotContain(CodeOf(ok), CodesOf("أصناف منخفضة المخزون"));
        Assert.Contains(CodeOf(reord), CodesOf("أصناف وصلت إلى حد إعادة الطلب"));
        Assert.Contains(CodeOf(zero), CodesOf("أصناف ذات رصيد صفري"));
        Assert.Equal("منخفض", Values.Text(RowByCode("كشف المخزون", CodeOf(low))[10]));
    }

    [Fact]
    public void S10_Duplicate_Name_And_Barcode_Detection()
    {
        Item("صنف مكرر الاسم"); Item("صنف مكرر الاسم"); Item("صنف وحيد الاسم");
        var names = RowsOf("أصناف مكررة محتملة").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal(2m, Convert.ToDecimal(names["صنف مكرر الاسم"][1] ?? 0m));
        Assert.Equal(1m, Convert.ToDecimal(names["صنف وحيد الاسم"][1] ?? 0m));

        Item("حامل باركود أول", extra: new() { ["Barcode"] = "BC-100" });
        // duplicate barcode is blocked at save (unique when present; blanks remain allowed)
        Assert.ThrowsAny<HudHudException>(() => Item("حامل باركود ثان", extra: new() { ["Barcode"] = "BC-100" }));
        Item("حامل باركود وحيد", extra: new() { ["Barcode"] = "BC-200" });
        Item("صنف بلا باركود أول"); Item("صنف بلا باركود ثان"); // blanks never collide
        var barcodes = RowsOf("باركودات مكررة").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal(1m, Convert.ToDecimal(barcodes["BC-100"][1] ?? 0m));
        Assert.Equal(1m, Convert.ToDecimal(barcodes["BC-200"][1] ?? 0m));
    }

    [Fact]
    public void S11_Documents_Group_Multiple_Lines()
    {
        var item = Item("صنف المستندات");
        Mv("وارد", item, 10, extra: new() { ["DocumentNumber"] = "INV-100", ["Supplier"] = "مورد المستندات" });
        Mv("وارد", item, 5, extra: new() { ["DocumentNumber"] = "INV-100", ["Supplier"] = "مورد المستندات" });
        Mv("وارد", item, 7, extra: new() { ["DocumentNumber"] = "INV-101", ["Supplier"] = "مورد المستندات" });
        Mv("صادر", item, 3, extra: new() { ["DocumentNumber"] = "OUT-9", ["Recipient"] = "جهة الاستلام" });
        Mv("صادر", item, 2, extra: new() { ["DocumentNumber"] = "OUT-9", ["Recipient"] = "جهة الاستلام" });

        var inDocs = RowsOf("سندات الوارد").Single(r => Values.Text(r[0]) == "INV-100");
        Assert.Equal(15m, Convert.ToDecimal(inDocs[2] ?? 0m));
        Assert.Equal(2m, Convert.ToDecimal(inDocs[3] ?? 0m));

        var outDocs = RowsOf("سندات الصادر").Single(r => Values.Text(r[0]) == "OUT-9");
        Assert.Equal(5m, Convert.ToDecimal(outDocs[2] ?? 0m));
        Assert.Equal(2m, Convert.ToDecimal(outDocs[3] ?? 0m));
    }

    [Fact]
    public void S12_Adjustment_Creates_Review_Task_Via_Workflow()
    {
        var item = Item("صنف التسوية الموثق");
        Mv("وارد", item, 20);
        Mv("تسوية", item, -5, extra: new() { ["AdjustmentReason"] = "تلف أثناء التخزين" });
        var tasks = _sys.Tasks.List(_admin, TaskListFilter.All);
        Assert.Contains(tasks, t => t.Title.Contains("مراجعة تسوية"));
    }

    [Fact]
    public async Task S13_Block_Graphs_Validate_And_Run()
    {
        Item("صنف فحص أول", min: 5);
        Item("صنف فحص ثان", min: 5);
        Item("صنف بلا حد", min: 0, extra: new() { ["IsActive"] = false });

        var g1 = _sys.Context.Design.BlockGraphs.Single(g => g.Name == "فحص حدود المخزون");
        var g2 = _sys.Context.Design.BlockGraphs.Single(g => g.Name == "إشعار بعدد الأصناف");
        Assert.DoesNotContain(_sys.Blocks.Validate(g1), i => i.IsError);
        Assert.DoesNotContain(_sys.Blocks.Validate(g2), i => i.IsError);

        var before = _sys.Tasks.List(_admin, TaskListFilter.All).Count(t => t.Title == "مراجعة رصيد صنف وحدّه الأدنى");
        var r1 = await _sys.Blocks.RunAsync(g1, new BlockRunContext { Session = _admin });
        Assert.True(r1.Success, r1.Error);
        var after = _sys.Tasks.List(_admin, TaskListFilter.All).Count(t => t.Title == "مراجعة رصيد صنف وحدّه الأدنى");
        Assert.Equal(before + 2, after); // صنفان ذوا حد أدنى معرّف فقط

        var r2 = await _sys.Blocks.RunAsync(g2, new BlockRunContext { Session = _admin });
        Assert.True(r2.Success, r2.Error);
        Assert.Contains(_sys.Notifications.List(_admin), n => n.Title == "عدد الأصناف النشطة" && n.Body == "2");
    }

    [Fact]
    public void S14_Roles_Reader_Cannot_Write_Keeper_Can()
    {
        var item = Item("صنف الأدوار");

        var readerRole = _sys.Users.FindRole("قراءة فقط")!;
        var rname = "ro" + Math.Abs("قراءة فقط".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = rname, DisplayName = "قارئ", RoleIds = [readerRole.Id] }, "User@12345");
        var reader = _sys.Login(rname, "User@12345");
        Assert.ThrowsAny<HudHudException>(() => Save(Items, new() { ["Name"] = "ممنوع" }, reader));
        Assert.NotNull(RowsOf("كشف المخزون")); // القراءة والاستعلامات مسموحة (بصلاحية العملية)

        var keeperRole = _sys.Users.FindRole("أمين المخزن")!;
        var kname = "kp" + Math.Abs("أمين المخزن".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = kname, DisplayName = "أمين", RoleIds = [keeperRole.Id] }, "User@12345");
        var keeper = _sys.Login(kname, "User@12345");
        Assert.True(Save(Movement, new Dictionary<string, object?>
        {
            ["Type"] = "وارد", ["ItemID"] = item, ["MovementDate"] = "2026-01-10", ["Quantity"] = 4d
        }, keeper) > 0);
    }

    [Fact]
    public void S15_Inactive_Item_Keeps_Its_History_And_Balance()
    {
        var item = Item("صنف سيُعطَّل");
        Mv("وارد", item, 40);
        Mv("صادر", item, 15);

        Save(Items, new Dictionary<string, object?>
        {
            ["Name"] = "صنف سيُعطَّل", ["ItemType"] = "منتج", ["Unit"] = "قطعة",
            ["MinStock"] = 0d, ["ReorderPoint"] = 0d, ["IsActive"] = false
        }, id: item);

        Assert.Equal(25m, BalanceOf(item));
        Assert.Equal(40m, Convert.ToDecimal(RowByCode("إجمالي الوارد للصنف", CodeOf(item))[2] ?? 0m));
        Assert.Equal(15m, Convert.ToDecimal(RowByCode("إجمالي الصادر للصنف", CodeOf(item))[2] ?? 0m));
    }

    [Fact]
    public void S16_Package_Import_Full_Cycle()
    {
        var (path, sha) = SmartInventoryPackageBuilder.Build(Path.Combine(_env.Root, "smart.hh360"));
        Assert.True(File.Exists(path));
        Assert.Equal(64, sha.Length);

        var info = _env.Platform.ImportPackageCore(path, newName: "مخزون ذكي مستورد", adminUser: "admin", adminPassword: TestEnv.AdminPassword);
        var (sys, admin) = _env.Open(info.SystemId);
        try
        {
            Assert.Empty(DesignValidator.Validate(sys.Context.Design));
            Assert.Equal(6, sys.Context.Design.Tables.Count);
            Assert.Equal(18, sys.Context.Design.Reports.Count);
            Assert.Equal(2, sys.Context.Design.Workflows.Count);
            Assert.Equal(2, sys.Context.Design.BlockGraphs.Count);
            Assert.Equal(5, sys.Context.Design.ComplexOperations.Count);
            Assert.True(sys.Context.Design.DerivedStock?.Enabled == true);
            Assert.All(sys.Context.Design.Tables, t => Assert.Equal(0, sys.Records.Count(admin, t)));
        }
        finally { _env.Close(sys); }
    }

    [Fact]
    public void S17_Suppliers_And_Recipients_Relations_Stamp_Names_And_Block_Delete()
    {
        var item = Item("صنف الأطراف");
        var supplier = Save("Suppliers", new Dictionary<string, object?> { ["Name"] = "مورد الاختبار", ["Phone"] = "700000001", ["IsActive"] = true });
        var recipient = Save("Recipients", new Dictionary<string, object?> { ["Name"] = "فرع الاختبار", ["RecipientType"] = "فرع داخلي", ["IsActive"] = true });

        var inId = Mv("وارد", item, 10, extra: new() { ["SupplierID"] = supplier });
        Assert.Equal("مورد الاختبار", Values.Text(Get(Movement, inId)["Supplier"])); // stamped from relation

        var outId = Mv("صادر", item, 4, extra: new() { ["RecipientID"] = recipient });
        Assert.Equal("فرع الاختبار", Values.Text(Get(Movement, outId)["Recipient"]));

        // a party with movements cannot be deleted (history protection)
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T("Suppliers"), supplier, "اختبار حماية"));
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T("Recipients"), recipient, "اختبار حماية"));
    }

    [Fact]
    public void S18_Duplicate_Movements_Suspected_And_Stagnant_Items()
    {
        var dup = Item("صنف التكرار المحتمل");
        var once = Item("صنف متحرك مرة");
        var idle = Item("صنف راكد");
        Mv("وارد", dup, 8, "2026-03-01", new() { ["DocumentNumber"] = "DUP-1" });
        Mv("وارد", dup, 8, "2026-03-01", new() { ["DocumentNumber"] = "DUP-1" }); // identical twin
        Mv("وارد", once, 3, "2026-03-02");

        var dupRow = RowsOf("حركات محتملة التكرار").Single(r => Values.Text(r[3]) == "DUP-1");
        Assert.Equal("صنف التكرار المحتمل", Values.Text(dupRow[0]));
        Assert.Equal(2m, Convert.ToDecimal(dupRow[4] ?? 0m));

        var counts = RowsOf("أصناف لم تتحرك").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal(0m, Convert.ToDecimal(counts[CodeOf(idle)][4] ?? 0m));
        Assert.Equal(1m, Convert.ToDecimal(counts[CodeOf(once)][4] ?? 0m));
        Assert.Equal(2m, Convert.ToDecimal(counts[CodeOf(dup)][4] ?? 0m));
    }

    [Fact]
    public void S19_Voucher_Reports_And_Party_Screens_Registered()
    {
        var d = _sys.Context.Design;
        Assert.Contains(d.Reports, r => r.Name == "RptReceiptVoucher");
        Assert.Contains(d.Reports, r => r.Name == "RptIssueVoucher");
        Assert.Contains(d.Reports, r => r.Name == "RptNoMovementItems");
        Assert.Contains(d.Screens, s => s.Name == "SuppliersScreen");
        Assert.Contains(d.Screens, s => s.Name == "RecipientsScreen");
        Assert.Contains(d.Tables.Select(t => t.Name), n => n == "Suppliers");
        Assert.Contains(d.Tables.Select(t => t.Name), n => n == "Recipients");
    }
}
