using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using HudHud360.Engines.System;
using HudHud360.Engines.Templates;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Acceptance tests for the importable template «مخزن حسين» (HusseinWarehouse): one unified movement
/// card (وارد/صادر by Type, party fields show/hide + purge), items defined once with composite-unique
/// duplicate prevention, derived balances from active movements only (cancelled excluded everywhere
/// including the guard via EffectiveQuantity), the negative-balance policy, and the spec arithmetic
/// backbone (§16.6): in 100, out 30, in 20, out 15 → وارد 120 / صادر 45 / متبقي 75, then an edit
/// and a cancellation re-derive correctly.
/// </summary>
public sealed class HusseinWarehouseTemplateTests : IDisposable
{
    private const string Items = "Items", Movement = "StockMovements",
        Settings = "InventorySettings", OperationLog = "OperationLog";

    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private long? _settingsId;
    public void Dispose() => _env.Dispose();

    public HusseinWarehouseTemplateTests()
    {
        (_, _sys, _admin) = _env.NewSystem("", HusseinWarehouseTemplate.Id);
    }

    // ------------------------------------------------------------------ helpers
    private TableDef T(string name) => _sys.Context.Design.Table(name)!;
    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;
    private long Count(string table, UserSession? s = null) => _sys.Records.Count(s ?? _admin, T(table));
    private Dictionary<string, object?> Get(string table, long id) => _sys.Context.Repository.Get(T(table), id)!;

    private long Item(string name, string type = "منتج", string unit = "قطعة", double min = 0, Dictionary<string, object?>? extra = null)
    {
        var v = new Dictionary<string, object?> { ["Name"] = name, ["ItemType"] = type, ["Unit"] = unit, ["MinStock"] = min, ["IsActive"] = true };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(Items, v);
    }
    private string CodeOf(long item) => Values.Text(Get(Items, item)["Code"]);

    private static Dictionary<string, object?> MvValues(string type, long item, double qty, string date = "2026-01-10") =>
        new() { ["Type"] = type, ["ItemID"] = item, ["MovementDate"] = date, ["Quantity"] = qty };

    private long Mv(string type, long item, double qty, string date = "2026-01-10", Dictionary<string, object?>? extra = null)
    {
        var v = MvValues(type, item, qty, date);
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(Movement, v);
    }

    private List<object?[]> RowsOf(string queryName)
    {
        var q = _sys.Context.Design.Queries.Single(x => x.Name == queryName);
        return _sys.Queries.Run(_admin, q).Rows;
    }
    // statement columns (exactly six, spec order): اسم الصنف0، نوع الصنف1، الوحدة2، إجمالي الوارد3، إجمالي الصادر4، الكمية المتبقية5
    private object?[] StatementRow(string itemName) =>
        Assert.Single(RowsOf("المخزون الحالي"), r => Values.Text(r[0]) == itemName);
    private decimal InOf(string itemName) => Convert.ToDecimal(StatementRow(itemName)[3] ?? 0m);
    private decimal OutOf(string itemName) => Convert.ToDecimal(StatementRow(itemName)[4] ?? 0m);
    private decimal BalOf(string itemName) => Convert.ToDecimal(StatementRow(itemName)[5] ?? 0m);

    private long SaveSettings(bool allowNegative)
    {
        _settingsId = Save(Settings, new()
        {
            ["SystemName"] = "مخزن حسين", ["WarehouseName"] = "المخزن الرئيسي", ["DefaultMinStock"] = 0d, ["AllowNegativeStock"] = allowNegative
        }, id: _settingsId);
        return _settingsId.Value;
    }

    // ================================================================== H01 structure
    [Fact]
    public void H01_Template_Registered_System_Created_Empty_And_Design_Valid()
    {
        var tpl = TemplateCatalog.Find(HusseinWarehouseTemplate.Id)!;
        Assert.Equal(HusseinWarehouseTemplate.Name, tpl.Name);
        Assert.Equal(HusseinWarehouseTemplate.SystemName, _sys.Context.Info.Name);
        Assert.Empty(DesignValidator.Validate(_sys.Context.Design));
        Assert.All(_sys.Context.Design.Tables, t => Assert.Equal(0, Count(t.Name)));

        var d = _sys.Context.Design;
        Assert.Equal(4, d.Tables.Count);
        Assert.Equal(7, d.Screens.Count);
        Assert.Equal(10, d.Reports.Count);
        Assert.Equal(9, d.Rules.Count);
        Assert.Equal(4, d.ComplexOperations.Count);
        Assert.Equal(11, d.Queries.Count);
        Assert.True(d.DerivedStock?.Enabled == true);
        Assert.Equal("EffectiveQuantity", d.DerivedStock!.QuantityField); // guard reads the cancel-aware quantity
        Assert.Equal(5, HusseinWarehouseTemplate.Build().Roles.Count);
        // old inventory templates stay untouched and independent
        Assert.NotNull(TemplateCatalog.Find(NewWarehouseTemplate.Id));
        Assert.NotNull(TemplateCatalog.Find(SmartInventoryTemplate.Id));
    }

    [Fact]
    public void H02_Spec_Arithmetic_120_45_75_And_Statement_Six_Columns()
    {
        var item = Item("صنف الحساب الدقيق");
        Mv("وارد", item, 100, "2026-01-05");
        Mv("صادر", item, 30, "2026-01-10");
        Mv("وارد", item, 20, "2026-01-15");
        Mv("صادر", item, 15, "2026-01-20");

        var row = StatementRow("صنف الحساب الدقيق");
        Assert.Equal(6, row.Length);                       // exactly the six specified columns, in order
        Assert.Equal("منتج", Values.Text(row[1]));          // نوع الصنف
        Assert.Equal("قطعة", Values.Text(row[2]));          // الوحدة
        Assert.Equal(120m, Convert.ToDecimal(row[3] ?? 0m)); // إجمالي الوارد
        Assert.Equal(45m, Convert.ToDecimal(row[4] ?? 0m));  // إجمالي الصادر
        Assert.Equal(75m, Convert.ToDecimal(row[5] ?? 0m));  // الكمية المتبقية
    }

    [Fact]
    public void H03_Edit_And_Cancel_Recompute_Without_Duplicating_Movements()
    {
        var item = Item("صنف التعديل والإلغاء");
        Mv("وارد", item, 100, "2026-01-05");
        var out30 = Mv("صادر", item, 30, "2026-01-10");
        var in20 = Mv("وارد", item, 20, "2026-01-15");
        Mv("صادر", item, 15, "2026-01-20");

        // تعديل كمية الصادر 30 ← 40 (نفس السجل، لا تكرار)
        Save(Movement, MvValues("صادر", item, 40, "2026-01-10"), id: out30);
        Assert.Equal(120m, InOf("صنف التعديل والإلغاء"));
        Assert.Equal(55m, OutOf("صنف التعديل والإلغاء"));
        Assert.Equal(65m, BalOf("صنف التعديل والإلغاء"));
        Assert.Equal(4, Count(Movement));

        // إلغاء الوارد 20 بحالة ملغاة + سبب: يبقى السجل ويخرج من الحساب
        var cancel = MvValues("وارد", item, 20, "2026-01-15");
        cancel["Status"] = "ملغاة"; cancel["CancelReason"] = "إلغاء ضمن اختبار القبول";
        Save(Movement, cancel, id: in20);
        Assert.Equal(100m, InOf("صنف التعديل والإلغاء"));
        Assert.Equal(55m, OutOf("صنف التعديل والإلغاء"));
        Assert.Equal(45m, BalOf("صنف التعديل والإلغاء"));
        Assert.Equal(4, Count(Movement)); // التاريخ محفوظ
        Assert.Equal("ملغاة", Values.Text(Get(Movement, in20)["Status"]));
        Assert.Equal(0m, Convert.ToDecimal(Get(Movement, in20)["EffectiveQuantity"] ?? 0m));

        // إجماليات الاستعلامات النشطة فقط
        var totals = Assert.Single(RowsOf("إجمالي الوارد للصنف"), r => Values.Text(r[0]) == CodeOf(item));
        Assert.Equal(100m, Convert.ToDecimal(totals[2] ?? 0m));
        Assert.Equal(1m, Convert.ToDecimal(totals[3] ?? 0m)); // عدد الحركات النشطة فقط
    }

    [Fact]
    public void H04_Guard_Excludes_Cancelled_And_Blocks_Harmful_Cancels_Atomically()
    {
        var item = Item("صنف الحارس الذكي");
        var inflow = Mv("وارد", item, 100, "2026-01-05");
        var outflow = Mv("صادر", item, 100, "2026-01-10");
        Assert.Equal(0m, BalOf("صنف الحارس الذكي"));

        // إلغاء الوارد المؤسس للصادر ممنوع (كان سيجعل الرصيد سالبًا) — ولا أثر جانبي
        var cancelIn = MvValues("وارد", item, 100, "2026-01-05"); cancelIn["Status"] = "ملغاة";
        Assert.ThrowsAny<HudHudException>(() => Save(Movement, cancelIn, id: inflow));
        Assert.Equal(0m, BalOf("صنف الحارس الذكي"));
        Assert.Equal(2, Count(Movement));

        // إلغاء الصادر مسموح ويحرر الرصيد للحارس (الملغاة خارج إعادة حساب الحارس)
        var cancelOut = MvValues("صادر", item, 100, "2026-01-10"); cancelOut["Status"] = "ملغاة";
        Save(Movement, cancelOut, id: outflow);
        Assert.Equal(100m, BalOf("صنف الحارس الذكي"));

        // صرف زائد مرفوض ذريًا: لا يُحفظ شيء ولا يتغير الرصيد
        Assert.ThrowsAny<HudHudException>(() => Mv("صادر", item, 101, "2026-01-12"));
        Assert.Equal(100m, BalOf("صنف الحارس الذكي"));
        Assert.Equal(2, Count(Movement));

        // صرف كامل الرصيد مسموح بعد الإلغاء
        Mv("صادر", item, 100, "2026-01-12");
        Assert.Equal(0m, BalOf("صنف الحارس الذكي"));
    }

    [Fact]
    public void H05_Quantity_And_Required_Data_Rules()
    {
        var item = Item("صنف التحقق");
        Assert.ThrowsAny<HudHudException>(() => Mv("وارد", item, 0));
        Assert.ThrowsAny<HudHudException>(() => Mv("صادر", item, -5));
        Assert.ThrowsAny<HudHudException>(() => Save(Movement, new Dictionary<string, object?>
        {
            ["Type"] = "وارد", ["MovementDate"] = "2026-01-10", ["Quantity"] = 5d // بلا صنف
        }));
        Assert.ThrowsAny<HudHudException>(() => Save(Movement, new Dictionary<string, object?>
        {
            ["ItemID"] = item, ["MovementDate"] = "2026-01-10", ["Quantity"] = 5d // بلا نوع حركة
        }));
        Assert.True(Mv("وارد", item, 5) > 0);
    }

    [Fact]
    public void H06_Duplicate_Item_Prevented_By_Composite_Unique_Index()
    {
        Item("صنف فريد", type: "منتج", unit: "قطعة");
        Assert.ThrowsAny<Exception>(() => Item("صنف فريد", type: "منتج", unit: "قطعة")); // الاسم+النوع+الوحدة
        Assert.True(Item("صنف فريد", type: "منتج", unit: "علبة") > 0);                    // وحدة مختلفة: صنف آخر
        Assert.True(Item("صنف فريد", type: "مادة خام", unit: "قطعة") > 0);                // نوع مختلف: صنف آخر
        Assert.Equal(3, Count(Items));
    }

    [Fact]
    public void H07_Item_Data_Stamped_And_Inactive_Item_Blocked_For_New_Movements()
    {
        var item = Item("مسامير صلب", type: "قطع غيار", unit: "علبة");
        var mvId = Mv("وارد", item, 12, extra: new() { ["Supplier"] = "مخزن الجملة" });
        var mv = Get(Movement, mvId);
        Assert.Equal(CodeOf(item), Values.Text(mv["ItemCodeSnapshot"]));
        Assert.Equal("مسامير صلب", Values.Text(mv["ItemNameSnapshot"]));
        Assert.Equal("قطع غيار", Values.Text(mv["ItemTypeSnapshot"]));
        Assert.Equal("علبة", Values.Text(mv["UnitSnapshot"]));
        Assert.False(string.IsNullOrWhiteSpace(Values.Text(mv["CreatedAt"])));

        // تعطيل الصنف: حركات جديدة ممنوعة، وإلغاء حركة قديمة ما يزال ممكنًا
        Save(Items, new Dictionary<string, object?>
        {
            ["Name"] = "مسامير صلب", ["ItemType"] = "قطع غيار", ["Unit"] = "علبة", ["MinStock"] = 0d, ["IsActive"] = false
        }, id: item);
        Assert.ThrowsAny<HudHudException>(() => Mv("وارد", item, 1));
        var cancel = MvValues("وارد", item, 12); cancel["Status"] = "ملغاة"; cancel["Supplier"] = "مخزن الجملة";
        Assert.True(Save(Movement, cancel, id: mvId) > 0);
    }

    [Fact]
    public void H08_Unified_Card_Dynamic_Party_Fields_And_Type_Purge_Rules()
    {
        var mvT = T(Movement);
        var supplierId = mvT.Field("Supplier")!.Id;
        var recipientId = mvT.Field("Recipient")!.Id;

        var onIn = _sys.Rules.Evaluate(mvT, new Dictionary<string, object?> { ["Type"] = "وارد" }, RuleTrigger.FormLoad, _admin);
        Assert.False(onIn.IsHidden(supplierId));
        Assert.True(onIn.IsHidden(recipientId));

        var onOut = _sys.Rules.Evaluate(mvT, new Dictionary<string, object?> { ["Type"] = "صادر", ["Supplier"] = "اسم قديم" }, RuleTrigger.FieldChange, _admin);
        Assert.True(onOut.IsHidden(supplierId));
        Assert.False(onOut.IsHidden(recipientId));
        Assert.True(onOut.SetValues.TryGetValue("Supplier", out var purged));
        Assert.Equal("", Values.Text(purged)); // تُمسح بيانات الوارد عند التبديل إلى صادر

        // بنيويًا: بطاقة حركة واحدة موحدة، ونوع الحركة ظاهر (غير مخفي) في مقدمتها
        var moveForms = _sys.Context.Design.Forms.Where(f => f.TableId == mvT.Id).ToList();
        Assert.Single(moveForms);
        var typeField = mvT.Field("Type")!.Id;
        var typeEntry = moveForms[0].Sections.SelectMany(s => s.Fields).Single(f => f.FieldId == typeField);
        Assert.False(typeEntry.Hidden);
        Assert.DoesNotContain(_sys.Context.Design.Screens, s => s.Name is "InboundScreen" or "OutboundScreen");
        Assert.Contains(_sys.Context.Design.Screens, s => s.Name == "MovementsScreen");
    }

    [Fact]
    public void H09_Statement_Includes_Never_Moved_Items_With_Zeros()
    {
        Item("صنف لم يتحرك بعد");
        var row = StatementRow("صنف لم يتحرك بعد");
        Assert.Equal(0m, Convert.ToDecimal(row[3] ?? 0m));
        Assert.Equal(0m, Convert.ToDecimal(row[4] ?? 0m));
        Assert.Equal(0m, Convert.ToDecimal(row[5] ?? 0m));
    }

    [Fact]
    public void H10_Type_Change_Edit_Recalculates_And_Clears_Stale_Party()
    {
        var item = Item("صنف تبديل النوع");
        Mv("وارد", item, 100, "2026-01-05");
        var mv2 = Mv("وارد", item, 50, "2026-01-06", new() { ["Supplier"] = "مورد أول" });

        // تبديل الحركة الثانية وارد ← صادر مع جهة مستلمة
        var edit = MvValues("صادر", item, 50, "2026-01-06");
        edit["Recipient"] = "فرع التسليم";
        Save(Movement, edit, id: mv2);

        Assert.Equal(100m, InOf("صنف تبديل النوع"));
        Assert.Equal(50m, OutOf("صنف تبديل النوع"));
        Assert.Equal(50m, BalOf("صنف تبديل النوع"));
        var saved = Get(Movement, mv2);
        Assert.Equal("فرع التسليم", Values.Text(saved["Recipient"]));
        Assert.True(string.IsNullOrWhiteSpace(Values.Text(saved["Supplier"]))); // مُطهَّر بقاعدة التبديل
        Assert.Equal(2, Count(Movement)); // لا حركة مكررة
    }

    [Fact]
    public void H11_Low_Zero_And_Negative_Alerts_And_AllowNegative_Policy()
    {
        var low = Item("صنف منخفض حسين", min: 10);
        var zero = Item("صنف صفري حسين", min: 5);
        var neg = Item("صنف سالب حسين");
        Mv("وارد", low, 5);
        Mv("وارد", neg, 10);

        Assert.Contains(RowsOf("أصناف منخفضة الرصيد"), r => Values.Text(r[0]) == CodeOf(low));
        Assert.Contains(RowsOf("أصناف ذات رصيد صفري"), r => Values.Text(r[0]) == CodeOf(zero));
        Assert.DoesNotContain(RowsOf("أصناف ذات رصيد سالب"), r => Values.Text(r[0]) == CodeOf(neg));

        SaveSettings(true); // السماح بالسالب من الإعدادات
        Mv("صادر", neg, 25);
        Assert.Equal(-15m, BalOf("صنف سالب حسين"));
        Assert.Contains(RowsOf("أصناف ذات رصيد سالب"), r => Values.Text(r[0]) == CodeOf(neg));
    }

    [Fact]
    public void H12_Grouped_Queries_Supplier_Recipient_TopMoved_Daily()
    {
        var a = Item("صنف التجميعات أ"); var b = Item("صنف التجميعات ب");
        Mv("وارد", a, 100, "2026-01-05", new() { ["Supplier"] = "مورد الشمال" });
        Mv("وارد", b, 30, "2026-01-05", new() { ["Supplier"] = "مورد الشمال" });
        Mv("صادر", a, 20, "2026-01-06", new() { ["Recipient"] = "فرع صنعاء" });
        Mv("صادر", a, 5, "2026-01-06", new() { ["Recipient"] = "فرع عدن" });
        Mv("صادر", b, 7, "2026-01-07", new() { ["Recipient"] = "فرع صنعاء" });

        var bySupplier = RowsOf("الوارد حسب المورد").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal(130m, Convert.ToDecimal(bySupplier["مورد الشمال"][1] ?? 0m));
        Assert.Equal(2m, Convert.ToDecimal(bySupplier["مورد الشمال"][2] ?? 0m));

        var byRecipient = RowsOf("الصادر حسب الجهة المستلمة").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal(27m, Convert.ToDecimal(byRecipient["فرع صنعاء"][1] ?? 0m));

        var top = RowsOf("الأصناف الأكثر حركة").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal(3m, Convert.ToDecimal(top["صنف التجميعات أ"][1] ?? 0m)); // 3 حركات نشطة
        Assert.Equal(2m, Convert.ToDecimal(top["صنف التجميعات ب"][1] ?? 0m));
        Assert.Equal(100m, Convert.ToDecimal(top["صنف التجميعات أ"][2] ?? 0m)); // إجمالي الوارد المؤثر

        var daily = RowsOf("إجمالي الحركات اليومية").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal(130m, Convert.ToDecimal(daily["2026-01-05"][1] ?? 0m));
    }

    [Fact]
    public void H13_Delete_Protection_And_Roles()
    {
        var item = Item("صنف محمي من الحذف");
        Mv("وارد", item, 10);
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T(Items), item, "محاولة حذف مرتبط"));

        var readerRole = _sys.Users.FindRole("قراءة فقط")!;
        var rname = "ro" + Math.Abs("قراءة فقط".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = rname, DisplayName = "قارئ", RoleIds = [readerRole.Id] }, "User@12345");
        var reader = _sys.Login(rname, "User@12345");
        Assert.ThrowsAny<HudHudException>(() => Save(Movement, MvValues("وارد", item, 1), reader));

        var keeperRole = _sys.Users.FindRole("أمين المخزن")!;
        var kname = "kp" + Math.Abs("أمين المخزن".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = kname, DisplayName = "أمين", RoleIds = [keeperRole.Id] }, "User@12345");
        var keeper = _sys.Login(kname, "User@12345");
        Assert.True(Save(Movement, MvValues("صادر", item, 4), keeper) > 0);
    }

    [Fact]
    public void H14_Settings_Screen_Backup_Restore_Wired_And_Item_Timestamps()
    {
        var settingsScreen = _sys.Context.Design.Screens.Single(s => s.Name == "SettingsScreen");
        var backupBtn = settingsScreen.FindComponent("btnBackup")!;
        Assert.Contains(backupBtn.Events["Click"], a => a.Type == ActionType.Backup);
        var restoreBtn = settingsScreen.FindComponent("btnRestore")!;
        Assert.Contains(restoreBtn.Events["Click"], a => a.Type == ActionType.RestoreBackup);

        var item = Item("صنف التواريخ");
        var created = Get(Items, item);
        Assert.False(string.IsNullOrWhiteSpace(Values.Text(created["CreatedAt"])));
        Assert.False(string.IsNullOrWhiteSpace(Values.Text(created["UpdatedAt"])));
    }

    [Fact]
    public void H15_Reports_Registered_As_Specified()
    {
        var names = _sys.Context.Design.Reports.Select(r => r.Name).ToHashSet();
        foreach (var n in new[]
        {
            "RptCurrentStock", "RptInbound", "RptOutbound", "RptLedger", "RptItemMovements",
            "RptPeriod", "RptItemsByType", "RptItemsByUnit", "RptNegativeBalances", "RptLowStock"
        })
            Assert.Contains(n, names);
    }

    [Fact]
    public void H16_Package_Import_Full_Cycle()
    {
        var (path, sha) = HusseinWarehousePackageBuilder.Build(Path.Combine(_env.Root, "hussein.hh360"));
        Assert.True(File.Exists(path));
        Assert.Equal(64, sha.Length);

        var info = _env.Platform.ImportPackageCore(path, newName: "مخزن حسين المستورد", adminUser: "admin", adminPassword: TestEnv.AdminPassword);
        var (sys, admin) = _env.Open(info.SystemId);
        try
        {
            Assert.Empty(DesignValidator.Validate(sys.Context.Design));
            Assert.Equal(4, sys.Context.Design.Tables.Count);
            Assert.Equal(10, sys.Context.Design.Reports.Count);
            Assert.True(sys.Context.Design.DerivedStock?.Enabled == true);
            Assert.All(sys.Context.Design.Tables, t => Assert.Equal(0, sys.Records.Count(admin, t)));
        }
        finally { _env.Close(sys); }
    }
}
