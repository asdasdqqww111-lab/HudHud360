using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines;
using HudHud360.Engines.Inventory;
using HudHud360.Engines.System;
using RecordScope = HudHud360.Domain.Security.RecordScope;
using HudHud360.Engines.Templates;
using HudHud360.Security;
using Xunit;
using S = HudHud360.Domain.Platform.InventorySchema;

namespace HudHud360.Tests;

/// <summary>
/// 1.5.1 engineering audit of «هدهد — إدارة المخازن»: each test reproduces a defect found in the audit (concurrency, record scope,
/// stale sessions, hierarchy cycles, data validation, integrity coverage, precision, backup/restore, cross-system use, field secrecy)
/// or pins a compound business scenario. All run on a real system database created from the template.
/// </summary>
public sealed class WarehouseAuditTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private readonly string _systemId;
    private InventoryService Inv => _sys.Inventory;
    public void Dispose() => _env.Dispose();

    public WarehouseAuditTests()
    {
        var (info, sys, admin) = _env.NewSystem("مخازن التدقيق", WarehouseTemplate.Id);
        (_sys, _admin, _systemId) = (sys, admin, info.SystemId);
    }

    // ------------------------------------------------------------------ helpers
    private TableDef T(string n) => _sys.Context.Design.Table(n)!;
    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;
    private long Unit(string name) => Save(S.Units, new() { ["Name"] = name, ["IsActive"] = true });
    private long Item(string code, long baseUnit) => Save(S.Items, new() { ["Code"] = code, ["Name"] = "صنف " + code, ["ItemType"] = "مخزني", ["BaseUnitID"] = baseUnit, ["IsActive"] = true });
    private void ItemUnit(long item, long unit, double f, bool isBase = false) => Save(S.ItemUnits, new() { ["ItemID"] = item, ["UnitID"] = unit, ["ConversionFactor"] = f, ["IsBaseUnit"] = isBase, ["IsActive"] = true });
    private long Warehouse(string code) => Save(S.Warehouses, new() { ["Code"] = code, ["Name"] = "مخزن " + code, ["IsActive"] = true });
    private long Doc(string type, long? wh = null, long? src = null, long? dst = null, UserSession? s = null, string date = "2026-02-01") =>
        Save(S.Documents, new() { ["DocumentType"] = type, ["DocumentDate"] = date, ["WarehouseID"] = wh, ["SourceWarehouseID"] = src, ["DestinationWarehouseID"] = dst }, s);
    private long Line(long doc, long item, long unit, double q, UserSession? s = null) => Save(S.DocumentLines, new() { ["DocumentID"] = doc, ["ItemID"] = item, ["UnitID"] = unit, ["EnteredQuantity"] = q }, s);
    private void Flow(long doc, UserSession? s = null) { Inv.Submit(s ?? _admin, doc); Inv.Approve(_admin, doc); Inv.Post(s ?? _admin, doc); }
    private long Posted(string type, long wh, long item, long unit, double q) { var d = Doc(type, wh); Line(d, item, unit, q); Flow(d); return d; }
    private decimal Bal(long item, long wh) => Inv.Balance(item, wh);
    private void Settings(bool allowNegative = true, int decimals = 3) =>
        Save(S.Settings, new() { ["Name"] = "إعدادات", ["AllowNegativeStock"] = allowNegative, ["QuantityDecimals"] = (long)decimals, ["RequireApproval"] = true, ["EnableAlerts"] = true });
    private long Count(string table, string where = "1=1", object? p = null)
    {
        using var c = _sys.Context.Db.Open();
        return c.ExecuteScalar<long>($"SELECT COUNT(*) FROM \"{T(table).Name}\" WHERE {where}", p);
    }
    private void Sql(string sql, object? p = null) { using var c = _sys.Context.Db.Open(); c.Execute(sql, p); }

    private (RoleDef Role, UserSession Session, string UserId) LocalUser(string name, string template, Action<RoleDef>? tweak = null, Dictionary<string, string>? attrs = null)
    {
        var src = _sys.Users.FindRole(template)!;
        var role = Json.Deserialize<RoleDef>(Json.Serialize(src))!;
        role.Id = Domain.Ids.New(); role.Name = name + " (دور)"; role.BuiltIn = false;
        tweak?.Invoke(role);
        _sys.Users.SaveRole(_admin, role);
        var acc = new UserAccount { UserName = name, DisplayName = name, RoleIds = [role.Id] };
        foreach (var (k, v) in attrs ?? []) acc.Attributes[k] = v;
        _sys.Users.SaveUser(_admin, acc, "User@12345");
        var s = _sys.Login(name, "User@12345");
        return (role, s, s.User.Id);
    }

    private (long Pcs, long Box, long Item, long A, long B) Basic()
    {
        var pcs = Unit("حبة"); var box = Unit("كرتون"); var item = Item("A1", pcs);
        ItemUnit(item, pcs, 1, true); ItemUnit(item, box, 12);
        return (pcs, box, item, Warehouse("WA"), Warehouse("WB"));
    }

    private static List<Exception?> Parallel(int n, Action work)
    {
        using var gate = new Barrier(n);
        var results = new Exception?[n];
        var threads = Enumerable.Range(0, n).Select(i => new Thread(() =>
        {
            gate.SignalAndWait();
            try { work(); } catch (Exception ex) { results[i] = ex; }
        })).ToList();
        threads.ForEach(t => t.Start()); threads.ForEach(t => t.Join());
        return [.. results];
    }

    // ------------------------------------------------------------------ concurrency & idempotency
    [Fact]
    public void A01_Concurrent_AdjustFromCount_Creates_One_Adjustment_Only()
    {
        var (pcs, _, item, a, _) = Basic();
        Posted(S.TypeIn, a, item, pcs, 10);
        var cnt = Save(S.StockCounts, new() { ["WarehouseID"] = a, ["CountDate"] = "2026-02-05" });
        Inv.LoadCount(_admin, cnt);
        using (var c = _sys.Context.Db.Open())
            foreach (var id in c.Query<long>($"SELECT \"id\" FROM \"{T(S.StockCountLines).Name}\"").ToList()) Save(S.StockCountLines, new() { ["ActualQuantity"] = 7d }, id: id);
        Inv.SubmitCount(_admin, cnt); Inv.ApproveCount(_admin, cnt);
        var r = Parallel(8, () => Inv.AdjustFromCount(_admin, cnt));
        Assert.Equal(1, r.Count(e => e is null));
        Assert.All(r.Where(e => e is not null), e => Assert.IsAssignableFrom<HudHudException>(e));
        Assert.Equal(1, Count(S.Documents, "\"DocumentType\" = @t", new { t = S.TypeAdjust }));
    }

    [Fact]
    public void A02_Concurrent_Post_Of_The_Same_Document_Posts_Once()
    {
        var (pcs, _, item, a, _) = Basic();
        var d = Doc(S.TypeIn, a); Line(d, item, pcs, 5); Line(d, item, pcs, 3);
        Inv.Submit(_admin, d); Inv.Approve(_admin, d);
        var r = Parallel(8, () => Inv.Post(_admin, d));
        Assert.Equal(1, r.Count(e => e is null));
        Assert.Equal(2, Count(S.StockMovements));
        Assert.Equal(8m, Bal(item, a));
        Assert.Empty(Inv.Rebuild(_admin, false));
    }

    [Fact]
    public void A03_Concurrent_Outbound_With_Negative_Blocked_Never_Overdraws()
    {
        var (pcs, _, item, a, _) = Basic();
        Settings(allowNegative: false);
        Posted(S.TypeIn, a, item, pcs, 10);
        var docs = Enumerable.Range(0, 6).Select(_ => { var d = Doc(S.TypeOut, a); Line(d, item, pcs, 4); Inv.Submit(_admin, d); Inv.Approve(_admin, d); return d; }).ToList();
        var i = -1;
        var r = Parallel(6, () => Inv.Post(_admin, docs[Interlocked.Increment(ref i)]));
        Assert.Equal(2, r.Count(e => e is null));     // 10 → 6 → 2; the third would go negative
        Assert.Equal(2m, Bal(item, a));
        Assert.Empty(Inv.Rebuild(_admin, false));
    }

    [Fact]
    public void A04_Retry_After_Failure_Is_Safe_And_Posts_Exactly_Once()
    {
        var (pcs, _, item, a, _) = Basic();
        Settings(allowNegative: false);
        var d = Doc(S.TypeOut, a); Line(d, item, pcs, 4); Inv.Submit(_admin, d); Inv.Approve(_admin, d);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(_admin, d));
        Assert.Equal(0, Count(S.StockMovements));
        Posted(S.TypeIn, a, item, pcs, 10);
        Inv.Post(_admin, d);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(_admin, d));
        Assert.Equal(6m, Bal(item, a));
        Assert.Equal(2, Count(S.StockMovements));
        Assert.Contains(_sys.Audit.Query(new AuditFilter { RecordId = d, TableId = T(S.Documents).Id }, _admin), e => e.Result == "فشل");
    }

    // ------------------------------------------------------------------ security: record scope (warehouse), stale sessions, cross-system, fields
    private (UserSession User, long Item, long Pcs, long A, long B) ScopedKeeper()
    {
        var (pcs, _, item, a, b) = Basic();
        var wt = T(S.Warehouses);
        var (_, s, _) = LocalUser("keeperA", "أمين المخزن", role =>
        {
            role.Permissions.Tables[wt.Id] = new TableAccess { Permissions = role.Permissions.Tables[wt.Id].Permissions, Scope = RecordScope.FieldMatchesUserAttribute, ScopeFieldId = wt.Field("Code")!.Id, ScopeUserAttribute = "warehouse" };
            role.Permissions.Actions[S.Keys.Reverse] = true;
        }, new() { ["warehouse"] = "WA" });
        return (s, item, pcs, a, b);
    }

    [Fact]
    public void A05_Warehouse_Scope_Is_Enforced_By_The_Engine_Not_Only_By_Lists()
    {
        var (u, item, pcs, a, b) = ScopedKeeper();
        Posted(S.TypeIn, a, item, pcs, 5);
        var other = Doc(S.TypeIn, b); Line(other, item, pcs, 9); Inv.Submit(_admin, other); Inv.Approve(_admin, other);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(u, other));                      // another warehouse's document, by id
        Assert.ThrowsAny<HudHudException>(() => Inv.Cancel(u, other, "x"));
        Assert.ThrowsAny<HudHudException>(() => Doc(S.TypeIn, b, s: u));                  // cannot create for a hidden warehouse
        Assert.ThrowsAny<HudHudException>(() => Doc(S.TypeTransfer, src: a, dst: b, s: u)); // nor move stock into it
        Assert.ThrowsAny<HudHudException>(() => Inv.ItemCard(u, item, b));
        var mine = Inv.ItemCard(u, item);                                                    // all-warehouse card = only visible warehouses
        Assert.All(mine.Rows, r => Assert.Equal(a, r.WarehouseId));
        Assert.Equal(5m, mine.Closing);
        Inv.Post(_admin, other);
        Assert.ThrowsAny<HudHudException>(() => Inv.Reverse(u, other, "x"));
        var cnt = Save(S.StockCounts, new() { ["WarehouseID"] = b, ["CountDate"] = "2026-02-05" });
        Assert.ThrowsAny<HudHudException>(() => Inv.LoadCount(u, cnt));
        var own = Doc(S.TypeIn, a, s: u); Line(own, item, pcs, 1, u); Inv.Submit(u, own); Inv.Approve(_admin, own); Inv.Post(u, own);   // own warehouse works
        Assert.Equal(6m, Bal(item, a));
        // read scope: lists, single records, counts and dashboard aggregates of dependent tables stop at the user's warehouses
        var dt = T(S.Documents); var bt = T(S.StockBalances); var mvt = T(S.StockMovements);
        Assert.All(_sys.Records.List(u, new RecordQuery { Table = dt, Limit = 100 }).Rows, r => Assert.Equal(a, Convert.ToInt64(r["WarehouseID"])));
        Assert.Equal(3, _sys.Records.List(_admin, new RecordQuery { Table = dt, Limit = 100 }).Total);
        Assert.Null(_sys.Records.Get(u, dt, other));
        Assert.All(_sys.Records.List(u, new RecordQuery { Table = bt, Limit = 100 }).Rows, r => Assert.Equal(a, Convert.ToInt64(r["WarehouseID"])));
        Assert.Equal(6m, _sys.Records.Aggregate(u, mvt, AggregateKind.Sum, mvt.Field("BalanceEffect")!.Id, null, null, null).Sum(g => g.Value));
        Assert.Equal(15m, _sys.Records.Aggregate(_admin, mvt, AggregateKind.Sum, mvt.Field("BalanceEffect")!.Id, null, null, null).Sum(g => g.Value));
        Assert.Equal(6m, Inv.Stats(u).Inbound);
    }

    [Fact]
    public void A06_Disabled_Local_Account_Cannot_Keep_Using_An_Open_Session()
    {
        var (pcs, _, item, a, _) = Basic();
        var (_, u, uid) = LocalUser("keeper2", "أمين المخزن");
        var d = Doc(S.TypeIn, a, s: u); Line(d, item, pcs, 3, u); Inv.Submit(u, d); Inv.Approve(_admin, d);
        _sys.Users.SetActive(_admin, uid, false);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(u, d));
        Assert.ThrowsAny<HudHudException>(() => Doc(S.TypeIn, a, s: u));
        Assert.Equal(0m, Bal(item, a));
    }

    [Fact]
    public void A07_Withdrawn_Permission_Takes_Effect_On_An_Open_Local_Session()
    {
        var (pcs, _, item, a, _) = Basic();
        var (role, u, _) = LocalUser("keeper3", "أمين المخزن");
        var d = Doc(S.TypeIn, a, s: u); Line(d, item, pcs, 3, u); Inv.Submit(u, d); Inv.Approve(_admin, d);
        role.Permissions.Actions[S.Keys.PostIn] = false;
        _sys.Users.SaveRole(_admin, role);
        Assert.ThrowsAny<PermissionDeniedException>(() => Inv.Post(u, d));
        Assert.Equal(0m, Bal(item, a));
    }

    [Fact]
    public void A08_Platform_Account_Disabled_Or_Role_Changed_Stops_Engine_Operations()
    {
        var (pcs, _, item, a, _) = Basic();
        var acc = _env.NewPlatformUser("ward");
        var role = _sys.Users.FindRole("مسؤول الوارد")!;
        _env.Platform.Security.Assign(_env.PlatformAdmin, acc.AccountId, _systemId, [role.Id]);
        var (_, u) = _env.Open(_systemId, acc);
        var d = Doc(S.TypeIn, a); Line(d, item, pcs, 2); Inv.Submit(_admin, d); Inv.Approve(_admin, d);
        _env.Platform.Security.SetActive(_env.PlatformAdmin, acc.AccountId, false);
        Assert.True(u.IsRevoked);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(u, d));
        Assert.Equal(0m, Bal(item, a));
    }

    [Fact]
    public void A09_A_Session_From_Another_System_Is_Rejected()
    {
        var (pcs, _, item, a, _) = Basic();
        var (_, other, otherAdmin) = _env.NewSystem("نظام آخر", WarehouseTemplate.Id);
        var role = other.Users.FindRole("أمين المخزن")!;
        other.Users.SaveUser(otherAdmin, new UserAccount { UserName = "stranger", DisplayName = "stranger", RoleIds = [role.Id] }, "User@12345");
        var stranger = other.Login("stranger", "User@12345");
        var d = Doc(S.TypeIn, a); Line(d, item, pcs, 2); Inv.Submit(_admin, d); Inv.Approve(_admin, d);
        Assert.ThrowsAny<HudHudException>(() => Inv.Post(stranger, d));
        Assert.ThrowsAny<HudHudException>(() => Inv.ItemCard(stranger, item));
        Assert.ThrowsAny<HudHudException>(() => Inv.Rebuild(stranger, true));
        Assert.Equal(0m, Bal(item, a));
        _env.Close(other);
    }

    [Fact]
    public void A10_Hidden_Movement_Fields_Do_Not_Leak_Through_The_Item_Card()
    {
        var (pcs, _, item, a, _) = Basic();
        var d = Doc(S.TypeIn, a); Save(S.DocumentLines, new() { ["DocumentID"] = d, ["ItemID"] = item, ["UnitID"] = pcs, ["EnteredQuantity"] = 4d, ["Notes"] = "سري" }); Flow(d);
        var mt = T(S.StockMovements);
        var (_, u, _) = LocalUser("viewer", "قراءة فقط", role => role.Permissions.Tables[mt.Id].Fields[mt.Field("Notes")!.Id] = FieldAccess.Hidden);
        var card = Inv.ItemCard(u, item);
        Assert.Single(card.Rows);
        Assert.True(string.IsNullOrEmpty(card.Rows[0].Notes));
        Assert.Equal("سري", Inv.ItemCard(_admin, item).Rows[0].Notes);
        var (_, noExport, _) = LocalUser("noexport", "قراءة فقط", role => role.Permissions.Tables[mt.Id].Permissions &= ~(TablePermission.Export | TablePermission.Print));
        var dir = Path.Combine(_env.Root, "x"); Directory.CreateDirectory(dir);
        Assert.ThrowsAny<PermissionDeniedException>(() => Inv.ExportItemCard(noExport, Inv.ItemCard(noExport, item), "xlsx", Path.Combine(dir, "c.xlsx")));
        Assert.ThrowsAny<PermissionDeniedException>(() => Inv.ExportItemCard(noExport, Inv.ItemCard(noExport, item), "pdf", Path.Combine(dir, "c.pdf")));
    }

    // ------------------------------------------------------------------ data validation
    [Fact]
    public void A11_Category_Hierarchy_Cannot_Form_A_Cycle()
    {
        var root = Save(S.Categories, new() { ["Name"] = "جذر" });
        var child = Save(S.Categories, new() { ["Name"] = "فرع", ["ParentCategoryID"] = root });
        var grand = Save(S.Categories, new() { ["Name"] = "فرع الفرع", ["ParentCategoryID"] = child });
        Assert.ThrowsAny<HudHudException>(() => Save(S.Categories, new() { ["ParentCategoryID"] = root }, id: root));
        Assert.ThrowsAny<HudHudException>(() => Save(S.Categories, new() { ["ParentCategoryID"] = grand }, id: root));
        Save(S.Categories, new() { ["ParentCategoryID"] = null }, id: grand);   // detaching is fine
    }

    [Fact]
    public void A12_Physical_Count_Cannot_Be_Negative()
    {
        var (pcs, _, item, a, _) = Basic();
        Posted(S.TypeIn, a, item, pcs, 3);
        var cnt = Save(S.StockCounts, new() { ["WarehouseID"] = a, ["CountDate"] = "2026-02-05" });
        Inv.LoadCount(_admin, cnt);
        long line; using (var c = _sys.Context.Db.Open()) line = c.ExecuteScalar<long>($"SELECT \"id\" FROM \"{T(S.StockCountLines).Name}\" LIMIT 1");
        Assert.ThrowsAny<HudHudException>(() => Save(S.StockCountLines, new() { ["ActualQuantity"] = -1d }, id: line));
        Save(S.StockCountLines, new() { ["ActualQuantity"] = 0d }, id: line);
    }

    [Fact]
    public void A13_Two_Counts_Cannot_Adjust_The_Same_Stock_Twice()
    {
        var (pcs, _, item, a, _) = Basic();
        Posted(S.TypeIn, a, item, pcs, 10);
        long Prepared(double actual)
        {
            var cnt = Save(S.StockCounts, new() { ["WarehouseID"] = a, ["CountDate"] = "2026-02-05" });
            Inv.LoadCount(_admin, cnt);
            using (var c = _sys.Context.Db.Open())
                foreach (var id in c.Query<long>($"SELECT \"id\" FROM \"{T(S.StockCountLines).Name}\" WHERE \"StockCountID\" = @cnt", new { cnt }).ToList())
                    Save(S.StockCountLines, new() { ["ActualQuantity"] = actual }, id: id);
            Inv.SubmitCount(_admin, cnt); Inv.ApproveCount(_admin, cnt);
            return Inv.AdjustFromCount(_admin, cnt);
        }
        var adj1 = Prepared(8); var adj2 = Prepared(8);   // both counted 8 against a book of 10
        Flow(adj1);
        Assert.Equal(8m, Bal(item, a));
        Inv.Submit(_admin, adj2); Inv.Approve(_admin, adj2);
        var ex = Assert.ThrowsAny<HudHudException>(() => Inv.Post(_admin, adj2));   // would make it 6
        Assert.Contains("رصيد قديم", ex.Message);
        Assert.Equal(8m, Bal(item, a));
        // recovery path: cancelling the stale adjustment returns its count to draft; reloading shows the corrected book (no difference left)
        var cnt2 = InventoryService.Id(Inv.Document(adj2)["StockCountID"])!.Value;
        Inv.Cancel(_admin, adj2, "رصيد قديم");
        Assert.Equal(S.CountDraft, Values.Text(Inv.Count(cnt2)["Status"]));
        Assert.Null(Inv.Count(cnt2)["AdjustmentDocumentID"]);
        Inv.LoadCount(_admin, cnt2);
        using (var c = _sys.Context.Db.Open())
            Assert.Equal(8d, c.ExecuteScalar<double>($"SELECT \"BookQuantity\" FROM \"{T(S.StockCountLines).Name}\" WHERE \"StockCountID\" = @cnt2", new { cnt2 }));
        Inv.SubmitCount(_admin, cnt2); Inv.ApproveCount(_admin, cnt2);
        Assert.ThrowsAny<HudHudException>(() => Inv.AdjustFromCount(_admin, cnt2));   // no differences any more
        Assert.True(Inv.IntegrityCheck(_admin).Healthy);
    }

    [Fact]
    public void A21_Rejected_Count_Can_Be_Corrected_And_Resubmitted_And_Ordinary_Movements_Do_Not_Block()
    {
        var (pcs, _, item, a, _) = Basic();
        Posted(S.TypeIn, a, item, pcs, 10);
        var cnt = Save(S.StockCounts, new() { ["WarehouseID"] = a, ["CountDate"] = "2026-02-05" });
        Inv.LoadCount(_admin, cnt);
        long line; using (var c = _sys.Context.Db.Open()) line = c.ExecuteScalar<long>($"SELECT \"id\" FROM \"{T(S.StockCountLines).Name}\" WHERE \"StockCountID\" = @cnt", new { cnt });
        Save(S.StockCountLines, new() { ["ActualQuantity"] = 70d }, id: line);
        Inv.SubmitCount(_admin, cnt);
        var ct = T(S.StockCounts);
        var (_, noReject, _) = LocalUser("countkey", "قراءة فقط", role => role.Permissions.Actions[S.Keys.CountApprove] = true);   // key without the table right
        Assert.ThrowsAny<PermissionDeniedException>(() => Inv.RejectCount(noReject, cnt));
        Assert.Equal(S.CountPending, Values.Text(Inv.Count(cnt)["Status"]));
        Inv.RejectCount(_admin, cnt);
        Save(S.StockCountLines, new() { ["ActualQuantity"] = 7d }, id: line);          // corrected after rejection
        Inv.SubmitCount(_admin, cnt); Inv.ApproveCount(_admin, cnt);
        var adj = Inv.AdjustFromCount(_admin, cnt);
        Posted(S.TypeIn, a, item, pcs, 5);                                               // a normal receipt after the count does not block
        Flow(adj);
        Assert.Equal(12m, Bal(item, a));                                                 // 10 − 3 (count difference) + 5
    }

    // ------------------------------------------------------------------ integrity coverage
    [Fact]
    public void A14_Integrity_Check_Detects_Tampered_Transfer_Legs_And_Effects()
    {
        var (pcs, box, item, a, b) = Basic();
        Posted(S.TypeIn, a, item, pcs, 50);
        var t = Doc(S.TypeTransfer, src: a, dst: b); Line(t, item, box, 2); Flow(t);
        Assert.True(Inv.IntegrityCheck(_admin).Healthy);
        var mt = T(S.StockMovements).Name;
        Sql($"UPDATE \"{mt}\" SET \"BaseQuantity\" = 20 WHERE \"MovementType\" = @t", new { t = S.MoveTransferIn });     // legs no longer equal
        var rep = Inv.IntegrityCheck(_admin);
        Assert.False(rep.Healthy);
        Assert.Contains(rep.Problems, p => p.Contains("التحويل"));
        Sql($"UPDATE \"{mt}\" SET \"BaseQuantity\" = 24 WHERE \"MovementType\" = @t", new { t = S.MoveTransferIn });
        Sql($"UPDATE \"{mt}\" SET \"BalanceEffect\" = 50, \"BaseQuantity\" = 50 WHERE \"MovementType\" = @t", new { t = S.MoveIn });
        Sql($"UPDATE \"{mt}\" SET \"BalanceEffect\" = -50 WHERE \"MovementType\" = @t", new { t = S.MoveIn });   // inbound with a negative effect for a positive base quantity
        Assert.Contains(Inv.IntegrityCheck(_admin).Problems, p => p.Contains("أثر"));
    }

    // ------------------------------------------------------------------ compound business scenarios
    [Fact]
    public void A15_Same_Item_Repeated_With_Several_Units_In_One_Document()
    {
        var (pcs, box, item, a, _) = Basic();
        var d = Doc(S.TypeIn, a); Line(d, item, pcs, 5); Line(d, item, box, 2); Line(d, item, pcs, -1); Line(d, item, box, 0);
        Flow(d);
        Assert.Equal(28m, Bal(item, a));   // 5 + 24 − 1 + 0
        Assert.Equal(3, Count(S.StockMovements));
    }

    [Fact]
    public void A16_Transfer_In_Another_Unit_And_Its_Reversal_Keep_Both_Legs_Equal()
    {
        var (pcs, box, item, a, b) = Basic();
        Posted(S.TypeIn, a, item, pcs, 30);
        var t = Doc(S.TypeTransfer, src: a, dst: b); Line(t, item, box, 2); Flow(t);
        Assert.Equal(6m, Bal(item, a)); Assert.Equal(24m, Bal(item, b));
        Inv.Reverse(_admin, t, "تحويل خاطئ");
        Assert.Equal(30m, Bal(item, a)); Assert.Equal(0m, Bal(item, b));
        Assert.Equal(5, Count(S.StockMovements));                       // 1 inbound + 2 legs + 2 reversals, nothing deleted
        Assert.Equal(2, Count(S.StockMovements, "\"ReversalOfMovementID\" IS NOT NULL"));
        Assert.True(Inv.IntegrityCheck(_admin).Healthy);
    }

    [Fact]
    public void A17_Count_With_Positive_And_Negative_Differences()
    {
        var (pcs, _, item, a, _) = Basic();
        var item2 = Item("B2", pcs); ItemUnit(item2, pcs, 1, true);
        Posted(S.TypeIn, a, item, pcs, 10); Posted(S.TypeIn, a, item2, pcs, 10);
        var cnt = Save(S.StockCounts, new() { ["WarehouseID"] = a, ["CountDate"] = "2026-02-05" });
        Inv.LoadCount(_admin, cnt);
        using (var c = _sys.Context.Db.Open())
            foreach (var (id, it) in c.Query<(long, long)>($"SELECT \"id\", \"ItemID\" FROM \"{T(S.StockCountLines).Name}\"").ToList())
                Save(S.StockCountLines, new() { ["ActualQuantity"] = it == item ? 13d : 6.5d }, id: id);
        Inv.SubmitCount(_admin, cnt); Inv.ApproveCount(_admin, cnt);
        Assert.Equal(10m, Bal(item, a));
        var adj = Inv.AdjustFromCount(_admin, cnt); Flow(adj);
        Assert.Equal(13m, Bal(item, a)); Assert.Equal(6.5m, Bal(item2, a));
        Assert.Equal(S.CountAdjusted, Values.Text(Inv.Count(cnt)["Status"]));
    }

    [Fact]
    public void A18_Decimal_Precision_And_Rounding_Policy()
    {
        var kg = Unit("كغ"); var g = Unit("غرام"); var ton = Unit("طن");
        var item = Item("K1", kg); ItemUnit(item, kg, 1, true); ItemUnit(item, g, 0.001); ItemUnit(item, ton, 1000);
        var a = Warehouse("WA");
        var d = Doc(S.TypeIn, a);
        for (var i = 0; i < 10; i++) Line(d, item, kg, 0.1);   // 10 × 0.1 must be exactly 1
        Line(d, item, g, 1);                                   // 0.001 kg
        Line(d, item, ton, 1_000_000);                         // 1e9 kg
        Line(d, item, g, 0.5);                                 // 0.0005 kg → rounds AwayFromZero to 0.001 at 3 decimals
        Flow(d);
        Assert.Equal(1_000_000_001.002m, Bal(item, a));
        Assert.Empty(Inv.Rebuild(_admin, false));
        Settings(decimals: 0);
        var d2 = Doc(S.TypeIn, a); var l = Line(d2, item, kg, 2.5);
        Assert.Equal(3m, Convert.ToDecimal(_sys.Context.Repository.Get(T(S.DocumentLines), l)!["EnteredQuantity"]));
    }

    [Fact]
    public void A19_All_Read_Paths_Agree_With_The_Central_Engine()
    {
        var rnd = new Random(7);
        var pcs = Unit("حبة"); var box = Unit("كرتون");
        var items = Enumerable.Range(1, 6).Select(i => { var it = Item("R" + i, pcs); ItemUnit(it, pcs, 1, true); ItemUnit(it, box, 6); return it; }).ToList();
        var whs = Enumerable.Range(1, 3).Select(i => Warehouse("W" + i)).ToList();
        var posted = new List<long>();
        for (var n = 0; n < 40; n++)
        {
            var kind = n % 5 == 4 ? S.TypeTransfer : n % 3 == 0 ? S.TypeOut : S.TypeIn;
            var w = rnd.Next(3);
            var d = kind == S.TypeTransfer ? Doc(kind, src: whs[w], dst: whs[(w + 1) % 3]) : Doc(kind, whs[w], date: $"2026-0{1 + rnd.Next(6)}-1{rnd.Next(10)}");
            for (var l = 0; l < 3; l++) Line(d, items[rnd.Next(6)], rnd.Next(2) == 0 ? pcs : box, kind == S.TypeTransfer ? rnd.Next(1, 5) : rnd.Next(-3, 9));
            Flow(d); posted.Add(d);
        }
        Inv.Reverse(_admin, posted[3], "x"); Inv.Reverse(_admin, posted[9], "x");
        var bt = T(S.StockBalances);
        var cache = _sys.Records.List(_admin, new RecordQuery { Table = bt, Limit = 1000 }).Rows
            .ToDictionary(r => (Convert.ToInt64(r["ItemID"]), Convert.ToInt64(r["WarehouseID"])), r => Convert.ToDecimal(r["Quantity"]));
        foreach (var it in items)
        {
            foreach (var w in whs)
            {
                var engine = Bal(it, w);
                Assert.Equal(engine, cache.GetValueOrDefault((it, w)));
                Assert.Equal(engine, Inv.ItemCard(_admin, it, w).Closing);
            }
            Assert.Equal(Inv.Balance(it), Inv.ItemCard(_admin, it).Closing);
        }
        var mt = T(S.StockMovements);
        decimal Kpi(string type, string field) => Convert.ToDecimal(_sys.Records.Aggregate(_admin, mt, AggregateKind.Sum, mt.Field(field)!.Id, null, null,
            ConditionNode.Compare("MovementType", CompareOp.In, type)).Sum(g => g.Value));
        var st = Inv.Stats(_admin);
        Assert.Equal(st.Inbound, Kpi(S.MoveIn, "BaseQuantity"));
        Assert.Equal(st.Outbound, Kpi(S.MoveOut, "BaseQuantity"));
        Assert.Equal(st.Transfers, Kpi(S.MoveTransferIn, "BaseQuantity"));
        Assert.Equal(cache.Values.Sum(), st.Inbound - st.Outbound + st.AdjustmentsNet);   // transfers net to zero overall
        Assert.True(Inv.IntegrityCheck(_admin).Healthy);
    }

    // ------------------------------------------------------------------ backup / restore (separate system, never the original)
    [Fact]
    public void A20_Backup_And_Restore_As_New_System_Preserves_Stock_And_Integrity()
    {
        var (pcs, box, item, a, b) = Basic();
        Posted(S.TypeIn, a, item, box, 3);
        var t = Doc(S.TypeTransfer, src: a, dst: b); Line(t, item, pcs, 10); Flow(t);
        var backup = _env.Platform.Backup(_env.PlatformAdmin, _systemId);
        Assert.True(_env.Platform.VerifyBackup(_env.PlatformAdmin, backup.Path).Ok);
        var copyInfo = _env.Platform.RestoreAsNew(_env.PlatformAdmin, backup.Path, "نسخة مستعادة");
        var (copy, copyAdmin) = _env.Open(copyInfo.SystemId);
        Assert.True(copy.Context.Design.Inventory?.Enabled);
        Assert.Equal(26m, copy.Inventory.Balance(item, a)); Assert.Equal(10m, copy.Inventory.Balance(item, b));
        Assert.True(copy.Inventory.IntegrityCheck(copyAdmin).Healthy);
        var d = copy.Records.Save(copyAdmin, copy.Context.Design.Table(S.Documents)!, null, new Dictionary<string, object?> { ["DocumentType"] = S.TypeOut, ["DocumentDate"] = "2026-03-01", ["WarehouseID"] = a }).Id;
        copy.Records.Save(copyAdmin, copy.Context.Design.Table(S.DocumentLines)!, null, new Dictionary<string, object?> { ["DocumentID"] = d, ["ItemID"] = item, ["UnitID"] = pcs, ["EnteredQuantity"] = 6d });
        copy.Inventory.Submit(copyAdmin, d); copy.Inventory.Approve(copyAdmin, d); copy.Inventory.Post(copyAdmin, d);
        Assert.Equal(20m, copy.Inventory.Balance(item, a));
        Assert.Equal(26m, Bal(item, a));   // original untouched
        _env.Close(copy);
    }
}
