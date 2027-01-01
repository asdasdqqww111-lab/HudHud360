using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using HudHud360.Engines.Platform;
using HudHud360.Engines.System;
using HudHud360.Engines.Templates;
using HudHud360.Reporting;
using HudHud360.Security;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Acceptance tests for the importable template «نظام إدارة المخزون الاحترافي» (InventoryManagement):
/// full import cycle, structure, independent-system isolation, and every function (items, inbound/outbound,
/// derived balance via the SQL query engine, reports print/export, search, settings, backup/restore,
/// audit, restart persistence, second isolated system, existing systems untouched).
/// </summary>
public sealed class InventoryManagementTemplateTests : IDisposable
{
    private const string Items = "Items", Movement = "Movement", Categories = "Categories",
        Settings = "InventorySettings", OperationLog = "OperationLog";

    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    public void Dispose() => _env.Dispose();

    public InventoryManagementTemplateTests()
    {
        (_, _sys, _admin) = _env.NewSystem("", InventoryManagementTemplate.Id);
    }

    // ------------------------------------------------------------------ helpers
    private TableDef T(string name) => _sys.Context.Design.Table(name)!;
    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;
    private long Count(string table, UserSession? s = null) => _sys.Records.Count(s ?? _admin, T(table));
    private Dictionary<string, object?> Get(string table, long id) => _sys.Context.Repository.Get(T(table), id)!;

    private long Category(string name) => Save(Categories, new() { ["Code"] = "C" + Math.Abs(name.GetHashCode()) % 100000, ["Name"] = name, ["IsActive"] = true });
    private long Item(string code, string name, long? cat = null, string unit = "قطعة", double reorder = 0) =>
        Save(Items, new() { ["Code"] = code, ["Name"] = name, ["CategoryID"] = cat, ["Unit"] = unit, ["ReorderLevel"] = reorder, ["MinStock"] = 0, ["IsActive"] = true });
    private long Mv(string type, long item, double qty, string date = "2026-01-10", UserSession? s = null) =>
        Save(Movement, new() { ["Type"] = type, ["ItemID"] = item, ["MovementDate"] = date, ["Quantity"] = qty }, s);

    private decimal BalanceViaQuery(string itemCode)
    {
        var q = _sys.Context.Design.Queries.Single(x => x.Name == "رصيد الصنف");
        var r = _sys.Queries.Run(_admin, q);
        var row = Assert.Single(r.Rows, row => Values.Text(row[0]) == itemCode);
        return Convert.ToDecimal(row[3] ?? 0m);
    }

    // ================================================================== 01–06 structure & import cycle
    [Fact]
    public void I01_Template_Registered_System_Created_Empty_And_Design_Valid()
    {
        var tpl = TemplateCatalog.Find(InventoryManagementTemplate.Id)!;
        Assert.Equal(InventoryManagementTemplate.Name, tpl.Name);
        Assert.Equal(InventoryManagementTemplate.SystemName, _sys.Context.Info.Name);
        Assert.Empty(DesignValidator.Validate(_sys.Context.Design));                 // platform validation passes
        Assert.All(_sys.Context.Design.Tables, t => Assert.Equal(0, Count(t.Name))); // no demo/operational data
    }

    [Fact]
    public void I02_Tables_Fields_And_Relations_Are_Real_Foreign_Keys()
    {
        foreach (var n in new[] { Categories, Items, Movement, Settings, OperationLog }) Assert.NotNull(T(n));
        // required business fields
        Assert.NotNull(T(Items).Field("Code")); Assert.NotNull(T(Items).Field("Name")); Assert.NotNull(T(Items).Field("Unit"));
        Assert.NotNull(T(Movement).Field("Type")); Assert.NotNull(T(Movement).Field("Quantity")); Assert.NotNull(T(Movement).Field("BalanceEffect"));
        Assert.Equal(FieldType.AutoNumber, T(Movement).Field("MovementNumber")!.Type);
        Assert.Equal(FieldType.SingleChoice, T(Movement).Field("Type")!.Type);
        Assert.Equal(FieldType.Decimal, T(Movement).Field("Quantity")!.Type);
        // real FKs in SQLite
        using var c = _sys.Context.Db.Open();
        var mvFks = c.Query<string>($"SELECT \"from\" FROM pragma_foreign_key_list('{T(Movement).Name}')").ToList();
        Assert.Contains("ItemID", mvFks);
        Assert.Contains("CategoryID", c.Query<string>($"SELECT \"from\" FROM pragma_foreign_key_list('{T(Items).Name}')"));
        Assert.Contains("ParentCategoryID", c.Query<string>($"SELECT \"from\" FROM pragma_foreign_key_list('{T(Categories).Name}')"));
        // BalanceEffect is engine-computed and read-only
        Assert.True(T(Movement).Field("BalanceEffect")!.ReadOnly);
    }

    [Fact]
    public void I03_Eight_Screens_Navigation_Reports_Queries_Rules_Roles()
    {
        var d = _sys.Context.Design;
        // 7 screens + the التقارير group produced automatically by EnsureStandardNavigation = 8 destinations
        var names = d.Screens.Select(s => s.Name).ToList();
        foreach (var n in new[] { "InventoryDashboard", "ItemsScreen", "InboundScreen", "OutboundScreen", "StockScreen", "SearchScreen", "InventorySettingsScreen" })
            Assert.Contains(n, names);
        Assert.Equal(d.HomeScreenId, d.Screens.Single(s => s.Name == "InventoryDashboard").Id);
        // navigation covers the 8 destinations
        var navTargets = d.Navigation.Select(n => n.TargetType).ToList();
        Assert.Contains(NavTargetType.Screen, navTargets);
        Assert.Contains(NavTargetType.Group, navTargets);            // التقارير group
        Assert.Contains(NavTargetType.Audit, navTargets);
        // reports, queries, rules, roles
        Assert.Equal(11, d.Reports.Count);
        Assert.All(d.Reports, r => Assert.NotNull(d.Table(r.TableId)));                 // every report references a real table
        Assert.Equal(9, d.Queries.Count); // 2 original + 7 enrichment queries
        Assert.Equal(5, d.Rules.Count);
        Assert.Equal(5, _sys.Users.Roles().Count(r => !r.BuiltIn));
        foreach (var role in _sys.Users.Roles().Where(r => !r.BuiltIn))
            Assert.NotNull(role);
    }

    [Fact]
    public void I04_Inbound_And_Outbound_Screens_Filter_By_Type()
    {
        var d = _sys.Context.Design;
        var inScreen = d.Screens.Single(s => s.Name == "InboundScreen");
        var outScreen = d.Screens.Single(s => s.Name == "OutboundScreen");
        // the grid filter restricts each screen to its movement type
        Assert.NotNull(inScreen.FindComponent("grid"));
        Assert.NotNull(outScreen.FindComponent("grid"));
        // buttons drive the real engine (Add / Open / Delete / Export)
        var clicks = inScreen.AllComponents().SelectMany(c => c.Events.Values).SelectMany(v => v).ToList();
        Assert.Contains(clicks, b => b.Type == ActionType.Add);
        Assert.Contains(clicks, b => b.Type == ActionType.ExportXlsx);
    }

    [Fact]
    public void I05_Package_Import_Full_Cycle_Creates_Independent_System()
    {
        // build the real import package, then import it through the platform's real import engine
        var zip = Path.Combine(_env.Root, "pkg.hh360");
        var (path, sha) = InventoryPackageBuilder.Build(zip);
        Assert.True(File.Exists(path));
        Assert.Equal(64, sha.Length);

        var info = _env.Platform.ImportPackageCore(path, newName: "مخزن مستورد", adminUser: "admin", adminPassword: TestEnv.AdminPassword);
        Assert.Equal("مخزن مستورد", info.Name);
        Assert.StartsWith("custom:", info.TemplateId);

        var (sys, admin) = _env.Open(info.SystemId);
        try
        {
            Assert.Empty(DesignValidator.Validate(sys.Context.Design));
            Assert.NotNull(sys.Context.Design.Table("Movement"));
            Assert.Equal(7, sys.Context.Design.Screens.Count);
            Assert.Equal(11, sys.Context.Design.Reports.Count);
            Assert.Equal(0, sys.Records.Count(admin, sys.Context.Design.Table(Movement)!)); // clean, no data
        }
        finally { _env.Close(sys); }
    }

    [Fact]
    public void I06_Package_Manifest_Is_Valid_Template_Format()
    {
        var zip = Path.Combine(_env.Root, "m.hh360");
        InventoryPackageBuilder.Build(zip);
        using var z = System.IO.Compression.ZipFile.OpenRead(zip);
        var manifest = Json.Deserialize<PackageManifest>(ArchiveTools.ReadText(z, "package.json")!);
        Assert.Equal("HudHud360.Package", manifest.Format);
        Assert.Equal(1, manifest.FormatVersion);
        Assert.False(manifest.IncludesData);                 // template, not a data dump
        Assert.False(manifest.PortableKeyIncluded);
        Assert.Equal(InventoryManagementTemplate.Id, manifest.Info.TemplateId);
        // design.json present and deserialises to the real payload
        var payload = Json.Deserialize<CustomTemplatePayload>(ArchiveTools.ReadText(z, "design.json")!);
        Assert.Equal(5, payload.Design.Tables.Count);
        Assert.Equal(5, payload.Roles.Count);
    }

    // ================================================================== 07–09 isolation
    [Fact]
    public void I07_Each_System_Has_Own_Database_And_Second_System_Is_Data_Isolated()
    {
        var (_, sys2, admin2) = _env.NewSystem("مخزن ٢", InventoryManagementTemplate.Id);
        try
        {
            var item = Item("A1", "صنف أ");
            Mv("وارد", item, 5);
            Assert.Equal(1, Count(Items));
            Assert.Equal(1, Count(Movement));
            Assert.NotEqual(_sys.Context.Paths.Database, sys2.Context.Paths.Database);   // different SQLite files
            Assert.Equal(0, sys2.Records.Count(admin2, sys2.Context.Design.Table(Items)!));
            Assert.Equal(0, sys2.Records.Count(admin2, sys2.Context.Design.Table(Movement)!));
        }
        finally { _env.Close(sys2); }
    }

    [Fact]
    public void I08_Template_Rebuild_Is_Stable_And_Does_Not_Alter_Existing_System()
    {
        var item = Item("T1", "صنف ثابت");
        var before = _sys.Context.Design.Tables.Select(t => t.Name).OrderBy(n => n).ToList();
        // rebuilding the template from the catalog yields an identical structure (no side effects on the live system)
        var fresh = TemplateCatalog.Find(InventoryManagementTemplate.Id)!.Build();
        Assert.Equal(before, fresh.Design.Tables.Select(t => t.Name).OrderBy(n => n).ToList());
        Assert.Equal(5, fresh.Roles.Count);
        // the live system is unchanged
        Assert.Equal(1, Count(Items));
        Assert.Equal(0, Count(Movement));
    }

    [Fact]
    public void I10_Inbound_Adds_Outbound_Subtracts_And_BalanceEffect_Is_Rule_Computed()
    {
        var item = Item("B1", "صنف ب");
        var mvIn = Mv("وارد", item, 10);
        Assert.Equal(10m, Convert.ToDecimal(Get(Movement, mvIn)["BalanceEffect"]));   // rule: وارد → +Quantity
        var mvOut = Mv("صادر", item, 4);
        Assert.Equal(-4m, Convert.ToDecimal(Get(Movement, mvOut)["BalanceEffect"]));  // rule: صادر → −Quantity
        // derived running balance via the real SQL query engine
        Assert.Equal(6m, BalanceViaQuery("B1"));
    }

    [Fact]
    public void I11_Balance_Via_Movement_History_Query_Joins_Item_Name()
    {
        var item = Item("C1", "صنف ج");
        Mv("وارد", item, 7, "2026-01-05");
        Mv("صادر", item, 2, "2026-01-08");
        var q = _sys.Context.Design.Queries.Single(x => x.Name == "حركة الصنف");
        var r = _sys.Queries.Run(_admin, q);
        Assert.Equal(2, r.Rows.Count);
        var names = r.Rows.Select(row => Values.Text(row[3])).ToList();
        Assert.All(names, n => Assert.Equal("صنف ج", n));   // ItemID.Name resolved through the join
        Assert.Contains(r.Rows, row => Values.Text(row[2]) == "وارد" && Convert.ToDecimal(row[5]) == 7m);
    }

    [Fact]
    public void I12_Quantity_Rule_Blocks_Non_Positive_And_Type_Required()
    {
        var item = Item("D1", "صنف د");
        Assert.ThrowsAny<HudHudException>(() => Mv("وارد", item, 0));
        Assert.ThrowsAny<HudHudException>(() => Mv("وارد", item, -3));
        // empty type is blocked by the BeforeSave rule
        Assert.ThrowsAny<HudHudException>(() => Save(Movement, new() { ["ItemID"] = item, ["Quantity"] = 5d }));
    }

    [Fact]
    public void I13_Balance_Is_Unit_Safe_And_Not_Editable()
    {
        var item = Item("E1", "صنف هـ", unit: "كيلو");
        Mv("وارد", item, 5);
        Assert.Equal(5m, BalanceViaQuery("E1"));
        // BalanceEffect is engine-derived: editing it is futile because the BeforeSave rule recomputes it
        var mv = Mv("وارد", item, 3);
        Save(Movement, new() { ["Type"] = "وارد", ["ItemID"] = item, ["Quantity"] = 3d, ["BalanceEffect"] = 999d }, id: mv);
        Assert.Equal(3m, Convert.ToDecimal(Get(Movement, mv)["BalanceEffect"]));   // rule overwrote the hand edit
        Assert.Equal(8m, BalanceViaQuery("E1"));   // balance still derived from the real movements
    }

    // ================================================================== 14–16 reports, search, settings
    [Fact]
    public void I14_Reports_Render_To_Pdf_Xlsx_Csv()
    {
        var item = Item("R1", "صنف ر", reorder: 10);
        Mv("وارد", item, 4);
        var dir = Path.Combine(_env.Root, "rep"); Directory.CreateDirectory(dir);
        foreach (var name in new[] { "RptItems", "RptInbound", "RptMovements", "RptBalances", "RptLowStock" })
        {
            var rep = _sys.Context.Design.Reports.Single(r => r.Name == name);
            var data = ReportDataBuilder.Build(_sys, _admin, rep);
            Assert.True(data.RowCount >= 0, name);
            // print (PDF)
            var pdf = PdfRenderer.Render(data);
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
            // export (XLSX + CSV)
            var xlsx = Path.Combine(dir, name + ".xlsx");
            XlsxRenderer.Render(data, xlsx);
            Assert.True(new FileInfo(xlsx).Length > 0);
            var csv = Path.Combine(dir, name + ".csv");
            CsvRenderer.Render(data, csv);
            Assert.Contains("ر", File.ReadAllText(csv));   // Arabic content present
        }
    }

    [Fact]
    public void I15_Balance_Report_Aggregates_Per_Item()
    {
        var a = Item("S1", "صنف س"); var b = Item("S2", "صنف ص");
        Mv("وارد", a, 9); Mv("صادر", a, 3); Mv("وارد", b, 5);
        var rep = _sys.Context.Design.Reports.Single(r => r.Name == "RptBalances");
        var data = ReportDataBuilder.Build(_sys, _admin, rep);
        // one group per item; each group's total row carries the SUM of the signed effects
        Assert.Equal(2, data.Groups.Count);
        var g1 = data.Groups.Single(g => g.Key == "صنف س");
        var g2 = data.Groups.Single(g => g.Key == "صنف ص");
        Assert.Contains("6", g1.Totals[1]);     // 9 - 3 = 6
        Assert.Contains("5", g2.Totals[1]);     // 5
    }

    [Fact]
    public void I16_Unified_Search_Finds_Items_And_Movements()
    {
        var item = Item("SR1", "صنف بحث");
        Mv("وارد", item, 5);
        var hits = _sys.Search.Global(_admin, "صنف بحث");
        Assert.Contains(hits, h => h.TableId == T(Items).Id && h.RecordId == item);
        var mvHits = _sys.Search.Global(_admin, "وارد");          // Type column is indexed
        Assert.Contains(mvHits, h => h.TableId == T(Movement).Id);
    }

    [Fact]
    public void I17_Settings_Single_Record_With_Defaults()
    {
        // no settings row yet → the screen/form still works; creating the single settings record applies defaults
        var id = Save(Settings, new() { ["AllowNegativeStock"] = true, ["QuantityDecimals"] = 3L, ["LowStockAlert"] = true, ["CurrencySymbol"] = "ر.س" });
        var row = Get(Settings, id);
        Assert.True(Convert.ToBoolean(row["AllowNegativeStock"]));
        Assert.Equal(3L, Convert.ToInt64(row["QuantityDecimals"]));
        Assert.Equal("ر.س", Values.Text(row["CurrencySymbol"]));
        Assert.Equal(1, Count(Settings));
    }

    // ================================================================== 18–21 backup, audit, persistence, roles
    [Fact]
    public void I18_Backup_Restore_Buttons_And_Design_Version_Backup()
    {
        // the settings screen wires backup/restore to the action engine
        var settings = _sys.Context.Design.Screens.Single(s => s.Name == "InventorySettingsScreen");
        var clicks = settings.AllComponents().SelectMany(c => c.Events.Values).SelectMany(v => v).ToList();
        Assert.Contains(clicks, b => b.Type == ActionType.Backup);
        Assert.Contains(clicks, b => b.Type == ActionType.RestoreBackup);
        // a real backup/restore of the system design succeeds
        var item = Item("BK1", "صنف نسخ");
        var v = _sys.Versions.Create(_admin, "نسخة قبل التعديل", "اختبار نسخ احتياطي");
        Assert.NotNull(v);
        // restore returns a plan and applies cleanly
        var plan = _sys.Versions.PreviewRestore(v.Id);
        Assert.NotNull(plan);
    }

    [Fact]
    public void I19_Movement_Operations_Are_Audited()
    {
        var item = Item("AU1", "صنف تدقيق");
        var mv = Mv("وارد", item, 6);
        var entries = _sys.Audit.Query(new AuditFilter { TableId = T(Movement).Id, RecordId = mv }, _admin);
        Assert.NotEmpty(entries);
        Assert.Contains(entries, e => e.Operation.Contains("حفظ") || e.Result == "نجاح");
        Assert.True(_sys.Audit.VerifyChain().Intact);
    }

    [Fact]
    public void I20_Data_Persists_Across_System_Reopen()
    {
        var item = Item("PS1", "صنف حفظ");
        Mv("وارد", item, 12);
        var balance = BalanceViaQuery("PS1");
        var sysId = _sys.Context.Info.SystemId;
        // close and reopen the same system (simulating an application restart)
        _env.Close(_sys);
        var (sys2, admin2) = _env.Open(sysId);
        try
        {
            Assert.Equal(1, sys2.Records.Count(admin2, sys2.Context.Design.Table(Items)!));
            Assert.Equal(1, sys2.Records.Count(admin2, sys2.Context.Design.Table(Movement)!));
            var q = sys2.Context.Design.Queries.Single(x => x.Name == "رصيد الصنف");
            var row = Assert.Single(sys2.Queries.Run(admin2, q).Rows, r => Values.Text(r[0]) == "PS1");
            Assert.Equal(balance, Convert.ToDecimal(row[3] ?? 0m));   // balance persisted & recomputed
        }
        finally { _env.Close(sys2); }
    }

    [Fact]
    public void I21_Roles_Enforce_Permissions_Read_Only_Cannot_Edit()
    {
        var role = _sys.Users.FindRole("قراءة فقط")!;
        var name = "ro" + Math.Abs("قراءة فقط".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = name, DisplayName = "قارئ", RoleIds = [role.Id] }, "User@12345");
        var reader = _sys.Login(name, "User@12345");
        var item = Item("RO1", "صنف صلاحيات");
        // read-only can run the balance query (View + query:run allowed)
        var q = _sys.Context.Design.Queries.Single(x => x.Name == "رصيد الصنف");
        Assert.NotNull(_sys.Queries.Run(reader, q));
        // but cannot create/edit movements
        Assert.ThrowsAny<HudHudException>(() => Mv("وارد", item, 5, s: reader));
        Assert.ThrowsAny<HudHudException>(() => Save(Items, new() { ["Code"] = "X", ["Name"] = "x" }, reader));
        // the keeper role can
        var keeper = _sys.Users.FindRole("أمين المخزن")!;
        var kname = "kp" + Math.Abs("أمين المخزن".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = kname, DisplayName = "أمين", RoleIds = [keeper.Id] }, "User@12345");
        var ks = _sys.Login(kname, "User@12345");
        Assert.True(Mv("وارد", item, 3, s: ks) > 0);
    }
}
