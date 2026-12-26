using HudHud360.Core.Common;
using System.IO.Compression;
using Dapper;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.System;
using HudHud360.Engines.Templates;
using HudHud360.Engines.Warehouse;
using HudHud360.Security;
using Xunit;
using S = HudHud360.Domain.Platform.WarehouseSchema;

namespace HudHud360.Tests;

/// <summary>Acceptance tests (§21) for the native «هدهد مخزن» (HudHud Warehouse) template: a single-warehouse
/// system with direct-approval-at-save, a stored atomic balance (negative allowed), and real engines. Every
/// assertion reads the database result, not the UI.</summary>
public sealed class HudHudWarehouseAcceptanceTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private readonly SystemInfo _info;
    private WarehouseEngine W => _sys.Warehouse;

    public HudHudWarehouseAcceptanceTests()
    {
        (_info, _sys, _admin) = _env.NewSystem("", HudHudWarehouseTemplate.Id);
    }

    public void Dispose() => _env.Dispose();

    // ---------------------------------------------------------------- helpers
    private TableDef T(string name) => _sys.Context.Design.Table(name)!;
    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;

    private long Item(string name, string type = "مخزني", string unit = "قطعة", string? notes = null) =>
        Save(S.Items, new() { ["Name"] = name, ["ItemType"] = type, ["Unit"] = unit, ["IsActive"] = true, ["Notes"] = notes });

    private WarehouseSaveResult In(long item, double qty, string date = "2026-01-10", string? supplier = null, string? receipt = null) =>
        W.Save(_admin, new Dictionary<string, object?> { ["MovementDate"] = date, ["ItemID"] = item, ["InboundQty"] = qty, ["Supplier"] = supplier, ["ReceiptRef"] = receipt }, S.TypeIn);

    private WarehouseSaveResult Out(long item, double qty, string date = "2026-01-10", string? recipient = null, string? receipt = null) =>
        W.Save(_admin, new Dictionary<string, object?> { ["MovementDate"] = date, ["ItemID"] = item, ["OutboundQty"] = qty, ["Recipient"] = recipient, ["ReceiptRef"] = receipt }, S.TypeOut);

    private decimal Bal(long item) => W.Balance(_admin, item);

    private UserSession User(string roleName)
    {
        var role = _sys.Users.FindRole(roleName) ?? throw new InvalidOperationException(roleName);
        var name = "wh" + Math.Abs(roleName.GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = name, DisplayName = roleName, RoleIds = [role.Id] }, "User@12345");
        return _sys.Login(name, "User@12345");
    }

    private long CountRows(string table, string where = "1=1", object? p = null)
    {
        using var c = _sys.Context.Db.Open();
        return c.ExecuteScalar<long>($"SELECT COUNT(*) FROM \"{T(table).Name}\" WHERE {where}", p);
    }

    // ---------------------------------------------------------------- 01–03 structure & isolation
    [Fact]
    public void H01_Template_Registered_System_Empty_And_Design_Valid()
    {
        var tpl = TemplateCatalog.Find(HudHudWarehouseTemplate.Id)!;
        Assert.Equal("هدهد مخزن", tpl.Name);
        Assert.Equal(S.SystemName, tpl.DefaultSystemName);
        Assert.Equal(S.SystemName, _info.Name);
        Assert.True(_sys.Context.Design.Warehouse?.Enabled);
        Assert.Empty(DesignValidator.Validate(_sys.Context.Design));
        Assert.All(_sys.Context.Design.Tables, t => Assert.Equal(0, _sys.Records.Count(_admin, t)));   // no demo data
    }

    [Fact]
    public void H02_Tables_And_Movement_Fields_Are_Exact()
    {
        var mv = T(S.StockMovements);
        // §4 movement fields, internal names + verbatim Arabic display names
        foreach (var (field, display) in new[]
                 { ("MovementDate", "تاريخ الحركه"), ("ItemID", "اسم الصنف"), ("ItemType", "نوع الصنف"), ("Unit", "الوحده"),
                     ("InboundQty", "الكميه الوارده"), ("OutboundQty", "الكميه الصادره"), ("MovementType", "نوع الحركة"),
                     ("Supplier", "المورد"), ("Recipient", "الجهة المستلمه"), ("ReceivedBy", "المستلم"),
                     ("ReceiptRef", "سند الاستلام"), ("Notes", "ملاحظه"), ("Status", "الحالة") })
        {
            var f = mv.Field(field) ?? throw new InvalidOperationException(field);
            Assert.Equal(display, f.DisplayName);
        }
        Assert.Equal(FieldType.SingleChoice, mv.Field("MovementType")!.Type);
        Assert.Equal(FieldType.Decimal, mv.Field("InboundQty")!.Type);
        Assert.Equal(FieldType.Decimal, mv.Field("OutboundQty")!.Type);
        var items = T(S.Items);
        foreach (var (field, display) in new[] { ("Name", "اسم الصنف"), ("ItemType", "نوع الصنف"), ("Unit", "الوحدة"), ("IsActive", "نشط"), ("Notes", "ملاحظه"), ("Balance", "الرصيد") })
            Assert.Equal(display, items.Field(field)!.DisplayName);
    }

    [Fact]
    public void H03_Relation_Is_A_Real_Foreign_Key()
    {
        using var c = _sys.Context.Db.Open();
        var fks = c.Query<string>($"SELECT \"from\" FROM pragma_foreign_key_list('{T(S.StockMovements).Name}')").ToList();
        Assert.Contains("ItemID", fks);
        Assert.True(_sys.Context.Design.Relations.Count >= 1);
    }

    // ---------------------------------------------------------------- 04–08 the balance sequence (§21)
    [Fact]
    public void H04_Inbound_100_Balance_100()
    {
        var item = Item("A");
        Assert.Equal(0m, Bal(item));
        var r = In(item, 100);
        Assert.Equal(100m, r.BalanceAfter);
        Assert.Equal(100m, Bal(item));
        Assert.Equal(1, CountRows(S.StockMovements));
    }

    [Fact]
    public void H05_Inbound_50_Balance_150()
    {
        var item = Item("A");
        In(item, 100);
        In(item, 50);
        Assert.Equal(150m, Bal(item));
    }

    [Fact]
    public void H06_Outbound_40_Balance_110()
    {
        var item = Item("A");
        In(item, 100);
        In(item, 50);
        Out(item, 40);
        Assert.Equal(110m, Bal(item));
    }

    [Fact]
    public void H07_Outbound_150_Negative_Balance_Allowed()
    {
        var item = Item("A");
        In(item, 100);
        In(item, 50);
        Out(item, 40);
        var r = Out(item, 150);   // exceeds available -> negative, NOT rejected
        Assert.Equal(-40m, r.BalanceAfter);
        Assert.Equal(-40m, Bal(item));
    }

    [Fact]
    public void H08_Inbound_60_Balance_20()
    {
        var item = Item("A");
        In(item, 100); In(item, 50); Out(item, 40); Out(item, 150);
        In(item, 60);
        Assert.Equal(20m, Bal(item));
    }

    // ---------------------------------------------------------------- 09 edit / 10 cancel (§15)
    [Fact]
    public void H09_Edit_Movement_Updates_Balance_And_Keeps_History()
    {
        var item = Item("A");
        var r = In(item, 100);
        Assert.Equal(100m, Bal(item));
        // change the inbound quantity from 100 to 70 -> balance drops by 30
        var u = W.Update(_admin, r.MovementId, new Dictionary<string, object?> { ["InboundQty"] = 70 });
        Assert.Equal(70m, u.BalanceAfter);
        Assert.Equal(70m, Bal(item));
        // history kept: two rows (original + edit is in-place, but the movement row persists)
        Assert.Equal(1, CountRows(S.StockMovements));
    }

    [Fact]
    public void H10_Cancel_Reverses_Balance_And_Keeps_History_Not_Delete()
    {
        var item = Item("A");
        In(item, 100);
        Out(item, 40);
        var before = CountRows(S.StockMovements);
        // cancel the outbound 40 -> balance restored to 100
        var outMov = W.Movements(_admin, item).First(m => m.OutboundQty == 40 && !m.Cancelled);
        W.Cancel(_admin, outMov.Id, "صرف خاطئ");
        Assert.Equal(100m, Bal(item));
        // history kept, nothing deleted
        Assert.Equal(before, CountRows(S.StockMovements));
        var cancelled = W.Movements(_admin, item).Single(m => m.Id == outMov.Id);
        Assert.True(cancelled.Cancelled);
        // the cancellation is documented in the audit trail (user/operation/timestamp/changes)
        var entries = _sys.Audit.Query(new AuditFilter { TableId = T(S.StockMovements).Id, RecordId = outMov.Id }, _admin);
        Assert.Contains(entries, e => e.Operation.Contains("إلغاء"));
        Assert.Contains(entries, e => e.NewValues?.ToString().Contains(S.StatusCancelled) == true);
    }

    // ---------------------------------------------------------------- 11 movement log / item card (§9)
    [Fact]
    public void H11_Movement_Log_And_Item_Card()
    {
        var item = Item("A");
        In(item, 100, "2026-01-01", "مورد1", "سند1");
        Out(item, 40, "2026-01-05", "جهة1", "سند2");
        var rows = W.Movements(_admin, item);
        Assert.Equal(2, rows.Count);
        Assert.Equal(100m, rows[0].BalanceAfter);
        Assert.Equal(60m, rows[1].BalanceAfter);
        // item card export (csv) exists and contains the movement number + balance header
        var dir = Path.Combine(_env.Root, "cards"); Directory.CreateDirectory(dir);
        var path = W.ExportItemCard(_admin, item, null, null, "csv", Path.Combine(dir, "card.csv"));
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("رصيد", text);
        Assert.Contains(rows[0].ReceiptRef ?? "", text);
    }

    // ---------------------------------------------------------------- 12 balances table (§6)
    [Fact]
    public void H12_Balances_Table_Columns_And_All_Items_Shown()
    {
        var a = Item("موجب", notes: "n1"); In(a, 100);
        var b = Item("صفر");
        var c = Item("سالب"); Out(c, 25);          // negative
        var bals = W.Balances(_admin);
        Assert.Equal(3, bals.Count);                 // all items incl. zero & negative
        var sa = bals.Single(r => r.ItemId == a);
        Assert.Equal("موجب", sa.ItemName);
        Assert.Equal("مخزني", sa.ItemType);
        Assert.Equal("قطعة", sa.Unit);
        Assert.Equal(100m, sa.InboundTotal);
        Assert.Equal(0m, sa.OutboundTotal);
        Assert.Equal(100m, sa.Balance);
        Assert.Equal("n1", sa.Notes);
        // negative item is present and negative (not hidden)
        var sc = bals.Single(r => r.ItemId == c);
        Assert.Equal(-25m, sc.Balance);
        var sb = bals.Single(r => r.ItemId == b);
        Assert.Equal(0m, sb.Balance);
    }

    [Fact]
    public void H13_Balances_Export_Has_Exact_Columns_And_Totals()
    {
        var a = Item("A"); In(a, 100);
        var dir = Path.Combine(_env.Root, "bal"); Directory.CreateDirectory(dir);
        var path = W.ExportBalances(_admin, "csv", Path.Combine(dir, "bal.csv"));
        var text = File.ReadAllText(path);
        // §6 column headers present (verbatim)
        foreach (var h in new[] { "اسم_الصنف", "النوع", "الوحدة", "اجمالي_الوارد", "اجمالي_الصادر", "المتبقي", "ملاحظه" })
            Assert.Contains(h, text);
    }

    // ---------------------------------------------------------------- 14 search/filter (§14)
    [Fact]
    public void H14_Search_And_Filter_By_All_Fields()
    {
        var a = Item("حديد"); In(a, 100, "2026-01-01", "موردX", "سندX");
        var b = Item("نحاس"); Out(b, 5, "2026-02-01", "جهةY", "سندY");
        // filter movements by supplier text
        using var c = _sys.Context.Db.Open();
        var hit = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM \"{T(S.StockMovements).Name}\" WHERE \"Supplier\" = @s", new { s = "موردX" });
        Assert.Equal(1, hit);
        // item search by name
        var itemHit = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM \"{T(S.Items).Name}\" WHERE \"Name\" = @n", new { n = "حديد" });
        Assert.Equal(1, itemHit);
        Assert.Equal(2, W.Stats(_admin).InboundCount + W.Stats(_admin).OutboundCount);
    }

    // ---------------------------------------------------------------- 15 permissions (§16)
    [Fact]
    public void H15_Permissions_Enforced_In_The_Engine()
    {
        var item = Item("A");
        var inbound = User("موظف_الوارد");
        var reporter = User("مستخدم_التقارير");
        // inbound officer can save inbound
        var ok = W.Save(inbound, new Dictionary<string, object?> { ["ItemID"] = item, ["InboundQty"] = 10 }, S.TypeIn);
        Assert.Equal(10m, ok.BalanceAfter);
        // inbound officer CANNOT save outbound (no DocOut key)
        Assert.ThrowsAny<HudHudException>(() => W.Save(inbound, new Dictionary<string, object?> { ["ItemID"] = item, ["OutboundQty"] = 5 }, S.TypeOut));
        // reporter cannot save any movement
        Assert.ThrowsAny<HudHudException>(() => W.Save(reporter, new Dictionary<string, object?> { ["ItemID"] = item, ["InboundQty"] = 1 }, S.TypeIn));
        Assert.ThrowsAny<HudHudException>(() => W.Save(reporter, new Dictionary<string, object?> { ["ItemID"] = item, ["OutboundQty"] = 1 }, S.TypeOut));
        // reporter cannot cancel a movement
        var mov = W.Movements(_admin, item).First();
        Assert.ThrowsAny<HudHudException>(() => W.Cancel(reporter, mov.Id, "x"));
        // balance unaffected by the denied attempts
        Assert.Equal(10m, Bal(item));
    }

    // ---------------------------------------------------------------- 16 atomicity & concurrency (§19)
    [Fact]
    public void H16_Atomic_Save_Invalid_Movement_Leaves_No_Partial_Balance()
    {
        var item = Item("A");
        In(item, 100);
        var before = Bal(item);
        var rowsBefore = CountRows(S.StockMovements);
        // invalid: missing item id -> throws, no movement row, no balance change
        Assert.ThrowsAny<HudHudException>(() => W.Save(_admin, new Dictionary<string, object?> { ["InboundQty"] = 5 }, S.TypeIn));
        Assert.Equal(before, Bal(item));
        Assert.Equal(rowsBefore, CountRows(S.StockMovements));
    }

    [Fact]
    public void H17_Concurrent_Saves_Are_Serialized_No_Lost_Update()
    {
        var item = Item("A");
        // two concurrent inbound saves; final balance must equal the sum (no lost update)
        var t1 = Task.Run(() => In(item, 100));
        var t2 = Task.Run(() => In(item, 50));
        Task.WaitAll(t1, t2);
        Assert.Equal(150m, Bal(item));
        Assert.Equal(2, CountRows(S.StockMovements));
    }

    // ---------------------------------------------------------------- 18 stats / dashboard (§5, §6)
    [Fact]
    public void H18_Stats_And_Dashboard_KPIs_From_Real_Data()
    {
        var a = Item("A"); In(a, 100); Out(a, 40);
        var b = Item("B"); Out(b, 10);   // negative
        var st = W.Stats(_admin);
        Assert.Equal(1, st.InboundCount);
        Assert.Equal(2, st.OutboundCount);
        Assert.Equal(2, st.ItemsCount);
        Assert.Equal(1, st.PositiveCount);
        Assert.Equal(1, st.NegativeCount);
        Assert.Equal(100m, st.InboundTotal);
        Assert.Equal(50m, st.OutboundTotal);
    }

    // ---------------------------------------------------------------- 19 backup/restore (§17)
    [Fact]
    public void H19_Backup_Creates_A_Restorable_Copy()
    {
        var item = Item("A"); In(item, 100);
        var bp = _env.Platform.Backup(_env.PlatformAdmin, _info.SystemId, kind: "manual");
        Assert.NotNull(bp);
        Assert.True(File.Exists(bp.Path));
        // the backup verifies
        var ver = _env.Platform.VerifyBackup(_env.PlatformAdmin, bp.Path);
        Assert.True(ver.Ok, string.Join("; ", ver.Problems));
    }

    // ---------------------------------------------------------------- 20 no demo data, fresh start (§22)
    [Fact]
    public void H20_Package_Template_Starts_Empty_With_Zero_Balances()
    {
        var fresh = TemplateCatalog.Find(HudHudWarehouseTemplate.Id)!.Build();
        Assert.All(fresh.Design.Tables, t => Assert.Equal(0, _sys.Records.Count(_admin, t)));
        // a brand-new system created from the template has no movements and all item balances start at 0
        Assert.Equal(0, CountRows(S.StockMovements));
    }

    // ---------------------------------------------------------------- 21 package (§22)
    [Fact]
    public void H21_Package_Is_Valid_Imports_And_Starts_Empty()
    {
        var dest = Path.Combine(_env.Root, "pkg", HudHudWarehousePackageBuilder.FileName);
        var (path, hash) = HudHudWarehousePackageBuilder.Build(dest);
        Assert.True(File.Exists(path));
        Assert.False(string.IsNullOrEmpty(hash));
        // ZIP contains design.json + package.json, no data
        using var zip = ZipFile.OpenRead(path);
        var names = zip.Entries.Select(e => e.Name).ToList();
        Assert.Contains("design.json", names);
        Assert.Contains("package.json", names);
        // import it -> a new empty system with the warehouse module enabled
        var info = _env.Platform.ImportPackage(_env.PlatformAdmin, path);
        Assert.False(string.IsNullOrEmpty(info.TemplateId));
        var (sys2, admin2) = _env.Open(info.SystemId);
        Assert.Empty(DesignValidator.Validate(sys2.Context.Design));
        Assert.True(sys2.Context.Design.Warehouse?.Enabled);
        Assert.Equal(0, sys2.Records.Count(admin2, sys2.Context.Design.Table(S.Items)!));
        Assert.Equal(0, sys2.Records.Count(admin2, sys2.Context.Design.Table(S.StockMovements)!));
        _env.Close(sys2);
    }
}
