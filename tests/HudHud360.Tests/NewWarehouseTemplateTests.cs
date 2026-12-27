using System.Globalization;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Schema;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using HudHud360.Engines.Operations;
using HudHud360.Engines.Platform;
using HudHud360.Engines.System;
using HudHud360.Engines.Templates;
using HudHud360.Reporting;
using HudHud360.Security;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Acceptance tests for the importable template «مخزن جديد» (NewWarehouse): structure on the platform's
/// real engines, the official package import cycle, derived balances (never stored), the engine-enforced
/// negative-balance policy (current and historical, on save/edit/delete), unregistered-item movements with
/// snapshots, item deletion protection, reports/print/export, unified search, settings + backup wiring,
/// audit, role enforcement, the stock-status operation, restart persistence, and system isolation.
/// Arithmetic backbone (spec §16): in 100+50+30, out 20+40 → 180/60/120; edit in 100→120 → 200/60/140;
/// delete out 20 → 200/40/160.
/// </summary>
public sealed class NewWarehouseTemplateTests : IDisposable
{
    private const string Items = "Items", Movement = "StockMovements",
        Settings = "InventorySettings", OperationLog = "OperationLog";

    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private long? _settingsId;
    public void Dispose() => _env.Dispose();

    public NewWarehouseTemplateTests()
    {
        (_, _sys, _admin) = _env.NewSystem("", NewWarehouseTemplate.Id);
    }

    // ------------------------------------------------------------------ helpers
    private TableDef T(string name) => _sys.Context.Design.Table(name)!;
    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;
    private long Count(string table, UserSession? s = null) => _sys.Records.Count(s ?? _admin, T(table));
    private Dictionary<string, object?> Get(string table, long id) => _sys.Context.Repository.Get(T(table), id)!;

    private long Item(string name, string unit = "قطعة", double min = 0, double reorder = 0) =>
        Save(Items, new() { ["Name"] = name, ["ItemType"] = "منتج", ["Unit"] = unit, ["MinStock"] = min, ["ReorderPoint"] = reorder, ["IsActive"] = true });
    private string CodeOf(long item) => Values.Text(Get(Items, item)["Code"]);

    private long Mv(string type, long item, double qty, string date = "2026-01-10", UserSession? s = null, Dictionary<string, object?>? extra = null)
    {
        var v = new Dictionary<string, object?> { ["Type"] = type, ["ItemID"] = item, ["MovementDate"] = date, ["Quantity"] = qty };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(Movement, v, s);
    }
    private static Dictionary<string, object?> MvValues(string type, long item, double qty, string date) =>
        new() { ["Type"] = type, ["ItemID"] = item, ["MovementDate"] = date, ["Quantity"] = qty };

    private decimal BalanceViaQuery(string code)
    {
        var q = _sys.Context.Design.Queries.Single(x => x.Name == "رصيد الصنف");
        var r = _sys.Queries.Run(_admin, q);
        var row = Assert.Single(r.Rows, row => Values.Text(row[0]) == code);
        return Convert.ToDecimal(row[4] ?? 0m);
    }
    private decimal BalanceOf(long item) => BalanceViaQuery(CodeOf(item));
    private decimal TotalViaQuery(string queryName, string code)
    {
        var q = _sys.Context.Design.Queries.Single(x => x.Name == queryName);
        var r = _sys.Queries.Run(_admin, q);
        var row = Assert.Single(r.Rows, row => Values.Text(row[0]) == code);
        return Convert.ToDecimal(row[2] ?? 0m);
    }
    private long SaveSettings(bool allowNegative)
    {
        _settingsId = Save(Settings, new()
        {
            ["WarehouseName"] = "المخزن الرئيسي", ["DefaultMinStock"] = 0d, ["AllowNegativeStock"] = allowNegative
        }, id: _settingsId);
        return _settingsId.Value;
    }

    // ================================================================== N01–N06 structure & import cycle
    [Fact]
    public void N01_Template_Registered_System_Created_Empty_And_Design_Valid()
    {
        var tpl = TemplateCatalog.Find(NewWarehouseTemplate.Id)!;
        Assert.Equal(NewWarehouseTemplate.Name, tpl.Name);
        Assert.Equal(NewWarehouseTemplate.SystemName, _sys.Context.Info.Name);
        Assert.Empty(DesignValidator.Validate(_sys.Context.Design));                 // platform validation passes
        Assert.All(_sys.Context.Design.Tables, t => Assert.Equal(0, Count(t.Name))); // structure only, no data
    }

    [Fact]
    public void N02_Tables_Fields_Relations_Real_FKs_And_DerivedStock_Def()
    {
        foreach (var n in new[] { Items, Movement, Settings, OperationLog }) Assert.NotNull(T(n));
        Assert.NotNull(T(Items).Field("Code")); Assert.NotNull(T(Items).Field("Name"));
        Assert.NotNull(T(Items).Field("ItemType")); Assert.NotNull(T(Items).Field("Unit"));
        Assert.NotNull(T(Items).Field("MinStock")); Assert.NotNull(T(Items).Field("ReorderPoint"));
        Assert.NotNull(T(Movement).Field("Type")); Assert.NotNull(T(Movement).Field("Quantity"));
        Assert.NotNull(T(Movement).Field("BalanceEffect")); Assert.NotNull(T(Movement).Field("ItemID"));
        Assert.NotNull(T(Movement).Field("ItemNameSnapshot")); Assert.NotNull(T(Movement).Field("Supplier"));
        Assert.NotNull(T(Movement).Field("Recipient")); Assert.NotNull(T(Movement).Field("DocumentNumber"));
        Assert.NotNull(T(Settings).Field("AllowNegativeStock"));
        // types & engine-computed effect
        Assert.Equal(FieldType.AutoNumber, T(Items).Field("Code")!.Type);
        Assert.Equal(FieldType.AutoNumber, T(Movement).Field("MovementNumber")!.Type);
        Assert.Equal(FieldType.SingleChoice, T(Movement).Field("Type")!.Type);
        Assert.Equal(FieldType.Decimal, T(Movement).Field("Quantity")!.Type);
        Assert.True(T(Movement).Field("BalanceEffect")!.ReadOnly);
        // ItemID is optional: movements for unregistered items are allowed by design
        Assert.False(T(Movement).Field("ItemID")!.Required);
        // derived-stock policy def is part of the design (survives the package round-trip, see N05)
        Assert.True(_sys.Context.Design.DerivedStock?.Enabled == true);
        Assert.Equal(Movement, _sys.Context.Design.DerivedStock!.MovementsTable);
        // real FK in SQLite: StockMovements.ItemID -> Items
        using var c = _sys.Context.Db.Open();
        var mvFks = c.Query<string>($"SELECT \"from\" FROM pragma_foreign_key_list('{T(Movement).Name}')").ToList();
        Assert.Contains("ItemID", mvFks);
    }

    [Fact]
    public void N03_Eight_Destinations_Screens_Navigation_Reports_Queries_Rules_Roles()
    {
        var d = _sys.Context.Design;
        // 7 defined screens + the «التقارير» group from EnsureStandardNavigation = 8 destinations
        var names = d.Screens.Select(s => s.Name).ToList();
        foreach (var n in new[] { "NewWarehouseHome", "ItemsScreen", "InboundScreen", "OutboundScreen", "StockScreen", "SearchScreen", "InventorySettingsScreen" })
            Assert.Contains(n, names);
        Assert.Equal(7, d.Screens.Count);
        Assert.Equal(d.HomeScreenId, d.Screens.Single(s => s.Name == "NewWarehouseHome").Id);
        var navTargets = d.Navigation.Select(n => n.TargetType).ToList();
        Assert.Contains(NavTargetType.Screen, navTargets);
        Assert.Contains(NavTargetType.Group, navTargets);   // «الحركات» and/or «التقارير»
        Assert.Contains(NavTargetType.Audit, navTargets);   // «سجل التدقيق»
        Assert.Equal(11, d.Reports.Count);
        Assert.All(d.Reports, r => Assert.NotNull(d.Table(r.TableId)));
        Assert.Equal(9, d.Queries.Count);
        Assert.Contains(d.Queries, q => q.Name == "رصيد الصنف");
        Assert.Contains(d.Queries, q => q.Name == "كشف المخزون");
        Assert.Contains(d.Queries, q => q.Name == "أصناف منخفضة المخزون");
        Assert.Contains(d.Queries, q => q.Name == "أصناف وصلت إلى حد إعادة الطلب");
        Assert.Contains(d.Queries, q => q.Name == "أصناف ذات رصيد صفري");
        Assert.Contains(d.Queries, q => q.Name == "أصناف ذات رصيد سالب");
        Assert.Contains(d.Queries.Single(q => q.Name == "كشف المخزون").Columns, c => c.Operation is not null);
        Assert.Equal(5, d.ComplexOperations.Count); // stock status + 4 alert classifiers
        Assert.Equal(4, d.Rules.Count);
        Assert.Equal(5, _sys.Users.Roles().Count(r => !r.BuiltIn));
        // inbound/outbound forms preset the movement type (typed screens over one movements log)
        var inForm = d.Forms.Single(f => f.Name == "InboundForm");
        var typeField = d.Table(Movement)!.Field("Type")!;
        var inType = inForm.Sections.SelectMany(s => s.Fields).Single(f => f.FieldId == typeField.Id);
        Assert.Equal("وارد", inType.DefaultValue);
        Assert.True(inType.Hidden);
        var outForm = d.Forms.Single(f => f.Name == "OutboundForm");
        var outType = outForm.Sections.SelectMany(s => s.Fields).Single(f => f.FieldId == typeField.Id);
        Assert.Equal("صادر", outType.DefaultValue);
    }

    [Fact]
    public void N04_Inbound_And_Outbound_Screens_Filter_Buttons_And_Dashboard_Kpis()
    {
        var d = _sys.Context.Design;
        var inScreen = d.Screens.Single(s => s.Name == "InboundScreen");
        var outScreen = d.Screens.Single(s => s.Name == "OutboundScreen");
        var inFilter = inScreen.FindComponent("grid")!.Props[PropKeys.Filter];
        Assert.Contains("وارد", inFilter);
        Assert.Contains("صادر", outScreen.FindComponent("grid")!.Props[PropKeys.Filter]);
        var clicks = inScreen.AllComponents().SelectMany(c => c.Events.Values).SelectMany(v => v).ToList();
        Assert.Contains(clicks, b => b.Type == ActionType.Add);
        Assert.Contains(clicks, b => b.Type == ActionType.Delete);
        Assert.Contains(clicks, b => b.Type == ActionType.ExportXlsx);
        var home = d.Screens.Single(s => s.Name == "NewWarehouseHome");
        Assert.NotNull(home.FindComponent("kpiIn"));
        Assert.NotNull(home.FindComponent("kpiOut"));
        Assert.NotNull(home.FindComponent("chartType"));
        Assert.NotNull(home.FindComponent("gridRecent"));
        Assert.NotNull(d.Screens.Single(s => s.Name == "StockScreen").FindComponent("gridItems"));
    }

    [Fact]
    public void N05_Package_Import_Full_Cycle_Creates_Independent_System()
    {
        var (path, sha) = NewWarehousePackageBuilder.Build(Path.Combine(_env.Root, "pkg.hh360"));
        Assert.True(File.Exists(path));
        Assert.Equal(64, sha.Length);

        var info = _env.Platform.ImportPackageCore(path, newName: "مخزن جديد مستورد", adminUser: "admin", adminPassword: TestEnv.AdminPassword);
        Assert.Equal("مخزن جديد مستورد", info.Name);
        Assert.StartsWith("custom:", info.TemplateId);

        var (sys, admin) = _env.Open(info.SystemId);
        try
        {
            Assert.Empty(DesignValidator.Validate(sys.Context.Design));
            Assert.NotNull(sys.Context.Design.Table(Items));
            Assert.NotNull(sys.Context.Design.Table(Movement));
            Assert.Equal(7, sys.Context.Design.Screens.Count);
            Assert.Equal(11, sys.Context.Design.Reports.Count);
            Assert.Equal(9, sys.Context.Design.Queries.Count);
            Assert.True(sys.Context.Design.DerivedStock?.Enabled == true); // policy def survives serialization
            Assert.Equal(0, sys.Records.Count(admin, sys.Context.Design.Table(Movement)!)); // clean, no data
        }
        finally { _env.Close(sys); }
    }

    [Fact]
    public void N06_Package_Manifest_Is_Valid_Template_Format()
    {
        var (zip, _) = NewWarehousePackageBuilder.Build(Path.Combine(_env.Root, "m.hh360"));
        using var z = System.IO.Compression.ZipFile.OpenRead(zip);
        var manifest = Json.Deserialize<PackageManifest>(ArchiveTools.ReadText(z, "package.json")!);
        Assert.Equal("HudHud360.Package", manifest.Format);
        Assert.Equal(1, manifest.FormatVersion);
        Assert.False(manifest.IncludesData);                 // template, not a data dump
        Assert.False(manifest.PortableKeyIncluded);
        Assert.Equal(NewWarehouseTemplate.Id, manifest.Info.TemplateId);
        var payload = Json.Deserialize<CustomTemplatePayload>(ArchiveTools.ReadText(z, "design.json")!);
        Assert.Equal(4, payload.Design.Tables.Count);
        Assert.Equal(5, payload.Roles.Count);
    }

    // ================================================================== N07–N10 arithmetic, edit, delete, relink
    [Fact]
    public void N07_Acceptance_Arithmetic_Edit_And_Delete_Recompute_Derived_Balance()
    {
        var item = Item("صنف الحساب الرئيسي");
        var code = CodeOf(item);
        var in1 = Mv("وارد", item, 100, "2026-01-01");
        Mv("وارد", item, 50, "2026-01-02");
        Mv("وارد", item, 30, "2026-01-03");
        var out1 = Mv("صادر", item, 20, "2026-01-04");
        Mv("صادر", item, 40, "2026-01-05");

        // 180 in / 60 out / balance 120 — all derived from the movements log
        Assert.Equal(180m, TotalViaQuery("إجمالي الوارد للصنف", code));
        Assert.Equal(60m, TotalViaQuery("إجمالي الصادر للصنف", code));
        Assert.Equal(120m, BalanceOf(item));

        // edit first inbound 100 -> 120: 200 / 60 / 140 without touching anything else
        Save(Movement, MvValues("وارد", item, 120, "2026-01-01"), id: in1);
        Assert.Equal(200m, TotalViaQuery("إجمالي الوارد للصنف", code));
        Assert.Equal(60m, TotalViaQuery("إجمالي الصادر للصنف", code));
        Assert.Equal(140m, BalanceOf(item));

        // delete the 20 outbound: 200 / 40 / 160
        _sys.Records.Delete(_admin, T(Movement), out1, "تصحيح ضمن اختبار القبول");
        Assert.Equal(200m, TotalViaQuery("إجمالي الوارد للصنف", code));
        Assert.Equal(40m, TotalViaQuery("إجمالي الصادر للصنف", code));
        Assert.Equal(160m, BalanceOf(item));

        // chronological ledger query: sorted by date (movement number breaks ties), sums to the balance
        var q = _sys.Context.Design.Queries.Single(x => x.Name == "سجل حركة الصنف");
        var rows = _sys.Queries.Run(_admin, q).Rows.Where(r => Values.Text(r[3]) == "صنف الحساب الرئيسي").ToList();
        Assert.Equal(4, rows.Count);
        var dates = rows.Select(r => Values.Text(r[1])).ToList();
        Assert.Equal(dates.OrderBy(x => x, StringComparer.Ordinal).ToList(), dates);
        Assert.Equal(160m, rows.Sum(r => Convert.ToDecimal(r[5] ?? 0m)));
    }

    [Fact]
    public void N08_Relink_Movement_To_Another_Item_Recomputes_Both_Balances_And_Snapshot()
    {
        var a = Item("صنف أول للنقل");
        var b = Item("صنف ثان للنقل");
        Mv("وارد", a, 100, "2026-01-01");
        Mv("وارد", b, 50, "2026-01-01");
        var outA = Mv("صادر", a, 40, "2026-01-02");
        Assert.Equal(60m, BalanceOf(a));
        Assert.Equal(50m, BalanceOf(b));

        Save(Movement, MvValues("صادر", b, 40, "2026-01-02"), id: outA);
        Assert.Equal(100m, BalanceOf(a));
        Assert.Equal(10m, BalanceOf(b));
        // snapshot follows the owning item after a relink (engine guard re-stamps it)
        Assert.Equal("صنف ثان للنقل", Values.Text(Get(Movement, outA)["ItemNameSnapshot"]));
    }

    [Fact]
    public void N09_BalanceEffect_Is_Rule_Computed_And_Not_Editable()
    {
        var item = Item("صنف الأثر");
        var mvIn = Mv("وارد", item, 10);
        Assert.Equal(10m, Convert.ToDecimal(Get(Movement, mvIn)["BalanceEffect"]));   // وارد -> +Quantity
        var mvOut = Mv("صادر", item, 4);
        Assert.Equal(-4m, Convert.ToDecimal(Get(Movement, mvOut)["BalanceEffect"]));  // صادر -> -Quantity
        // hand-editing the stored effect is overwritten by the BeforeSave rule (10 -> 6 keeps balance 2 >= 0)
        Save(Movement, new() { ["Type"] = "وارد", ["ItemID"] = item, ["MovementDate"] = "2026-01-10", ["Quantity"] = 6d, ["BalanceEffect"] = 999d }, id: mvIn);
        Assert.Equal(6m, Convert.ToDecimal(Get(Movement, mvIn)["BalanceEffect"]));
        Assert.Equal(2m, BalanceOf(item)); // 6 - 4, derived from the real movements only
    }

    [Fact]
    public void N10_Zero_And_Negative_Quantities_Are_Accepted_As_Entered()
    {
        var item = Item("صنف كميات مرنة");
        // spec §12.9: a zero quantity is a valid movement, saved exactly as entered
        var zero = Mv("وارد", item, 0);
        Assert.Equal(0m, Convert.ToDecimal(Get(Movement, zero)["BalanceEffect"]));

        // negative quantities are likewise preserved as entered (never sign-flipped);
        // the negative-balance guard still applies, so enable the setting to isolate the quantity policy
        SaveSettings(true);
        var negIn = Mv("وارد", item, -3, "2026-01-11");
        Assert.Equal(-3m, Convert.ToDecimal(Get(Movement, negIn)["Quantity"]));
        Assert.Equal(-3m, Convert.ToDecimal(Get(Movement, negIn)["BalanceEffect"]));
        var negOut = Mv("صادر", item, -2, "2026-01-12");
        Assert.Equal(2m, Convert.ToDecimal(Get(Movement, negOut)["BalanceEffect"])); // صادر of -2 = +2 effect, as entered

        Assert.ThrowsAny<HudHudException>(() => Save(Movement, new() { ["ItemID"] = item, ["Quantity"] = 5d, ["MovementDate"] = "2026-01-10" })); // type required
        Assert.ThrowsAny<HudHudException>(() => Save(Movement, new() { ["Type"] = "وارد", ["Quantity"] = 5d, ["MovementDate"] = "2026-01-10" })); // needs registered item or snapshot name
        Assert.Equal(3, Count(Movement));
    }


    // ================================================================== N11–N14 negative-balance policy (engine guard)
    [Fact]
    public void N11_Negative_Balance_Forbidden_By_Default_Allowed_By_Setting()
    {
        var item = Item("صنف سياسة السالب");
        Mv("وارد", item, 10, "2026-01-01");
        // no settings row yet: the policy default forbids negative balances and the guard blocks the save
        var ex = Assert.ThrowsAny<HudHudException>(() => Mv("صادر", item, 20, "2026-01-02"));
        Assert.Contains("سالب", ex.Message);
        Assert.Equal(10m, BalanceOf(item)); // nothing was written

        // enabling the setting is a real switch: the same outbound now succeeds
        SaveSettings(true);
        Mv("صادر", item, 20, "2026-01-02");
        Assert.Equal(-10m, BalanceOf(item));

        // disabling it again blocks further overdrafts
        SaveSettings(false);
        Assert.ThrowsAny<HudHudException>(() => Mv("صادر", item, 1, "2026-01-04"));
        Assert.Equal(-10m, BalanceOf(item));
    }

    [Fact]
    public void N12_Backdated_Outbound_Blocked_When_Running_Balance_Would_Dip_Below_Zero()
    {
        var item = Item("صنف الرصيد التاريخي");
        Mv("وارد", item, 10, "2026-01-10");
        Mv("صادر", item, 8, "2026-01-12");
        // a backdated outbound on 2026-01-05 would make the running balance -5 at that point, even though
        // the final balance would stay positive — the guard refuses it with the actual numbers
        Assert.ThrowsAny<HudHudException>(() => Mv("صادر", item, 5, "2026-01-05"));
        Assert.Equal(2m, BalanceOf(item));
        // the same outbound becomes valid once an earlier inbound covers it
        Mv("وارد", item, 5, "2026-01-05");
        Mv("صادر", item, 5, "2026-01-05");
        Assert.Equal(2m, BalanceOf(item));
    }

    [Fact]
    public void N13_Deleting_Founding_Inbound_Blocked_And_Type_Flip_To_Outbound_Blocked()
    {
        var item = Item("صنف حماية التاريخ");
        var inflow = Mv("وارد", item, 100, "2026-01-01");
        Mv("صادر", item, 90, "2026-01-02");
        // deleting the inbound would leave a -90 running balance: the guard blocks the delete
        Assert.ThrowsAny<HudHudException>(() => _sys.Records.Delete(_admin, T(Movement), inflow, "محاولة حذف وارد مؤسس"));
        Assert.Equal(10m, BalanceOf(item));

        var item2 = Item("صنف قلب النوع");
        var only = Mv("وارد", item2, 10, "2026-01-01");
        // flipping the only inbound to outbound: running balance would be -5 -> blocked
        Assert.ThrowsAny<HudHudException>(() => Save(Movement, MvValues("صادر", item2, 5, "2026-01-01"), id: only));
        Assert.Equal(10m, BalanceOf(item2));
        Assert.Equal("وارد", Values.Text(Get(Movement, only)["Type"]));
    }

    [Fact]
    public void N14_Unregistered_Movement_Keeps_Its_Snapshot_Registered_Movement_Is_Stamped()
    {
        var free = Save(Movement, new()
        {
            ["Type"] = "وارد", ["MovementDate"] = "2026-01-10", ["Quantity"] = 15d,
            ["ItemCodeSnapshot"] = "FREE-1", ["ItemNameSnapshot"] = "صنف حر غير مسجل",
            ["ItemTypeSnapshot"] = "منتج", ["UnitSnapshot"] = "قطعة", ["Supplier"] = "مورد محلي"
        });
        var freeRow = Get(Movement, free);
        Assert.Equal("صنف حر غير مسجل", Values.Text(freeRow["ItemNameSnapshot"]));
        Assert.Equal("FREE-1", Values.Text(freeRow["ItemCodeSnapshot"]));
        Assert.Equal(15m, Convert.ToDecimal(freeRow["BalanceEffect"]));
        Assert.Equal(0, Count(Items)); // no item was created implicitly

        var item = Item("صنف مسجل للختم");
        var mv = Mv("وارد", item, 3);
        var row = Get(Movement, mv);
        Assert.Equal("صنف مسجل للختم", Values.Text(row["ItemNameSnapshot"]));  // guard stamped from the item
        Assert.Equal(CodeOf(item), Values.Text(row["ItemCodeSnapshot"]));
        Assert.Equal("قطعة", Values.Text(row["UnitSnapshot"]));
    }

    // ================================================================== N15–N20 items, reports, search, settings, audit, roles
    [Fact]
    public void N15_Item_With_Movements_Cannot_Be_Deleted_Unique_Code_And_Auto_Codes()
    {
        var linked = Item("صنف مرتبط بحركات");
        Mv("وارد", linked, 5);
        // FK Restrict + platform delete checks: deleting a referenced item is refused (history stays intact)
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T(Items), linked, "حذف صنف مرتبط"));
        Assert.Equal(1, Count(Items));

        var free = Item("صنف بلا حركات");
        _sys.Records.Delete(_admin, T(Items), free, "حذف صنف بلا حركات");
        Assert.Equal(1, Count(Items));

        // codes are system-generated: an explicit value supplied on create is replaced by the sequence
        // (the record engine ignores AutoNumber input), and generated codes stay unique
        var explicitId = Save(Items, new() { ["Code"] = "DUP-1", ["Name"] = "صنف أول", ["Unit"] = "قطعة" });
        var generated = CodeOf(explicitId);
        Assert.False(string.IsNullOrWhiteSpace(generated));
        Assert.NotEqual("DUP-1", generated);

        // similar names are allowed; auto codes are generated and distinct
        var c1 = CodeOf(Item("اسم مشابه"));
        var c2 = CodeOf(Item("اسم مشابه"));
        Assert.False(string.IsNullOrWhiteSpace(c1));
        Assert.NotEqual(c1, c2);
    }

    [Fact]
    public void N16_Movement_Numbers_Are_Auto_Generated_And_Unique()
    {
        var item = Item("صنف أرقام الحركات");
        var a = Mv("وارد", item, 5, "2026-01-01");
        var b = Mv("وارد", item, 5, "2026-01-02");
        var na = Values.Text(Get(Movement, a)["MovementNumber"]);
        var nb = Values.Text(Get(Movement, b)["MovementNumber"]);
        Assert.False(string.IsNullOrWhiteSpace(na));
        Assert.NotEqual(na, nb);
    }

    [Fact]
    public void N17_Reports_Render_To_Pdf_Xlsx_Csv_And_Balance_Report_Aggregates()
    {
        var item = Item("صنف تقارير المخزون");
        Mv("وارد", item, 100, "2026-01-01"); Mv("وارد", item, 50, "2026-01-02"); Mv("وارد", item, 30, "2026-01-03");
        Mv("صادر", item, 20, "2026-01-04"); Mv("صادر", item, 40, "2026-01-05");

        var stock = _sys.Context.Design.Reports.Single(r => r.Name == "RptCurrentStock");
        var stockData = ReportDataBuilder.Build(_sys, _admin, stock);
        var group = Assert.Single(stockData.Groups);
        Assert.Contains(group.Totals, t => t is not null && t.Contains("120")); // 180 - 60 aggregated per item (Totals is string?[] by design: null = no total for that column)

        var dir = Path.Combine(_env.Root, "rep"); Directory.CreateDirectory(dir);
        foreach (var name in new[] { "RptInboundPeriod", "RptOutboundPeriod", "RptHistoricalBalance", "RptItemCard" })
        {
            var rep = _sys.Context.Design.Reports.Single(r => r.Name == name);
            var data = ReportDataBuilder.Build(_sys, _admin, rep);
            Assert.True(data.RowCount >= 0, name);
            var pdf = PdfRenderer.Render(data);
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
            var xlsx = Path.Combine(dir, name + ".xlsx");
            XlsxRenderer.Render(data, xlsx);
            Assert.True(new FileInfo(xlsx).Length > 0);
            var csv = Path.Combine(dir, name + ".csv");
            CsvRenderer.Render(data, csv);
            Assert.Contains("صنف تقارير", File.ReadAllText(csv)); // Arabic content present via snapshots
        }
    }

    [Fact]
    public void N18_Unified_Search_Finds_Items_And_Movements()
    {
        var item = Item("صنف بحث موحد خاص");
        Mv("وارد", item, 5, "2026-01-10", extra: new() { ["Supplier"] = "مورد البحث الخاص", ["DocumentNumber"] = "DOC-77" });
        var hits = _sys.Search.Global(_admin, "صنف بحث موحد خاص");
        Assert.Contains(hits, h => h.TableId == T(Items).Id && h.RecordId == item);
        var mvHits = _sys.Search.Global(_admin, "مورد البحث الخاص");
        Assert.Contains(mvHits, h => h.TableId == T(Movement).Id);
        var docHits = _sys.Search.Global(_admin, "DOC-77");
        Assert.Contains(docHits, h => h.TableId == T(Movement).Id);
    }

    [Fact]
    public void N19_Settings_Backup_Restore_Wiring_And_Design_Version_Backup()
    {
        var settings = _sys.Context.Design.Screens.Single(s => s.Name == "InventorySettingsScreen");
        var clicks = settings.AllComponents().SelectMany(c => c.Events.Values).SelectMany(v => v).ToList();
        Assert.Contains(clicks, b => b.Type == ActionType.Backup);
        Assert.Contains(clicks, b => b.Type == ActionType.RestoreBackup);

        // the settings row carries the real negative-balance policy, default off (forbidden)
        var id = SaveSettings(false);
        var row = Get(Settings, id);
        Assert.False(Convert.ToBoolean(row["AllowNegativeStock"]));
        Assert.Equal(1, Count(Settings));

        Item("صنف نسخ احتياطي");
        var v = _sys.Versions.Create(_admin, "نسخة قبل التعديل", "اختبار نسخ احتياطي");
        Assert.NotNull(v);
        Assert.NotNull(_sys.Versions.PreviewRestore(v.Id));
    }

    [Fact]
    public void N20_Movement_Operations_Are_Audited()
    {
        var item = Item("صنف تدقيق العمليات");
        var mv = Mv("وارد", item, 6);
        var entries = _sys.Audit.Query(new AuditFilter { TableId = T(Movement).Id, RecordId = mv }, _admin);
        Assert.NotEmpty(entries);
        Assert.Contains(entries, e => e.Operation.Contains("حفظ") || e.Result == "نجاح");
        Assert.True(_sys.Audit.VerifyChain().Intact);
    }

    [Fact]
    public void N21_Roles_Enforce_Permissions_Read_Only_Cannot_Edit_Admin_Has_Backup()
    {
        var adminRole = _sys.Users.FindRole("مدير النظام")!;
        Assert.True((adminRole.Permissions.System & SystemPermission.Backup) != 0);
        // Restore is platform-reserved (UserSession.PlatformReserved): system roles can never hold it, by design.
        Assert.True((adminRole.Permissions.System & SystemPermission.Restore) == 0);

        var role = _sys.Users.FindRole("قراءة فقط")!;
        var name = "ro" + Math.Abs("قراءة فقط".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = name, DisplayName = "قارئ", RoleIds = [role.Id] }, "User@12345");
        var reader = _sys.Login(name, "User@12345");
        var item = Item("صنف صلاحيات");
        var q = _sys.Context.Design.Queries.Single(x => x.Name == "رصيد الصنف");
        Assert.NotNull(_sys.Queries.Run(reader, q)); // read-only may run the balance query
        Assert.ThrowsAny<HudHudException>(() => Mv("وارد", item, 5, s: reader));
        Assert.ThrowsAny<HudHudException>(() => Save(Items, new() { ["Name"] = "x", ["Unit"] = "قطعة" }, reader));

        var keeper = _sys.Users.FindRole("أمين المخزن")!;
        var kname = "kp" + Math.Abs("أمين المخزن".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = kname, DisplayName = "أمين", RoleIds = [keeper.Id] }, "User@12345");
        var ks = _sys.Login(kname, "User@12345");
        Assert.True(Mv("وارد", item, 3, s: ks) > 0);
    }

    [Fact]
    public async Task N22_StockStatus_Operation_Classifies_All_Five_States()
    {
        var op = _sys.Context.Design.ComplexOperations.Single(o => o.Name == "حالة المخزون");
        Assert.Equal(OperationStatus.Published, op.Status);

        async Task<string> Status(decimal balance, decimal min, decimal reorder)
        {
            var json = $"{{\"Balance\":{balance.ToString(CultureInfo.InvariantCulture)},\"MinStock\":{min.ToString(CultureInfo.InvariantCulture)},\"ReorderPoint\":{reorder.ToString(CultureInfo.InvariantCulture)}}}";
            var args = ComplexOperationsEngine.ParseInputs(json);
            var result = await _sys.Operations.RunAsync(_admin, op.OperationId, args);
            return Values.Text(result.Outputs["Result"]);
        }

        Assert.Equal("رصيد سالب", await Status(-5m, 10m, 20m));
        Assert.Equal("رصيد صفري", await Status(0m, 10m, 20m));
        Assert.Equal("وصل إلى حد إعادة الطلب", await Status(15m, 10m, 20m));
        Assert.Equal("منخفض", await Status(7m, 10m, 20m));
        Assert.Equal("متوفر", await Status(50m, 10m, 20m));
    }

    // ================================================================== N23–N24 isolation & persistence
    [Fact]
    public void N23_Second_System_Is_Data_Isolated_With_Own_Database()
    {
        var (_, sys2, admin2) = _env.NewSystem("مخزن ثان مستقل", NewWarehouseTemplate.Id);
        try
        {
            var item = Item("صنف معزول");
            Mv("وارد", item, 5);
            Assert.Equal(1, Count(Items));
            Assert.Equal(1, Count(Movement));
            Assert.NotEqual(_sys.Context.Paths.Database, sys2.Context.Paths.Database);
            Assert.Equal(0, sys2.Records.Count(admin2, sys2.Context.Design.Table(Items)!));
            Assert.Equal(0, sys2.Records.Count(admin2, sys2.Context.Design.Table(Movement)!));
        }
        finally { _env.Close(sys2); }
    }

    [Fact]
    public void N24_Data_Persists_Across_System_Reopen()
    {
        var item = Item("صنف بقاء البيانات");
        Mv("وارد", item, 12);
        var balance = BalanceOf(item);
        var sysId = _sys.Context.Info.SystemId;
        _env.Close(_sys);
        var (sys2, admin2) = _env.Open(sysId);
        try
        {
            Assert.Equal(1, sys2.Records.Count(admin2, sys2.Context.Design.Table(Items)!));
            Assert.Equal(1, sys2.Records.Count(admin2, sys2.Context.Design.Table(Movement)!));
            var q = sys2.Context.Design.Queries.Single(x => x.Name == "رصيد الصنف");
            var row = Assert.Single(sys2.Queries.Run(admin2, q).Rows, r => Values.Text(r[0]) == CodeOf2(sys2, item));
            Assert.Equal(balance, Convert.ToDecimal(row[4] ?? 0m)); // derived balance recomputed after restart
        }
        finally { _env.Close(sys2); }
    }

    [Fact]
    public void N25_Alert_Queries_Classify_Items_And_Stock_Statement_Shows_Status()
    {
        var low = Item("صنف منخفض التنبيه", min: 10, reorder: 20);
        Mv("وارد", low, 5, "2026-01-01");                       // balance 5  -> low (0 < 5 <= min)
        var reo = Item("صنف إعادة الطلب التنبيه", min: 10, reorder: 20);
        Mv("وارد", reo, 15, "2026-01-01");                      // balance 15 -> reorder (min < 15 <= reorder)
        var zero = Item("صنف صفري التنبيه", min: 10, reorder: 20);
        Mv("وارد", zero, 5, "2026-01-01"); Mv("صادر", zero, 5, "2026-01-02"); // balance 0 -> zero
        var ok = Item("صنف متوفر التنبيه", min: 10, reorder: 20);
        Mv("وارد", ok, 50, "2026-01-01");                       // balance 50 -> available

        HashSet<string> Codes(string query)
        {
            var q = _sys.Context.Design.Queries.Single(x => x.Name == query);
            return _sys.Queries.Run(_admin, q).Rows.Select(r => Values.Text(r[0])).ToHashSet(StringComparer.Ordinal);
        }
        Assert.Contains(CodeOf(low), Codes("أصناف منخفضة المخزون"));
        Assert.Contains(CodeOf(reo), Codes("أصناف وصلت إلى حد إعادة الطلب"));
        Assert.Contains(CodeOf(zero), Codes("أصناف ذات رصيد صفري"));
        Assert.DoesNotContain(CodeOf(ok), Codes("أصناف منخفضة المخزون"));
        Assert.DoesNotContain(CodeOf(low), Codes("أصناف وصلت إلى حد إعادة الطلب"));

        // while negative balances are forbidden the negative list stays empty
        Assert.Empty(Codes("أصناف ذات رصيد سالب"));
        SaveSettings(true);
        var neg = Item("صنف سالب التنبيه", min: 10, reorder: 20);
        Mv("صادر", neg, 4, "2026-01-03");                       // balance -4 -> negative
        Assert.Contains(CodeOf(neg), Codes("أصناف ذات رصيد سالب"));

        // stock statement: per-item totals + derived balance + operation status column
        var st = _sys.Context.Design.Queries.Single(x => x.Name == "كشف المخزون");
        var byCode = _sys.Queries.Run(_admin, st).Rows.ToDictionary(r => Values.Text(r[0]), r => r);
        // every registered item is listed, even one-directional ones (balance 50, in only)
        Assert.Equal(50m, Convert.ToDecimal(byCode[CodeOf(ok)][6] ?? 0m));   // الكمية المتبقية
        Assert.Equal("متوفر", Values.Text(byCode[CodeOf(ok)][8]));
        Assert.Equal("منخفض", Values.Text(byCode[CodeOf(low)][8]));
        Assert.Equal("وصل إلى حد إعادة الطلب", Values.Text(byCode[CodeOf(reo)][8]));
        Assert.Equal("رصيد صفري", Values.Text(byCode[CodeOf(zero)][8]));
        Assert.Equal("رصيد سالب", Values.Text(byCode[CodeOf(neg)][8]));

        // per-direction totals stay available through their dedicated queries (zero item moved both ways)
        var inQ = _sys.Context.Design.Queries.Single(x => x.Name == "إجمالي الوارد للصنف");
        var inRow = _sys.Queries.Run(_admin, inQ).Rows.Single(r => Values.Text(r[0]) == CodeOf(zero));
        Assert.Equal(5m, Convert.ToDecimal(inRow[2] ?? 0m));
        var outQ = _sys.Context.Design.Queries.Single(x => x.Name == "إجمالي الصادر للصنف");
        var outRow = _sys.Queries.Run(_admin, outQ).Rows.Single(r => Values.Text(r[0]) == CodeOf(zero));
        Assert.Equal(5m, Convert.ToDecimal(outRow[2] ?? 0m));

        // an item with no movements at all still appears (SUM is NULL -> classified zero via COALESCE)
        var idle = Item("صنف لم يتحرك", min: 10, reorder: 20);
        var byCode2 = _sys.Queries.Run(_admin, st).Rows.ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal("رصيد صفري", Values.Text(byCode2[CodeOf(idle)][8]));
        Assert.Contains(CodeOf(idle), Codes("أصناف ذات رصيد صفري"));

        // dashboard alert grids + stock statement grid are wired to the queries
        var home = _sys.Context.Design.Screens.Single(s => s.Name == "NewWarehouseHome");
        var qids = home.AllComponents().SelectMany(c => c.Props.Values).ToList();
        foreach (var n in new[] { "أصناف منخفضة المخزون", "أصناف وصلت إلى حد إعادة الطلب", "أصناف ذات رصيد صفري", "أصناف ذات رصيد سالب" })
            Assert.Contains(_sys.Context.Design.Queries.Single(q => q.Name == n).Id, qids);
        var stock = _sys.Context.Design.Screens.Single(s => s.Name == "StockScreen");
        Assert.Contains(stock.AllComponents(), c => c.Props.TryGetValue(PropKeys.QueryId, out var v) && v == st.Id);
        Assert.NotNull(stock.FindComponent("gridItems")); // item-card grid kept (double-click opens the item ledger)

        // a read-only role can run the operation-bound queries (operation keys granted to every role)
        var role = _sys.Users.FindRole("قراءة فقط")!;
        var name = "ro" + Math.Abs("قراءة فقط".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = name, DisplayName = "قارئ", RoleIds = [role.Id] }, "User@12345");
        var reader = _sys.Login(name, "User@12345");
        Assert.NotNull(_sys.Queries.Run(reader, st));
        Assert.NotNull(_sys.Queries.Run(reader, _sys.Context.Design.Queries.Single(q => q.Name == "أصناف منخفضة المخزون")));
    }

    [Fact]
    public void PackageExport_WhenRequested_Writes_Hh360File()
    {
        var dest = Environment.GetEnvironmentVariable("HH360_PACKAGE_OUT");
        if (string.IsNullOrWhiteSpace(dest)) return; // local runs: the round-trip is covered by N05/N06
        var (path, sha) = NewWarehousePackageBuilder.Build(dest);
        Assert.True(File.Exists(path));
        Assert.Equal(64, sha.Length);
        Assert.True(new FileInfo(path).Length > 0);
    }


    private static string CodeOf2(SystemServices sys, long item) =>
        Values.Text(sys.Context.Repository.Get(sys.Context.Design.Table(Items)!, item)!["Code"]);
}
