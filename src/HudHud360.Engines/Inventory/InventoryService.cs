using System.Globalization;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Security;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Records;
using HudHud360.Security;
using Microsoft.Data.Sqlite;
using S = HudHud360.Domain.Platform.InventorySchema;

namespace HudHud360.Engines.Inventory;

/// <summary>Operational settings read from the «إعدادات المخزون» table (latest active row) with safe defaults.</summary>
public sealed record InventorySettings(bool AllowNegativeStock, int QuantityDecimals, bool RequireApproval, bool EnableAlerts)
{
    public static readonly InventorySettings Default = new(AllowNegativeStock: true, QuantityDecimals: 3, RequireApproval: true, EnableAlerts: true);
}

public sealed record PlannedMovement(long ItemId, long WarehouseId, string MovementType, long? LineId, long? UnitId, decimal Factor, decimal Quantity, decimal BaseQuantity, decimal Effect, string Date, string? Notes, long? ReversalOf = null);

public sealed record PostResult(long DocumentId, string DocumentNumber, IReadOnlyList<long> MovementIds, int SkippedZeroLines);

public sealed record BalanceDifference(long ItemId, long WarehouseId, decimal FromMovements, decimal? Cached)
{
    public decimal Difference => FromMovements - (Cached ?? 0);
}

public sealed record ItemCardRow(long MovementId, string MovementNumber, string Date, string? PostedAt, string MovementType, string? DocumentNumber, long WarehouseId, string WarehouseName,
    decimal Quantity, string? Unit, decimal Factor, decimal In, decimal Out, decimal Balance, bool IsReversal, string? Notes);

public sealed record ItemCard(long ItemId, string ItemName, string? ItemCode, string? BaseUnit, long? WarehouseId, string? WarehouseName, string? From, string? To,
    decimal Opening, IReadOnlyList<ItemCardRow> Rows, decimal TotalIn, decimal TotalOut, decimal Closing);

public sealed record InventoryStats(decimal Inbound, decimal Outbound, decimal Transfers, decimal AdjustmentsNet, long PendingDocuments, long NegativeBalances, long OpenAlerts);

public sealed class IntegrityReport
{
    public List<string> Problems { get; } = [];
    public List<string> Checks { get; } = [];
    public List<BalanceDifference> BalanceDifferences { get; set; } = [];
    public bool Healthy => Problems.Count == 0;
}

/// <summary>
/// Central warehouse engine. Balances start at zero and are derived only from posted <c>StockMovements</c>
/// (the source of truth); <c>StockBalances</c> is a cache maintained in the same transaction and can be rebuilt.
/// Every operation runs in ONE SQLite transaction (claim → validate → movements → cache → audit) and checks
/// fine-grained permissions itself, so the rules hold for every caller (UI, actions, automation, plugins, tests).
/// </summary>
public sealed class InventoryService
{
    public const string Source = "محرك المخزون";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly SystemServices _sys;

    public InventoryService(SystemServices sys) => _sys = sys;

    private System.SystemContext Ctx => _sys.Context;
    public bool Enabled => Ctx.Design.Inventory?.Enabled == true;

    public TableDef Table(string name) =>
        (Enabled ? Ctx.Design.Table(name) : null) ?? throw new HudHudException(ErrorCategory.NotFound, Enabled ? $"جدول المخزون «{name}» غير موجود." : "هذا النظام لا يحتوي وحدة المخازن.");

    // ================================================================== permissions
    /// <summary>Inventory keys are deny-by-default: only the system administrator, the platform owner or an explicit grant.</summary>
    public static bool Has(UserSession s, string key) =>
        !s.IsRevoked && (s.IsAdmin || s.IsPlatformAdmin || s.Effective.Actions.TryGetValue(key, out var v) && v);

    public static void Need(UserSession s, string key)
    {
        if (!Has(s, key)) throw s.Deny($"ليست لديك صلاحية «{S.Keys.Names.GetValueOrDefault(key, key)}».");
    }

    private static void NeedTable(UserSession s, TableDef t, TablePermission p) => s.Demand(t.Id, p, t.ToString());

    /// <summary>
    /// Re-reads the account and its roles before every inventory operation, so a disabled account, a deleted user or a withdrawn
    /// permission takes effect at once even on a window that stays open (defense in depth on top of SessionGuard/RevokeLive).
    /// </summary>
    internal UserSession Live(UserSession s)
    {
        if (s.User.Id == "system") return s;
        if (s.IsRevoked) throw s.Deny("الجلسة منتهية.");
        try { return _sys.Users.Refresh(s); }
        catch (HudHudException ex) when (ex is not PermissionDeniedException) { throw s.Deny(ex.Message); }
    }

    /// <summary>
    /// Warehouses the session may work with: the platform record scope of «المخازن» (e.g. field = user attribute). Null = all.
    /// Enforced by the engine on every operation – hiding a warehouse in a list is not protection.
    /// </summary>
    internal HashSet<long>? VisibleWarehouses(UserSession s)
    {
        if (!Enabled || Ctx.Design.Table(S.Warehouses) is not { } wt) return null;
        var filter = s.RecordFilter(wt.Id, fid => wt.Field(fid)?.Name);
        if (filter is null) return null;
        var r = Ctx.Repository.Query(new RecordQuery { Table = wt, SecurityFilter = filter, IncludeArchived = true, IncludeLookups = false, Limit = 1_000_000 }, Ref(s));
        return r.Rows.Select(x => Id(x.GetValueOrDefault("id"))).OfType<long>().ToHashSet();
    }

    internal static bool Visible(HashSet<long>? visible, long? warehouseId) => visible is null || warehouseId is null || visible.Contains(warehouseId.Value);

    internal void NeedWarehouses(UserSession s, HashSet<long>? visible, params long?[] warehouses)
    {
        foreach (var w in warehouses)
            if (!Visible(visible, w))
                throw s.Deny($"ليست لديك صلاحية على المخزن «{Txt(Row(S.Warehouses, w!.Value)?.GetValueOrDefault("Name"))}».");
    }

    private void NeedDocumentWarehouses(UserSession s, Dictionary<string, object?> doc) =>
        NeedWarehouses(s, VisibleWarehouses(s), Id(doc.GetValueOrDefault("WarehouseID")), Id(doc.GetValueOrDefault("SourceWarehouseID")), Id(doc.GetValueOrDefault("DestinationWarehouseID")));

    // ================================================================== settings & numbers
    public InventorySettings Settings()
    {
        var t = Ctx.Design.Table(S.Settings);
        if (t is null) return InventorySettings.Default;
        using var c = Ctx.Db.Open();
        var r = Rows(c, null, $"SELECT * FROM {Q(t.Name)} WHERE \"_archived\" = 0 AND \"_draft\" = 0 ORDER BY \"id\" DESC LIMIT 1").FirstOrDefault();
        if (r is null) return InventorySettings.Default;
        var d = InventorySettings.Default;
        return new InventorySettings(
            r.GetValueOrDefault("AllowNegativeStock") is { } an ? Values.Truthy(an) : d.AllowNegativeStock,
            r.GetValueOrDefault("QuantityDecimals") is { } qd && Values.TryNumber(qd, out var q) ? (int)Math.Clamp(q, 0, 6) : d.QuantityDecimals,
            r.GetValueOrDefault("RequireApproval") is { } ra ? Values.Truthy(ra) : d.RequireApproval,
            r.GetValueOrDefault("EnableAlerts") is { } ea ? Values.Truthy(ea) : d.EnableAlerts);
    }

    /// <summary>Central rounding: every stored and compared quantity goes through here.</summary>
    public static decimal Round(decimal v, int decimals) => Math.Round(v, Math.Clamp(decimals, 0, 6), MidpointRounding.AwayFromZero);

    internal static string DefaultPrefix(string series) => series switch
    {
        S.TypeIn => "IN-", S.TypeOut => "OUT-", S.TypeTransfer => "TRF-", S.TypeAdjust => "ADJ-", "جرد" => "CNT-", _ => "MOV-"
    };

    /// <summary>Next number of a series («وارد», «صادر», «تحويل», «تسوية», «جرد», «حركة»): prefix/padding from «تسلسلات الترقيم», independent of record ids.</summary>
    public string NextNumber(string series, SqliteConnection? c = null, SqliteTransaction? tx = null)
    {
        var (prefix, pad) = NumberFormat(series, c, tx);
        return NextNumber(series, prefix, pad, c, tx);
    }

    private string NextNumber(string series, string prefix, int pad, SqliteConnection? c, SqliteTransaction? tx) =>
        prefix + Ctx.Repository.NextSequence("inv:" + series, c, tx).ToString(Inv).PadLeft(pad, '0');

    private (string Prefix, int Pad) NumberFormat(string series, SqliteConnection? c, SqliteTransaction? tx)
    {
        string prefix = DefaultPrefix(series); var pad = 6;
        if (Ctx.Design.Table(S.NumberSeries) is { } ns)
        {
            var own = c is null;
            var conn = c ?? Ctx.Db.Open();
            try
            {
                var r = Rows(conn, tx, $"SELECT * FROM {Q(ns.Name)} WHERE \"DocumentType\" = @series AND \"_archived\" = 0 ORDER BY \"id\" DESC LIMIT 1", new { series }).FirstOrDefault();
                if (r is not null)
                {
                    if (Values.Text(r.GetValueOrDefault("Prefix")) is { Length: > 0 } p) prefix = p;
                    if (Values.TryNumber(r.GetValueOrDefault("Padding"), out var pd)) pad = (int)Math.Clamp(pd, 1, 12);
                }
            }
            finally { if (own) conn.Dispose(); }
        }
        return (prefix, pad);
    }

    // ================================================================== low-level helpers
    internal static string Q(string name) => Identifiers.Q(name);
    internal static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv);
    internal static string Today() => DateTime.Today.ToString("yyyy-MM-dd", Inv);
    internal static decimal Num(object? v) => Values.TryNumber(v, out var d) ? d : 0m;
    internal static long? Id(object? v) => Values.TryNumber(v, out var d) && d > 0 ? (long)d : null;
    internal static string Txt(object? v) => Values.Text(v);
    internal static string Fmt(decimal d) => d.ToString("0.######", Inv);
    private static UserRef Ref(UserSession s) => new(s.User.Id, s.UserName);

    internal static Dictionary<string, object?> ToDict(object row) =>
        new(((IDictionary<string, object>)row).Select(kv => new KeyValuePair<string, object?>(kv.Key, kv.Value is DBNull ? null : kv.Value)), StringComparer.OrdinalIgnoreCase);

    internal static List<Dictionary<string, object?>> Rows(SqliteConnection c, SqliteTransaction? tx, string sql, object? p = null) =>
        c.Query(sql, p, tx).Select(r => ToDict((object)r)).ToList();

    internal Dictionary<string, object?>? Row(string table, long id, SqliteConnection? c = null, SqliteTransaction? tx = null)
    {
        var t = Table(table);
        if (c is not null) return Rows(c, tx, $"SELECT * FROM {Q(t.Name)} WHERE \"id\" = @id", new { id }).FirstOrDefault();
        using var conn = Ctx.Db.Open();
        return Rows(conn, null, $"SELECT * FROM {Q(t.Name)} WHERE \"id\" = @id", new { id }).FirstOrDefault();
    }

    internal SqliteConnection OpenConnection() => Ctx.Db.Open();

    internal long NextLineNo(SqliteConnection c, long docId) =>
        c.ExecuteScalar<long>($"SELECT COALESCE(MAX(\"LineNo\"), 0) + 1 FROM {Q(Table(S.DocumentLines).Name)} WHERE \"DocumentID\" = @docId", new { docId });

    internal bool ItemIsUsed(long itemId)
    {
        using var c = Ctx.Db.Open();
        return c.ExecuteScalar<long>($"SELECT (SELECT COUNT(*) FROM {Q(Table(S.DocumentLines).Name)} WHERE \"ItemID\" = @itemId) + (SELECT COUNT(*) FROM {Q(Table(S.StockMovements).Name)} WHERE \"ItemID\" = @itemId)", new { itemId }) > 0;
    }

    internal bool WarehouseIsUsed(long warehouseId)
    {
        using var c = Ctx.Db.Open();
        var docs = Q(Table(S.Documents).Name);
        return c.ExecuteScalar<long>($"SELECT (SELECT COUNT(*) FROM {docs} WHERE \"WarehouseID\" = @w OR \"SourceWarehouseID\" = @w OR \"DestinationWarehouseID\" = @w)"
            + $" + (SELECT COUNT(*) FROM {Q(Table(S.StockMovements).Name)} WHERE \"WarehouseID\" = @w) + (SELECT COUNT(*) FROM {Q(Table(S.StockCounts).Name)} WHERE \"WarehouseID\" = @w)", new { w = warehouseId }) > 0;
    }

    internal bool ItemUnitExists(long itemId, long unitId, long? excludeId)
    {
        using var c = Ctx.Db.Open();
        return c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(Table(S.ItemUnits).Name)} WHERE \"ItemID\" = @itemId AND \"UnitID\" = @unitId AND \"id\" <> @ex", new { itemId, unitId, ex = excludeId ?? 0 }) > 0;
    }

    /// <summary>True when <paramref name="categoryId"/> is <paramref name="candidate"/> or one of its ancestors (walks up at most 1000 levels).</summary>
    internal bool IsCategoryAncestor(long categoryId, long candidate)
    {
        var t = Table(S.Categories);
        using var c = Ctx.Db.Open();
        return c.ExecuteScalar<long>($"WITH RECURSIVE up(id, depth) AS (SELECT @candidate, 0 UNION SELECT p.\"ParentCategoryID\", up.depth + 1 FROM up JOIN {Q(t.Name)} p ON p.\"id\" = up.id " +
                                     "WHERE p.\"ParentCategoryID\" IS NOT NULL AND up.depth < 1000) SELECT COUNT(*) FROM up WHERE id = @categoryId", new { candidate, categoryId }) > 0;
    }

    internal bool CountHasLines(long countId)
    {
        using var c = Ctx.Db.Open();
        return c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(Table(S.StockCountLines).Name)} WHERE \"StockCountID\" = @countId", new { countId }) > 0;
    }

    private static int UpdateWhere(SqliteConnection c, SqliteTransaction tx, TableDef t, long id, IReadOnlyDictionary<string, object?> values, UserSession s, string? expectedStatus = null)
    {
        var sets = new List<string>(); var p = new DynamicParameters(); var i = 0;
        foreach (var (k, v) in values)
        {
            var f = t.Field(k) ?? throw new HudHudException(ErrorCategory.Schema, $"الحقل «{k}» غير موجود في «{t}».");
            sets.Add($"{Q(f.Name)} = @p{i}"); p.Add($"@p{i++}", v);
        }
        sets.Add("\"_updated_at\" = @now"); p.Add("@now", Now());
        sets.Add("\"_updated_by\" = @uid"); p.Add("@uid", s.User.Id);
        p.Add("@id", id);
        var where = "\"id\" = @id";
        if (expectedStatus is not null) { where += " AND \"Status\" = @expected"; p.Add("@expected", expectedStatus); }
        return c.Execute($"UPDATE {Q(t.Name)} SET {string.Join(", ", sets)} WHERE {where}", p, tx);
    }

    private T InTransaction<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        using var c = Ctx.Db.Open();
        using var tx = c.BeginTransaction();
        try { var r = work(c, tx); tx.Commit(); return r; }
        catch (SqliteException ex) { tx.Rollback(); throw RecordRepository.Translate(ex); }
        catch { tx.Rollback(); throw; }
    }

    private void Fail(UserSession s, string op, TableDef t, long id, Exception ex) =>
        _sys.Audit.Write(s, op, t.Id, t.Name, id, result: "فشل", source: Source, reason: ex is HudHudException h ? h.Message : ex.GetType().Name);

    private void Publish(UserSession s, TableDef t, long id, Dictionary<string, object?>? old)
    {
        var now = Ctx.Repository.Get(t, id);
        try { _sys.Records.Publish(new RecordEvent(RecordEventKind.Updated, t, id, old, now, s, Source)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(Ctx.Logger, ex, "تعذر إطلاق أحداث ما بعد عملية المخزون"); }
    }

    private static HudHudException Conflict(string m) => new(ErrorCategory.Conflict, m);
    private static HudHudException Invalid(string m) => new(ErrorCategory.Validation, m);

    // ================================================================== document state machine
    public Dictionary<string, object?> Document(long id) => Row(S.Documents, id) ?? throw new HudHudException(ErrorCategory.NotFound, "المستند غير موجود.");

    private static string TypeOf(Dictionary<string, object?> doc) => Txt(doc.GetValueOrDefault("DocumentType"));
    private static string StatusOf(Dictionary<string, object?> doc) => Txt(doc.GetValueOrDefault("Status"));

    /// <summary>Allowed transitions (anything else is refused).</summary>
    public static bool CanTransition(string from, string to, bool requireApproval) => (from, to) switch
    {
        (S.Draft, S.Pending) => true,
        (S.Pending, S.Approved) => true,
        (S.Pending or S.Approved, S.Rejected) => true,
        (S.Rejected, S.Draft) => true,
        (S.Draft or S.Pending or S.Approved or S.Rejected, S.Cancelled) => true,
        (S.Approved, S.Posted) => true,
        (S.Draft, S.Posted) => !requireApproval,
        (S.Posted, S.Reversed) => true,
        _ => false
    };

    private Dictionary<string, object?> Transition(UserSession s, long docId, string to, string operation, IReadOnlyDictionary<string, object?> extra, string? reason,
        Action<UserSession, Dictionary<string, object?>>? authorize = null, Action<SqliteConnection, SqliteTransaction, Dictionary<string, object?>>? inside = null)
    {
        s = Live(s);
        var t = Table(S.Documents);
        var doc = Document(docId);
        var from = StatusOf(doc);
        NeedTable(s, t, TablePermission.View);
        authorize?.Invoke(s, doc);
        NeedDocumentWarehouses(s, doc);
        var settings = Settings();
        if (!CanTransition(from, to, settings.RequireApproval))
            throw Conflict($"لا يمكن {operation} مستند حالته «{from}». الانتقالات المسموحة فقط: مسودة ← بانتظار الاعتماد ← معتمد ← مرحّل، والرفض والإلغاء قبل الترحيل، والعكس بعد الترحيل.");
        try
        {
            InTransaction((c, tx) =>
            {
                var values = new Dictionary<string, object?>(extra) { ["Status"] = to };
                if (UpdateWhere(c, tx, t, docId, values, s, expectedStatus: from) != 1)
                    throw Conflict("تغيّرت حالة المستند أثناء التنفيذ (ربما رحّله مستخدم آخر)؛ لم يُنفَّذ شيء.");
                inside?.Invoke(c, tx, doc);
                _sys.Audit.Write(s, operation, t.Id, t.Name, docId, new Dictionary<string, object?> { ["Status"] = from }, values, source: Source, reason: reason, conn: c, tx: tx);
                return 0;
            });
        }
        catch (HudHudException ex) when (ex is not PermissionDeniedException) { Fail(s, operation, t, docId, ex); throw; }
        Publish(s, t, docId, doc);
        return Document(docId);
    }

    public Dictionary<string, object?> Submit(UserSession s, long docId) =>
        Transition(s, docId, S.Pending, "إرسال للاعتماد", new Dictionary<string, object?> { ["SubmittedBy"] = s.UserName, ["SubmittedAt"] = Now() }, null,
            (u, d) => { Need(u, S.Keys.Submit); Need(u, S.Keys.DocFor(TypeOf(d))); NeedTable(u, Table(S.Documents), TablePermission.Edit); },
            (c, tx, d) => Plan(c, tx, Row(S.Documents, docId, c, tx)!, Settings()));   // a document that cannot be posted cannot be submitted

    public Dictionary<string, object?> Approve(UserSession s, long docId) =>
        Transition(s, docId, S.Approved, "اعتماد مستند", new Dictionary<string, object?> { ["ApprovedBy"] = s.UserName, ["ApprovedAt"] = Now() }, null,
            (u, _) => { Need(u, S.Keys.Approve); NeedTable(u, Table(S.Documents), TablePermission.Approve); },
            (c, tx, d) => Plan(c, tx, Row(S.Documents, docId, c, tx)!, Settings()));

    public Dictionary<string, object?> Reject(UserSession s, long docId, string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw Invalid("سبب الرفض مطلوب.");
        return Transition(s, docId, S.Rejected, "رفض مستند", new Dictionary<string, object?> { ["RejectedBy"] = s.UserName, ["RejectedAt"] = Now(), ["RejectionReason"] = reason.Trim() }, reason,
            (u, _) => { Need(u, S.Keys.Reject); NeedTable(u, Table(S.Documents), TablePermission.Reject); });
    }

    public Dictionary<string, object?> Reopen(UserSession s, long docId) =>
        Transition(s, docId, S.Draft, "إعادة المستند لمسودة", new Dictionary<string, object?>(), null,
            (u, d) => { Need(u, S.Keys.DocFor(TypeOf(d))); NeedTable(u, Table(S.Documents), TablePermission.Edit); });

    public Dictionary<string, object?> Cancel(UserSession s, long docId, string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw Invalid("سبب الإلغاء مطلوب.");
        return Transition(s, docId, S.Cancelled, "إلغاء مستند", new Dictionary<string, object?> { ["CancelledBy"] = s.UserName, ["CancelledAt"] = Now(), ["Reason"] = reason.Trim() }, reason,
            (u, _) => Need(u, S.Keys.Cancel),
            (c, tx, d) =>
            {
                // a cancelled count adjustment releases its count back to draft (reload the book, recount, resubmit) instead of leaving it stuck
                if (TypeOf(d) != S.TypeAdjust || Id(d.GetValueOrDefault("StockCountID")) is not { } countId) return;
                var ct = Table(S.StockCounts);
                var released = c.Execute($"UPDATE {Q(ct.Name)} SET \"Status\" = @draft, \"AdjustmentDocumentID\" = NULL, \"_updated_at\" = @now, \"_updated_by\" = @uid " +
                                         "WHERE \"id\" = @countId AND \"AdjustmentDocumentID\" = @docId AND \"Status\" = @approved",
                    new { draft = S.CountDraft, approved = S.CountApproved, now = Now(), uid = s.User.Id, countId, docId }, tx);
                if (released == 1)
                    _sys.Audit.Write(s, "إعادة الجرد لمسودة", ct.Id, ct.Name, countId, new Dictionary<string, object?> { ["Status"] = S.CountApproved, ["AdjustmentDocumentID"] = docId },
                        new Dictionary<string, object?> { ["Status"] = S.CountDraft, ["AdjustmentDocumentID"] = null }, source: Source, reason: "أُلغيت تسوية الجرد: " + reason.Trim(), conn: c, tx: tx);
            });
    }

    // ================================================================== posting
    /// <summary>Validates a document and computes its movements (no writes). Throws a validation error listing every problem.</summary>
    internal List<PlannedMovement> Plan(SqliteConnection c, SqliteTransaction? tx, Dictionary<string, object?> doc, InventorySettings set)
    {
        var errors = new List<string>();
        var type = TypeOf(doc);
        var docId = Id(doc["id"])!.Value;
        var date = Values.TryDate(doc.GetValueOrDefault("DocumentDate"), out var dd) ? dd.ToString("yyyy-MM-dd", Inv) : null;
        if (date is null) errors.Add("تاريخ المستند مطلوب.");
        if (!S.DocumentTypes.Contains(type)) errors.Add($"نوع المستند «{type}» غير معروف.");
        long? wh = Id(doc.GetValueOrDefault("WarehouseID")), src = Id(doc.GetValueOrDefault("SourceWarehouseID")), dst = Id(doc.GetValueOrDefault("DestinationWarehouseID"));
        void ActiveWarehouse(long? w, string label)
        {
            if (w is null) { errors.Add($"{label} مطلوب."); return; }
            var r = Row(S.Warehouses, w.Value, c, tx);
            if (r is null) errors.Add($"{label} غير موجود.");
            else if (!Values.Truthy(r.GetValueOrDefault("IsActive"))) errors.Add($"{label} «{Txt(r.GetValueOrDefault("Name"))}» غير نشط.");
        }
        if (type == S.TypeTransfer)
        {
            ActiveWarehouse(src, "المخزن المصدر"); ActiveWarehouse(dst, "المخزن الوجهة");
            if (src is not null && src == dst) errors.Add("لا يجوز أن يكون المخزن المصدر هو نفسه المخزن الوجهة.");
        }
        else ActiveWarehouse(wh, "المخزن");

        var lt = Table(S.DocumentLines);
        var lines = Rows(c, tx, $"SELECT * FROM {Q(lt.Name)} WHERE \"DocumentID\" = @docId ORDER BY \"LineNo\", \"id\"", new { docId });
        if (lines.Count == 0) errors.Add("المستند بلا بنود.");
        var plan = new List<PlannedMovement>();
        var items = new Dictionary<long, Dictionary<string, object?>?>();          // per-document caches: a repeated item/unit is read once
        var factors = new Dictionary<(long, long), (decimal? F, string? E)>();
        foreach (var l in lines)
        {
            var lineNo = Txt(l.GetValueOrDefault("LineNo")); var label = "البند " + (lineNo.Length > 0 ? lineNo : Txt(l["id"]));
            var itemId = Id(l.GetValueOrDefault("ItemID")); var unitId = Id(l.GetValueOrDefault("UnitID"));
            if (itemId is null) { errors.Add($"{label}: الصنف مطلوب."); continue; }
            if (!items.TryGetValue(itemId.Value, out var item)) items[itemId.Value] = item = Row(S.Items, itemId.Value, c, tx);
            if (item is null) { errors.Add($"{label}: الصنف غير موجود."); continue; }
            if (!Values.Truthy(item.GetValueOrDefault("IsActive"))) errors.Add($"{label}: الصنف «{Txt(item["Name"])}» غير نشط.");
            if (unitId is null) { errors.Add($"{label}: الوحدة مطلوبة."); continue; }
            if (!factors.TryGetValue((itemId.Value, unitId.Value), out var fe)) factors[(itemId.Value, unitId.Value)] = fe = (UnitFactor(c, tx, item, unitId.Value, out var ue), ue);
            var (expected, unitError) = fe;
            if (unitError is not null) { errors.Add($"{label}: {unitError}"); continue; }
            // the factor stored on the line at entry time is authoritative (historical factors are preserved)
            var factor = Values.TryNumber(l.GetValueOrDefault("ConversionFactor"), out var lf) && lf > 0 ? lf : expected!.Value;
            if (factor <= 0) { errors.Add($"{label}: معامل التحويل يجب أن يكون أكبر من صفر."); continue; }
            if (!Values.TryNumber(l.GetValueOrDefault("EnteredQuantity"), out var qty)) { errors.Add($"{label}: الكمية مطلوبة."); continue; }
            qty = Round(qty, set.QuantityDecimals);
            var baseQty = Round(qty * factor, set.QuantityDecimals);
            var lineId = Id(l["id"]); var notes = Txt(l.GetValueOrDefault("Notes"));
            switch (type)
            {
                case S.TypeTransfer:
                    if (qty <= 0) { errors.Add($"{label}: كمية التحويل يجب أن تكون أكبر من صفر."); continue; }
                    if (src is null || dst is null || src == dst) continue;
                    plan.Add(new(itemId.Value, src.Value, S.MoveTransferOut, lineId, unitId, factor, qty, baseQty, -baseQty, date ?? "", notes));
                    plan.Add(new(itemId.Value, dst.Value, S.MoveTransferIn, lineId, unitId, factor, qty, baseQty, baseQty, date ?? "", notes));
                    break;
                default:
                    if (qty == 0 || wh is null) continue;   // zero quantity has no effect
                    var (mt, eff) = type switch { S.TypeIn => (S.MoveIn, baseQty), S.TypeOut => (S.MoveOut, -baseQty), _ => (S.MoveAdjust, baseQty) };
                    plan.Add(new(itemId.Value, wh.Value, mt, lineId, unitId, factor, qty, baseQty, eff, date ?? "", notes));
                    break;
            }
        }
        if (errors.Count > 0) throw Invalid("المستند غير صالح للترحيل:\n• " + string.Join("\n• ", errors));
        return plan;
    }

    /// <summary>Factor of <paramref name="unitId"/> for an item: 1 for the base unit, otherwise the active ItemUnits row.</summary>
    internal decimal? UnitFactor(SqliteConnection c, SqliteTransaction? tx, Dictionary<string, object?> item, long unitId, out string? error)
    {
        error = null;
        var itemId = Id(item["id"])!.Value;
        var iu = Table(S.ItemUnits);
        var row = Rows(c, tx, $"SELECT * FROM {Q(iu.Name)} WHERE \"ItemID\" = @itemId AND \"UnitID\" = @unitId AND \"_archived\" = 0 ORDER BY \"id\" LIMIT 1", new { itemId, unitId }).FirstOrDefault();
        if (Id(item.GetValueOrDefault("BaseUnitID")) == unitId)
        {
            if (row is not null && Num(row.GetValueOrDefault("ConversionFactor")) != 1m) { error = "معامل الوحدة الأساسية يجب أن يساوي ١."; return null; }
            return 1m;
        }
        if (row is null) { error = "الوحدة غير معرّفة لهذا الصنف (أضفها في وحدات الصنف مع معامل التحويل)."; return null; }
        if (!Values.Truthy(row.GetValueOrDefault("IsActive"))) { error = "وحدة الصنف غير نشطة."; return null; }
        var f = Num(row.GetValueOrDefault("ConversionFactor"));
        if (f <= 0) { error = "معامل التحويل يجب أن يكون أكبر من صفر."; return null; }
        return f;
    }

    /// <summary>Sum of effects of posted movements for one item in one warehouse (source of truth), inside the caller's transaction.</summary>
    public decimal BalanceFromMovements(SqliteConnection c, SqliteTransaction? tx, long itemId, long warehouseId, int decimals)
    {
        // aggregated by SQLite over the (ItemID, WarehouseID, MovementDate) index – no rows are shipped to the application
        var mt = Table(S.StockMovements);
        return Round(Dec(c.ExecuteScalar<double>($"SELECT TOTAL(\"BalanceEffect\") FROM {Q(mt.Name)} WHERE \"ItemID\" = @itemId AND \"WarehouseID\" = @warehouseId", new { itemId, warehouseId }, tx)), decimals);
    }

    /// <summary>Balances of every item that has movements in one warehouse (item → balance), from the movements.</summary>
    internal Dictionary<long, decimal> WarehouseBalances(SqliteConnection c, SqliteTransaction? tx, long warehouseId, int decimals) =>
        c.Query<(long ItemId, double Total)>($"SELECT \"ItemID\", TOTAL(\"BalanceEffect\") FROM {Q(Table(S.StockMovements).Name)} WHERE \"WarehouseID\" = @warehouseId AND \"ItemID\" IS NOT NULL GROUP BY \"ItemID\"",
            new { warehouseId }, tx).ToDictionary(r => r.ItemId, r => Round(Dec(r.Total), decimals));

    /// <summary>REAL → decimal without binary noise (15 significant digits, the precision SQLite stores).</summary>
    internal static decimal Dec(double v) => double.IsFinite(v) ? (decimal)v : 0m;

    public decimal Balance(long itemId, long warehouseId)
    {
        using var c = Ctx.Db.Open();
        return BalanceFromMovements(c, null, itemId, warehouseId, Settings().QuantityDecimals);
    }

    /// <summary>Balance of an item over all warehouses.</summary>
    public decimal Balance(long itemId)
    {
        var mt = Table(S.StockMovements);
        var decimals = Settings().QuantityDecimals;
        using var c = Ctx.Db.Open();
        return Round(Dec(c.ExecuteScalar<double>($"SELECT TOTAL(\"BalanceEffect\") FROM {Q(mt.Name)} WHERE \"ItemID\" = @itemId", new { itemId })), decimals);
    }

    public PostResult Post(UserSession s, long docId) => _sys.Engine.Invoke("inventory",s,()=>PostCore(s,docId));
    private PostResult PostCore(UserSession s, long docId)
    {
        s = Live(s);
        var t = Table(S.Documents);
        var doc = Document(docId);
        var type = TypeOf(doc); var from = StatusOf(doc);
        NeedTable(s, t, TablePermission.View);
        Need(s, S.Keys.PostFor(type));
        NeedDocumentWarehouses(s, doc);
        var set = Settings();
        if (!CanTransition(from, S.Posted, set.RequireApproval))
            throw Conflict(from == S.Posted || from == S.Reversed ? "المستند مرحّل مسبقاً؛ لا يمكن ترحيله مرة أخرى."
                : set.RequireApproval && from != S.Approved ? $"لا يمكن ترحيل مستند حالته «{from}»؛ يجب اعتماده أولاً." : $"لا يمكن ترحيل مستند حالته «{from}».");
        var ids = new List<long>(); var skipped = 0; string number = Txt(doc.GetValueOrDefault("DocumentNumber"));
        var affected = new Dictionary<(long, long), decimal>();
        try
        {
            InTransaction((c, tx) =>
            {
                var now = Now();
                var claim = new Dictionary<string, object?> { ["Status"] = S.Posted, ["PostedBy"] = s.UserName, ["PostedAt"] = now };
                if (UpdateWhere(c, tx, t, docId, claim, s, expectedStatus: from) != 1)
                    throw Conflict("تغيّرت حالة المستند أثناء التنفيذ (ربما رُحّل للتو)؛ لم يُرحَّل مرة ثانية.");
                var fresh = Row(S.Documents, docId, c, tx)!;
                var plan = Plan(c, tx, fresh, set);
                if (type == S.TypeAdjust && Id(fresh.GetValueOrDefault("StockCountID")) is { } stockCountId) StaleCountGuard(c, tx, fresh, stockCountId, plan);
                var lineCount = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(Table(S.DocumentLines).Name)} WHERE \"DocumentID\" = @docId", new { docId }, tx);
                skipped = (int)lineCount - plan.Select(p => p.LineId).Distinct().Count();
                ids.AddRange(Apply(c, tx, s, set, fresh, plan, now, affected));
                if (type == S.TypeAdjust)
                {
                    var adj = Table(S.StockAdjustments);
                    var countId = Id(fresh.GetValueOrDefault("StockCountID"));
                    Ctx.Repository.Insert(adj, new Dictionary<string, object?>
                    {
                        ["DocumentID"] = docId, ["StockCountID"] = countId, ["Reason"] = Txt(fresh.GetValueOrDefault("Reason")) is { Length: > 0 } rs ? rs : "تسوية",
                        ["PostedAt"] = now, ["PostedBy"] = s.UserName,
                    }.Where(kv => adj.Field(kv.Key) is not null).ToDictionary(kv => kv.Key, kv => kv.Value), Ref(s), c, tx);
                    if (countId is not null)
                        UpdateWhere(c, tx, Table(S.StockCounts), countId.Value, new Dictionary<string, object?> { ["Status"] = S.CountAdjusted }, s);
                }
                _sys.Audit.Write(s, "ترحيل مستند", t.Id, t.Name, docId, new Dictionary<string, object?> { ["Status"] = from },
                    new Dictionary<string, object?> { ["Status"] = S.Posted, ["PostedBy"] = s.UserName, ["PostedAt"] = now, ["Movements"] = ids.Count }, source: Source, conn: c, tx: tx);
                if (set.EnableAlerts) EvaluateAlerts(c, tx, s, set, affected);
                return 0;
            });
        }
        catch (HudHudException ex) when (ex is not PermissionDeniedException) { Fail(s, "ترحيل مستند", t, docId, ex); throw; }
        Publish(s, t, docId, doc);
        return new PostResult(docId, number, ids, Math.Max(0, skipped));
    }

    /// <summary>
    /// Approved rule (1.5.1): a count adjustment is refused when another count adjustment for the same warehouse touched one of its items
    /// after this count's book balance was loaded – its differences were computed on an outdated book and would be applied twice.
    /// Ordinary movements after the count do not block (the difference is relative to the count moment).
    /// </summary>
    private void StaleCountGuard(SqliteConnection c, SqliteTransaction tx, Dictionary<string, object?> doc, long countId, List<PlannedMovement> plan)
    {
        var snapshot = Txt(Row(S.StockCounts, countId, c, tx)?.GetValueOrDefault("SnapshotAt"));
        var items = plan.Select(p => p.ItemId).Distinct().ToList();
        if (snapshot.Length == 0 || items.Count == 0 || Id(doc.GetValueOrDefault("WarehouseID")) is not { } wh) return;
        var stale = c.Query<string>($"SELECT DISTINCT i.\"Name\" FROM {Q(Table(S.StockMovements).Name)} m JOIN {Q(Table(S.Documents).Name)} d ON d.\"id\" = m.\"DocumentID\" " +
                                    $"JOIN {Q(Table(S.Items).Name)} i ON i.\"id\" = m.\"ItemID\" WHERE d.\"DocumentType\" = @adj AND d.\"StockCountID\" IS NOT NULL AND d.\"StockCountID\" <> @countId " +
                                    $"AND m.\"WarehouseID\" = @wh AND m.\"PostedAt\" >= @snapshot AND m.\"ItemID\" IN ({string.Join(",", items)}) LIMIT 20",
            new { adj = S.TypeAdjust, countId, wh, snapshot }, tx).ToList();
        if (stale.Count > 0)
            throw Conflict("لا يمكن ترحيل تسوية الجرد: رُحّلت تسوية جرد آخر لنفس المخزن بعد تحميل الرصيد الدفتري لهذا الجرد، فالفروق محسوبة على رصيد قديم وسيُطبَّق الفرق مرتين.\n" +
                           "الأصناف: " + string.Join("، ", stale) + "\nألغِ هذه التسوية (يعود الجرد إلى مسودة)، ثم أعد تحميل الرصيد الدفتري وأدخل الكميات الفعلية وأرسله للاعتماد.");
    }

    /// <summary>
    /// Writes planned movements + balance cache inside the transaction; enforces the negative-stock setting. The truth is always the
    /// sum of the movements (read inside the same write transaction); the cache row of each item/warehouse is written once per
    /// operation with the final value. <paramref name="affected"/> receives the final balance of every touched item/warehouse.
    /// </summary>
    private List<long> Apply(SqliteConnection c, SqliteTransaction tx, UserSession s, InventorySettings set, Dictionary<string, object?> doc, List<PlannedMovement> plan, string now, Dictionary<(long, long), decimal> affected)
    {
        var mt = Table(S.StockMovements); var bt = Table(S.StockBalances);
        var docId = Id(doc["id"]);
        var truth = new Dictionary<(long, long), decimal>();
        foreach (var key in plan.Select(p => (p.ItemId, p.WarehouseId)).Distinct())
            truth[key] = BalanceFromMovements(c, tx, key.ItemId, key.WarehouseId, set.QuantityDecimals);
        if (!set.AllowNegativeStock)
        {
            var problems = new List<string>();
            foreach (var g in plan.GroupBy(p => (p.ItemId, p.WarehouseId)))
            {
                var after = Round(truth[g.Key] + g.Sum(p => p.Effect), set.QuantityDecimals);
                if (after < 0)
                {
                    var item = Row(S.Items, g.Key.ItemId, c, tx); var wh = Row(S.Warehouses, g.Key.WarehouseId, c, tx);
                    problems.Add($"الصنف «{Txt(item?.GetValueOrDefault("Name"))}» في المخزن «{Txt(wh?.GetValueOrDefault("Name"))}»: الرصيد الحالي {Fmt(truth[g.Key])} والرصيد بعد العملية {Fmt(after)}.");
                }
            }
            if (problems.Count > 0)
                throw Invalid("الإعدادات تمنع الرصيد السالب؛ لم يُنفَّذ شيء:\n• " + string.Join("\n• ", problems));
        }
        var ids = new List<long>();
        var (prefix, pad) = NumberFormat("حركة", c, tx);
        var last = new Dictionary<(long, long), long>();
        foreach (var p in plan)
        {
            var values = new Dictionary<string, object?>
            {
                ["MovementNumber"] = NextNumber("حركة", prefix, pad, c, tx), ["DocumentID"] = docId, ["DocumentLineID"] = p.LineId, ["ItemID"] = p.ItemId, ["WarehouseID"] = p.WarehouseId,
                ["MovementType"] = p.MovementType, ["Quantity"] = (double)p.Quantity, ["UnitID"] = p.UnitId, ["ConversionFactor"] = (double)p.Factor,
                ["BaseQuantity"] = (double)p.BaseQuantity, ["BalanceEffect"] = (double)p.Effect, ["MovementDate"] = p.Date, ["PostedAt"] = now, ["PostedBy"] = s.UserName,
                ["ReversalOfMovementID"] = p.ReversalOf, ["IsReversal"] = p.ReversalOf is null ? 0L : 1L, ["Notes"] = p.Notes,
            };
            var id = Ctx.Repository.Insert(mt, values, Ref(s), c, tx);
            ids.Add(id);
            var key = (p.ItemId, p.WarehouseId);
            truth[key] = Round(truth[key] + p.Effect, set.QuantityDecimals);
            last[key] = id;
        }
        foreach (var (key, lastId) in last)
        {
            affected[key] = truth[key];
            var bv = new Dictionary<string, object?> { ["Quantity"] = (double)truth[key], ["LastMovementID"] = lastId };
            var balId = c.ExecuteScalar<long?>($"SELECT \"id\" FROM {Q(bt.Name)} WHERE \"ItemID\" = @i AND \"WarehouseID\" = @w", new { i = key.Item1, w = key.Item2 }, tx);
            if (balId is null) Ctx.Repository.Insert(bt, new Dictionary<string, object?>(bv) { ["ItemID"] = key.Item1, ["WarehouseID"] = key.Item2 }, Ref(s), c, tx);
            else UpdateWhere(c, tx, bt, balId.Value, bv, s);
        }
        return ids;
    }

    // ================================================================== reversal
    public PostResult Reverse(UserSession s, long docId, string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw Invalid("سبب العكس مطلوب.");
        s = Live(s);
        var t = Table(S.Documents);
        var doc = Document(docId);
        NeedTable(s, t, TablePermission.View);
        Need(s, S.Keys.Reverse);
        NeedDocumentWarehouses(s, doc);
        var from = StatusOf(doc);
        if (from != S.Posted) throw Conflict(from == S.Reversed ? "المستند معكوس مسبقاً." : $"لا يمكن عكس مستند حالته «{from}»؛ العكس للمستندات المرحّلة فقط.");
        var set = Settings(); var ids = new List<long>(); var affected = new Dictionary<(long, long), decimal>();
        try
        {
            InTransaction((c, tx) =>
            {
                var now = Now();
                var values = new Dictionary<string, object?> { ["Status"] = S.Reversed, ["ReversedBy"] = s.UserName, ["ReversedAt"] = now, ["ReversalReason"] = reason.Trim() };
                if (UpdateWhere(c, tx, t, docId, values, s, expectedStatus: S.Posted) != 1) throw Conflict("تغيّرت حالة المستند أثناء التنفيذ؛ لم يُعكس مرتين.");
                var mt = Table(S.StockMovements);
                var originals = Rows(c, tx, $"SELECT * FROM {Q(mt.Name)} m WHERE m.\"DocumentID\" = @docId AND COALESCE(m.\"IsReversal\", 0) = 0 " +
                    $"AND NOT EXISTS (SELECT 1 FROM {Q(mt.Name)} r WHERE r.\"ReversalOfMovementID\" = m.\"id\") ORDER BY m.\"id\"", new { docId });
                var plan = originals.Select(m => new PlannedMovement(Id(m["ItemID"])!.Value, Id(m["WarehouseID"])!.Value, Txt(m["MovementType"]), Id(m.GetValueOrDefault("DocumentLineID")),
                    Id(m.GetValueOrDefault("UnitID")), Num(m.GetValueOrDefault("ConversionFactor")), -Num(m.GetValueOrDefault("Quantity")), -Num(m.GetValueOrDefault("BaseQuantity")),
                    -Num(m.GetValueOrDefault("BalanceEffect")), Today(), "عكس: " + reason.Trim(), Id(m["id"]))).ToList();
                ids.AddRange(Apply(c, tx, s, set, Row(S.Documents, docId, c, tx)!, plan, now, affected));
                if (TypeOf(doc) == S.TypeAdjust && Id(doc.GetValueOrDefault("StockCountID")) is { } countId)
                    UpdateWhere(c, tx, Table(S.StockCounts), countId, new Dictionary<string, object?> { ["Status"] = S.CountApproved, ["AdjustmentDocumentID"] = null }, s);
                _sys.Audit.Write(s, "عكس مستند", t.Id, t.Name, docId, new Dictionary<string, object?> { ["Status"] = S.Posted },
                    new Dictionary<string, object?>(values) { ["Movements"] = ids.Count }, source: Source, reason: reason, conn: c, tx: tx);
                if (set.EnableAlerts) EvaluateAlerts(c, tx, s, set, affected);
                return 0;
            });
        }
        catch (HudHudException ex) when (ex is not PermissionDeniedException) { Fail(s, "عكس مستند", t, docId, ex); throw; }
        Publish(s, t, docId, doc);
        return new PostResult(docId, Txt(doc.GetValueOrDefault("DocumentNumber")), ids, 0);
    }

    // ================================================================== alerts
    /// <summary>Raises/updates/closes alerts for the final balances of an operation (balances come from Apply; rules are loaded once).</summary>
    private void EvaluateAlerts(SqliteConnection c, SqliteTransaction tx, UserSession s, InventorySettings set, IReadOnlyDictionary<(long ItemId, long WarehouseId), decimal> balances)
    {
        var at = Ctx.Design.Table(S.Alerts); if (at is null || balances.Count == 0) return;
        var rules = Ctx.Design.Table(S.AlertRules) is { } rt
            ? Rows(c, tx, $"SELECT \"ItemID\", \"WarehouseID\", \"Threshold\", \"id\" FROM {Q(rt.Name)} WHERE \"AlertType\" = @type AND COALESCE(\"IsActive\", 0) = 1 AND \"_archived\" = 0", new { type = S.AlertReorder })
            : [];
        var whNames = new Dictionary<long, string>();
        foreach (var ((itemId, whId), bal) in balances)
        {
            var item = Row(S.Items, itemId, c, tx);
            decimal threshold = Num(item?.GetValueOrDefault("ReorderLevel"));
            // most specific active rule wins: item+warehouse, then item, then warehouse, then global; newest first (same order as before)
            var rule = rules.Where(r => (Id(r["ItemID"]) is null || Id(r["ItemID"]) == itemId) && (Id(r["WarehouseID"]) is null || Id(r["WarehouseID"]) == whId))
                .OrderBy(r => Id(r["ItemID"]) is null).ThenBy(r => Id(r["WarehouseID"]) is null).ThenByDescending(r => Id(r["id"])).FirstOrDefault();
            if (rule is not null) threshold = Num(rule.GetValueOrDefault("Threshold"));
            string? kind = bal < 0 ? S.AlertNegative : threshold > 0 && bal < threshold ? S.AlertReorder : null;
            // close open alerts that no longer apply
            var open = Rows(c, tx, $"SELECT * FROM {Q(at.Name)} WHERE \"ItemID\" = @itemId AND \"WarehouseID\" = @whId AND \"Status\" = @st", new { itemId, whId, st = S.AlertNew });
            foreach (var o in open.Where(o => Txt(o["AlertType"]) != kind))
                UpdateWhere(c, tx, at, Id(o["id"])!.Value, new Dictionary<string, object?> { ["Status"] = S.AlertClosed, ["Quantity"] = (double)bal }, s);
            if (kind is null) continue;
            if (!whNames.TryGetValue(whId, out var whName)) whNames[whId] = whName = Txt(Row(S.Warehouses, whId, c, tx)?.GetValueOrDefault("Name"));
            var msg = kind == S.AlertNegative
                ? $"رصيد الصنف «{Txt(item?.GetValueOrDefault("Name"))}» في «{whName}» سالب: {Fmt(bal)}"
                : $"رصيد الصنف «{Txt(item?.GetValueOrDefault("Name"))}» في «{whName}» ({Fmt(bal)}) أقل من حد إعادة الطلب ({Fmt(threshold)})";
            var same = open.FirstOrDefault(o => Txt(o["AlertType"]) == kind);
            var v = new Dictionary<string, object?> { ["Quantity"] = (double)bal, ["Threshold"] = (double)threshold, ["Message"] = msg, ["RaisedAt"] = Now() };
            if (same is not null) UpdateWhere(c, tx, at, Id(same["id"])!.Value, v, s);
            else Ctx.Repository.Insert(at, new Dictionary<string, object?>(v) { ["AlertType"] = kind, ["ItemID"] = itemId, ["WarehouseID"] = whId, ["Status"] = S.AlertNew }, Ref(s), c, tx);
        }
    }

    // ================================================================== stock counts
    public Dictionary<string, object?> Count(long id) => Row(S.StockCounts, id) ?? throw new HudHudException(ErrorCategory.NotFound, "الجرد غير موجود.");

    /// <summary>Fills book quantities (current balances) for every active item of the count warehouse. Does not change balances.</summary>
    public int LoadCount(UserSession s, long countId, bool onlyItemsWithMovements = false)
    {
        s = Live(s);
        Need(s, S.Keys.CountEdit);
        var ct = Table(S.StockCounts); var lt = Table(S.StockCountLines);
        NeedTable(s, lt, TablePermission.Edit);
        var count = Count(countId);
        var status = StatusOf(count);
        if (status is not (S.CountDraft or S.CountRejected)) throw Conflict($"لا يمكن تحميل الرصيد الدفتري لجرد حالته «{status}».");
        var whId = Id(count.GetValueOrDefault("WarehouseID")) ?? throw Invalid("حدد مخزن الجرد أولاً.");
        NeedWarehouses(s, VisibleWarehouses(s), whId);
        var set = Settings(); var n = 0;
        InTransaction((c, tx) =>
        {
            // claim first (write lock + state re-check inside the transaction): a concurrent submit cannot slip in between
            if (UpdateWhere(c, tx, ct, countId, new Dictionary<string, object?> { ["SnapshotAt"] = Now() }, s, expectedStatus: status) != 1)
                throw Conflict("تغيّرت حالة الجرد أثناء التنفيذ؛ لم يُحمَّل شيء.");
            var items = Rows(c, tx, $"SELECT \"id\" FROM {Q(Table(S.Items).Name)} WHERE COALESCE(\"IsActive\", 0) = 1 AND \"_archived\" = 0 ORDER BY \"id\"");
            var existing = Rows(c, tx, $"SELECT * FROM {Q(lt.Name)} WHERE \"StockCountID\" = @countId", new { countId }).ToDictionary(r => Id(r["ItemID"]) ?? 0, r => r);
            var books = WarehouseBalances(c, tx, whId, set.QuantityDecimals);   // one aggregate query instead of one per item
            foreach (var it in items)
            {
                var itemId = Id(it["id"])!.Value;
                var hasMoves = books.TryGetValue(itemId, out var book);
                if (onlyItemsWithMovements && !hasMoves && !existing.ContainsKey(itemId)) continue;
                if (existing.TryGetValue(itemId, out var line))
                {
                    var actual = line.GetValueOrDefault("ActualQuantity");
                    UpdateWhere(c, tx, lt, Id(line["id"])!.Value, new Dictionary<string, object?>
                    {
                        ["BookQuantity"] = (double)book, ["DifferenceQuantity"] = actual is null ? null : (double)Round(Num(actual) - book, set.QuantityDecimals)
                    }, s);
                }
                else Ctx.Repository.Insert(lt, new Dictionary<string, object?> { ["StockCountID"] = countId, ["ItemID"] = itemId, ["BookQuantity"] = (double)book }, Ref(s), c, tx);
                n++;
            }
            _sys.Audit.Write(s, "تحميل الرصيد الدفتري للجرد", ct.Id, ct.Name, countId, newValues: new Dictionary<string, object?> { ["Lines"] = n }, source: Source, conn: c, tx: tx);
            return 0;
        });
        return n;
    }

    private Dictionary<string, object?> CountTransition(UserSession s, long countId, string[] from, string to, string op, Dictionary<string, object?> extra,
        Action<SqliteConnection, SqliteTransaction, Dictionary<string, object?>>? inside = null)
    {
        var ct = Table(S.StockCounts);
        var count = Count(countId);
        var status = StatusOf(count);
        NeedWarehouses(s, VisibleWarehouses(s), Id(count.GetValueOrDefault("WarehouseID")));
        if (!from.Contains(status)) throw Conflict($"لا يمكن {op} لجرد حالته «{status}».");
        try
        {
            InTransaction((c, tx) =>
            {
                var values = new Dictionary<string, object?>(extra) { ["Status"] = to };
                if (UpdateWhere(c, tx, ct, countId, values, s, expectedStatus: status) != 1) throw Conflict("تغيّرت حالة الجرد أثناء التنفيذ.");
                inside?.Invoke(c, tx, count);
                _sys.Audit.Write(s, op, ct.Id, ct.Name, countId, new Dictionary<string, object?> { ["Status"] = status }, values, source: Source, conn: c, tx: tx);
                return 0;
            });
        }
        catch (HudHudException ex) when (ex is not PermissionDeniedException) { Fail(s, op, ct, countId, ex); throw; }
        Publish(s, ct, countId, count);
        return Count(countId);
    }

    public Dictionary<string, object?> SubmitCount(UserSession s, long countId)
    {
        s = Live(s);
        Need(s, S.Keys.CountEdit);
        return CountTransition(s, countId, [S.CountDraft, S.CountRejected], S.CountPending, "إرسال الجرد للاعتماد", [], (c, tx, count) =>
        {
            if (count.GetValueOrDefault("SnapshotAt") is null) throw Invalid("حمّل الرصيد الدفتري قبل إرسال الجرد.");
            var lt = Table(S.StockCountLines);
            var lines = Rows(c, tx, $"SELECT * FROM {Q(lt.Name)} WHERE \"StockCountID\" = @countId", new { countId });
            if (lines.Count == 0) throw Invalid("الجرد بلا بنود.");
            var missing = lines.Count(l => l.GetValueOrDefault("ActualQuantity") is null);
            if (missing > 0) throw Invalid($"أدخل الكمية الفعلية لجميع البنود ({missing} بنداً بلا كمية فعلية).");
        });
    }

    /// <summary>Approving a count records the result only – balances change exclusively when an adjustment is posted.</summary>
    public Dictionary<string, object?> ApproveCount(UserSession s, long countId)
    {
        s = Live(s);
        Need(s, S.Keys.CountApprove);
        NeedTable(s, Table(S.StockCounts), TablePermission.Approve);
        return CountTransition(s, countId, [S.CountPending], S.CountApproved, "اعتماد الجرد", new() { ["ApprovedBy"] = s.UserName, ["ApprovedAt"] = Now() });
    }

    public Dictionary<string, object?> RejectCount(UserSession s, long countId)
    {
        s = Live(s);
        Need(s, S.Keys.CountApprove);
        NeedTable(s, Table(S.StockCounts), TablePermission.Reject);   // same defense in depth as approval (was missing)
        return CountTransition(s, countId, [S.CountPending], S.CountRejected, "رفض الجرد", []);
    }

    /// <summary>Creates a DRAFT adjustment document from the differences of an approved count (posting follows the normal cycle).</summary>
    public long AdjustFromCount(UserSession s, long countId)
    {
        s = Live(s);
        Need(s, S.Keys.DocAdjust);
        var dt = Table(S.Documents); var lt = Table(S.DocumentLines); var ct = Table(S.StockCounts);
        NeedTable(s, dt, TablePermission.Add);
        var count = Count(countId);
        NeedWarehouses(s, VisibleWarehouses(s), Id(count.GetValueOrDefault("WarehouseID")));
        if (StatusOf(count) != S.CountApproved) throw Conflict("تُنشأ التسوية من جرد معتمد فقط.");
        if (Id(count.GetValueOrDefault("AdjustmentDocumentID")) is not null) throw Conflict("أُنشئت تسوية لهذا الجرد مسبقاً.");
        var set = Settings();
        var docId = InTransaction((c, tx) =>
        {
            // claim inside the transaction (the first statement takes the write lock): two clicks/users cannot both create an adjustment
            var claimed = c.Execute($"UPDATE {Q(ct.Name)} SET \"_updated_at\" = @now, \"_updated_by\" = @uid WHERE \"id\" = @countId AND \"Status\" = @st AND \"AdjustmentDocumentID\" IS NULL",
                new { now = Now(), uid = s.User.Id, countId, st = S.CountApproved }, tx);
            if (claimed != 1) throw Conflict("أُنشئت تسوية لهذا الجرد مسبقاً أو تغيّرت حالته؛ لم يُنشأ مستند جديد.");
            var lines = Rows(c, tx, $"SELECT * FROM {Q(Table(S.StockCountLines).Name)} WHERE \"StockCountID\" = @countId ORDER BY \"id\"", new { countId })
                .Where(l => Round(Num(l.GetValueOrDefault("DifferenceQuantity")), set.QuantityDecimals) != 0).ToList();
            if (lines.Count == 0) throw Invalid("لا توجد فروق في هذا الجرد؛ لا حاجة لتسوية.");
            var number = NextNumber(S.TypeAdjust, c, tx);
            var id = Ctx.Repository.Insert(dt, new Dictionary<string, object?>
            {
                ["DocumentNumber"] = number, ["DocumentType"] = S.TypeAdjust, ["DocumentDate"] = Values.TryDate(count.GetValueOrDefault("CountDate"), out var cd) ? cd.ToString("yyyy-MM-dd", Inv) : Today(),
                ["WarehouseID"] = Id(count["WarehouseID"]), ["Status"] = S.Draft, ["Reason"] = "فرق جرد", ["StockCountID"] = countId, ["CreatedByName"] = s.UserName,
                ["Notes"] = $"تسوية آلية من الجرد {Txt(count.GetValueOrDefault("CountNumber"))}",
            }, Ref(s), c, tx);
            var no = 0;
            foreach (var l in lines)
            {
                var itemId = Id(l["ItemID"])!.Value;
                var item = Row(S.Items, itemId, c, tx)!;
                var diff = Round(Num(l["DifferenceQuantity"]), set.QuantityDecimals);
                Ctx.Repository.Insert(lt, new Dictionary<string, object?>
                {
                    ["DocumentID"] = id, ["LineNo"] = (long)++no, ["ItemID"] = itemId, ["ItemType"] = Txt(item.GetValueOrDefault("ItemType")), ["UnitID"] = Id(item.GetValueOrDefault("BaseUnitID")),
                    ["EnteredQuantity"] = (double)diff, ["ConversionFactor"] = 1d, ["BaseQuantity"] = (double)diff, ["Notes"] = "فرق جرد",
                }, Ref(s), c, tx);
            }
            UpdateWhere(c, tx, ct, countId, new Dictionary<string, object?> { ["AdjustmentDocumentID"] = id }, s);
            _sys.Audit.Write(s, "إضافة", dt.Id, dt.Name, id, newValues: new Dictionary<string, object?> { ["DocumentNumber"] = number, ["DocumentType"] = S.TypeAdjust, ["StockCountID"] = countId, ["Lines"] = no },
                source: Source, reason: "تسوية من الجرد", conn: c, tx: tx);
            return id;
        });
        return docId;
    }

    // ================================================================== item card
    /// <summary>
    /// Item card with running balance ordered by MovementDate, then PostedAt, then MovementID. When <paramref name="from"/> is set,
    /// movements before it form the opening balance (so the running balance stays correct for any period).
    /// </summary>
    public ItemCard ItemCard(UserSession s, long itemId, long? warehouseId = null, DateTime? from = null, DateTime? to = null)
    {
        s = Live(s);
        var mt = Table(S.StockMovements); var it = Table(S.Items);
        NeedTable(s, mt, TablePermission.View); NeedTable(s, it, TablePermission.View);
        // a card is a balance: it cannot be produced without the fields that define it
        foreach (var core in new[] { "ItemID", "WarehouseID", "MovementDate", "BalanceEffect" })
            if (mt.Field(core) is { } cf && s.FieldAccessFor(mt.Id, cf.Id) == FieldAccess.Hidden)
                throw s.Deny($"الحقل «{cf}» مخفي عنك في «{mt}»؛ لا يمكن عرض كرت الصنف.");
        bool Shown(string field) => mt.Field(field) is not { } fd || s.FieldAccessFor(mt.Id, fd.Id) != FieldAccess.Hidden;
        var visible = VisibleWarehouses(s);
        NeedWarehouses(s, visible, warehouseId);
        var set = Settings();
        var item = Row(S.Items, itemId) ?? throw new HudHudException(ErrorCategory.NotFound, "الصنف غير موجود.");
        string? f = from?.ToString("yyyy-MM-dd", Inv), tt = to?.ToString("yyyy-MM-dd", Inv);
        var p = new DynamicParameters(new { itemId, warehouseId, f, tt });
        var scope = " WHERE m.\"ItemID\" = @itemId" + (warehouseId is null ? "" : " AND m.\"WarehouseID\" = @warehouseId");
        if (warehouseId is null && visible is not null) scope += visible.Count == 0 ? " AND 1=0" : $" AND m.\"WarehouseID\" IN ({string.Join(",", visible)})";   // ids are longs from the DB
        using var c = Ctx.Db.Open();
        // opening balance and period rows are filtered by SQLite (index ItemID, WarehouseID, MovementDate), not in memory
        var opening = f is null ? 0m : Round(Dec(c.ExecuteScalar<double>($"SELECT TOTAL(m.\"BalanceEffect\") FROM {Q(mt.Name)} m{scope} AND m.\"MovementDate\" < @f", p)), set.QuantityDecimals);
        var sql = $"SELECT m.*, d.\"DocumentNumber\" AS doc_no, w.\"Name\" AS wh_name, u.\"Name\" AS unit_name FROM {Q(mt.Name)} m " +
                  $"LEFT JOIN {Q(Table(S.Documents).Name)} d ON d.\"id\" = m.\"DocumentID\" LEFT JOIN {Q(Table(S.Warehouses).Name)} w ON w.\"id\" = m.\"WarehouseID\" " +
                  $"LEFT JOIN {Q(Table(S.Units).Name)} u ON u.\"id\" = m.\"UnitID\"{scope}" + (f is null ? "" : " AND m.\"MovementDate\" >= @f") + (tt is null ? "" : " AND m.\"MovementDate\" <= @tt") +
                  " ORDER BY m.\"MovementDate\", m.\"PostedAt\", m.\"id\"";
        bool showNo = Shown("MovementNumber"), showQty = Shown("Quantity"), showUnit = Shown("UnitID"), showFactor = Shown("ConversionFactor"), showDoc = Shown("DocumentID"), showNotes = Shown("Notes");
        decimal running = opening, tin = 0, tout = 0;
        var rows = new List<ItemCardRow>();
        foreach (var m in Rows(c, null, sql, p))
        {
            var eff = Round(Num(m.GetValueOrDefault("BalanceEffect")), set.QuantityDecimals);
            decimal @in = eff > 0 ? eff : 0, @out = eff < 0 ? -eff : 0;
            running = Round(running + @in - @out, set.QuantityDecimals);
            tin += @in; tout += @out;
            rows.Add(new ItemCardRow(Id(m["id"])!.Value, showNo ? Txt(m.GetValueOrDefault("MovementNumber")) : "", Txt(m.GetValueOrDefault("MovementDate")), Txt(m.GetValueOrDefault("PostedAt")),
                Txt(m.GetValueOrDefault("MovementType")), showDoc ? Txt(m.GetValueOrDefault("doc_no")) : null, Id(m.GetValueOrDefault("WarehouseID")) ?? 0, Txt(m.GetValueOrDefault("wh_name")),
                showQty ? Num(m.GetValueOrDefault("Quantity")) : 0, showUnit ? Txt(m.GetValueOrDefault("unit_name")) : null, showFactor ? Num(m.GetValueOrDefault("ConversionFactor")) : 0,
                @in, @out, running, Values.Truthy(m.GetValueOrDefault("IsReversal")), showNotes ? Txt(m.GetValueOrDefault("Notes")) : null));
        }
        var baseUnit = Id(item.GetValueOrDefault("BaseUnitID")) is { } bu ? Txt(Row(S.Units, bu)?.GetValueOrDefault("Name")) : null;
        var whName = warehouseId is { } w ? Txt(Row(S.Warehouses, w)?.GetValueOrDefault("Name")) : visible is null ? null : "المخازن المسموح بها لك";
        return new ItemCard(itemId, Txt(item.GetValueOrDefault("Name")), Txt(item.GetValueOrDefault("Code")), baseUnit, warehouseId, whName, f, tt,
            opening, rows, Round(tin, set.QuantityDecimals), Round(tout, set.QuantityDecimals), running);
    }

    /// <summary>Exports (PDF = printable, XLSX, CSV) the item card through the platform renderers. Needs Print (PDF) or Export rights on movements.</summary>
    public string ExportItemCard(UserSession s, ItemCard card, string format, string path)
    {
        s = Live(s);
        var mt = Table(S.StockMovements);
        Need(s, S.Keys.ItemCard);
        NeedTable(s, mt, format.Equals("pdf", StringComparison.OrdinalIgnoreCase) ? TablePermission.Print : TablePermission.Export);
        var exporter = _sys.Exporter ?? throw new HudHudException(ErrorCategory.Unexpected, "خدمة التصدير غير متاحة.");
        var data = new TabularExport
        {
            Title = $"كرت الصنف: {card.ItemName}" + (string.IsNullOrEmpty(card.ItemCode) ? "" : $" ({card.ItemCode})"),
            Subtitle = (card.WarehouseName is null ? "جميع المخازن" : "المخزن: " + card.WarehouseName) + (card.BaseUnit is null ? "" : $" — الوحدة الأساسية: {card.BaseUnit}"),
            FilterDescription = $"الفترة: {card.From ?? "البداية"} – {card.To ?? "اليوم"} • الرصيد الافتتاحي للفترة: {Fmt(card.Opening)}",
            Landscape = true,
        };
        data.Columns.AddRange([("التاريخ", false, 1), ("رقم الحركة", false, 1.1), ("النوع", false, 1), ("المستند", false, 1.1), ("المخزن", false, 1.2),
            ("الكمية", true, 0.8), ("الوحدة", false, 0.8), ("المعامل", true, 0.7), ("وارد", true, 0.9), ("صادر", true, 0.9), ("الرصيد", true, 0.9), ("ملاحظات", false, 1.4)]);
        data.Rows.Add([card.From ?? "", "", "رصيد افتتاحي", "", "", "", "", "", "", "", Fmt(card.Opening), ""]);
        foreach (var r in card.Rows)
            data.Rows.Add([r.Date, r.MovementNumber, r.IsReversal ? r.MovementType + " (عكس)" : r.MovementType, r.DocumentNumber, r.WarehouseName, Fmt(r.Quantity), r.Unit, Fmt(r.Factor),
                r.In == 0 ? "" : Fmt(r.In), r.Out == 0 ? "" : Fmt(r.Out), Fmt(r.Balance), r.Notes]);
        data.Totals = ["الإجمالي", "", "", "", "", "", "", "", Fmt(card.TotalIn), Fmt(card.TotalOut), Fmt(card.Closing), ""];
        var output = exporter.ExportTabular(s, data, format, path);
        _sys.Audit.Write(s, "تصدير كرت صنف", Table(S.Items).Id, S.Items, card.ItemId, newValues: new Dictionary<string, object?> { ["Format"] = format, ["Rows"] = card.Rows.Count }, source: Source);
        return output;
    }

    // ================================================================== maintenance
    /// <summary>Compares the cache with balances recomputed from movements; with <paramref name="apply"/> repairs the cache (audited).</summary>
    public List<BalanceDifference> Rebuild(UserSession s, bool apply)
    {
        s = Live(s);
        Need(s, S.Keys.Maintenance);
        var mt = Table(S.StockMovements); var bt = Table(S.StockBalances);
        var set = Settings();
        return InTransaction((c, tx) =>
        {
            // aggregated by SQLite (one row per item/warehouse) instead of streaming every movement into memory
            var truth = c.Query<(long? ItemId, long? WarehouseId, double Total)>($"SELECT \"ItemID\", \"WarehouseID\", TOTAL(\"BalanceEffect\") FROM {Q(mt.Name)} GROUP BY \"ItemID\", \"WarehouseID\"", transaction: tx)
                .ToDictionary(r => (r.ItemId ?? 0, r.WarehouseId ?? 0), r => Dec(r.Total));
            var cache = Rows(c, tx, $"SELECT \"id\", \"ItemID\", \"WarehouseID\", \"Quantity\" FROM {Q(bt.Name)}")
                .GroupBy(r => (Id(r["ItemID"]) ?? 0, Id(r["WarehouseID"]) ?? 0)).ToDictionary(g => g.Key, g => g.ToList());
            var diffs = new List<BalanceDifference>();
            foreach (var key in truth.Keys.Union(cache.Keys))
            {
                var t = Round(truth.GetValueOrDefault(key), set.QuantityDecimals);
                decimal? cached = cache.TryGetValue(key, out var rows) ? Round(Num(rows[0]["Quantity"]), set.QuantityDecimals) : null;
                var duplicate = rows is { Count: > 1 };
                if (cached == t && !duplicate) continue;
                if (cached is null && t == 0) continue;   // nothing to cache
                diffs.Add(new BalanceDifference(key.Item1, key.Item2, t, cached));
                if (!apply) continue;
                if (rows is not null)
                {
                    foreach (var extra in rows.Skip(1)) c.Execute($"DELETE FROM {Q(bt.Name)} WHERE \"id\" = @id", new { id = Id(extra["id"]) }, tx);
                    UpdateWhere(c, tx, bt, Id(rows[0]["id"])!.Value, new Dictionary<string, object?> { ["Quantity"] = (double)t }, s);
                }
                else Ctx.Repository.Insert(bt, new Dictionary<string, object?> { ["ItemID"] = key.Item1, ["WarehouseID"] = key.Item2, ["Quantity"] = (double)t }, Ref(s), c, tx);
            }
            _sys.Audit.Write(s, apply ? "إعادة احتساب الأرصدة" : "مقارنة الأرصدة", bt.Id, bt.Name, null, newValues: new Dictionary<string, object?> { ["Differences"] = diffs.Count, ["Applied"] = apply },
                source: Source, conn: c, tx: tx);
            return diffs;
        });
    }

    /// <summary>Database integrity, foreign keys, orphan/inconsistent records and cache drift. Read-only.</summary>
    public IntegrityReport IntegrityCheck(UserSession s)
    {
        s = Live(s);
        Need(s, S.Keys.Maintenance);
        var set = Settings();
        var rep = new IntegrityReport();
        var dbIssues = Ctx.Db.CheckIntegrity();
        rep.Checks.Add("فحص سلامة قاعدة البيانات (integrity_check)");
        rep.Problems.AddRange(dbIssues.Select(i => "قاعدة البيانات: " + i));
        var mt = Table(S.StockMovements); var dt = Table(S.Documents); var lt = Table(S.DocumentLines);
        using (var c = Ctx.Db.Open())
        {
            rep.Checks.Add("فحص المفاتيح المرجعية (foreign_key_check)");
            var fk = Rows(c, null, "PRAGMA foreign_key_check");
            rep.Problems.AddRange(fk.Select(r => $"مفتاح مرجعي مكسور في الجدول «{Txt(r.GetValueOrDefault("table"))}» (السجل {Txt(r.GetValueOrDefault("rowid"))}) نحو «{Txt(r.GetValueOrDefault("parent"))}»."));

            rep.Checks.Add("حركات مرتبطة بمستند غير مرحّل");
            foreach (var r in Rows(c, null, $"SELECT m.\"MovementNumber\" AS n, d.\"Status\" AS st FROM {Q(mt.Name)} m LEFT JOIN {Q(dt.Name)} d ON d.\"id\" = m.\"DocumentID\" " +
                                             "WHERE d.\"id\" IS NULL OR d.\"Status\" NOT IN (@p, @r)", new { p = S.Posted, r = S.Reversed }))
                rep.Problems.Add($"الحركة {Txt(r["n"])} مرتبطة بمستند {(r["st"] is null ? "غير موجود" : $"حالته «{Txt(r["st"])}»")}.");

            rep.Checks.Add("مستندات مرحّلة بلا حركات");
            foreach (var r in Rows(c, null, $"SELECT d.\"DocumentNumber\" AS n FROM {Q(dt.Name)} d WHERE d.\"Status\" IN (@p, @r) AND NOT EXISTS (SELECT 1 FROM {Q(mt.Name)} m WHERE m.\"DocumentID\" = d.\"id\") " +
                                             $"AND EXISTS (SELECT 1 FROM {Q(lt.Name)} l WHERE l.\"DocumentID\" = d.\"id\" AND COALESCE(l.\"EnteredQuantity\", 0) <> 0)", new { p = S.Posted, r = S.Reversed }))
                rep.Problems.Add($"المستند {Txt(r["n"])} مرحّل وله بنود غير صفرية لكن بلا حركات.");

            rep.Checks.Add("مستندات معكوسة بحركات غير معكوسة");
            foreach (var r in Rows(c, null, $"SELECT DISTINCT d.\"DocumentNumber\" AS n FROM {Q(dt.Name)} d JOIN {Q(mt.Name)} m ON m.\"DocumentID\" = d.\"id\" AND COALESCE(m.\"IsReversal\", 0) = 0 " +
                                             $"WHERE d.\"Status\" = @r AND NOT EXISTS (SELECT 1 FROM {Q(mt.Name)} x WHERE x.\"ReversalOfMovementID\" = m.\"id\")", new { r = S.Reversed }))
                rep.Problems.Add($"المستند {Txt(r["n"])} معكوس لكن بعض حركاته بلا حركة عكس.");

            rep.Checks.Add("حالات مستندات غير معروفة");
            foreach (var r in Rows(c, null, $"SELECT \"DocumentNumber\" AS n, \"Status\" AS st FROM {Q(dt.Name)}").Where(r => !S.DocumentStatuses.Contains(Txt(r["st"]))))
                rep.Problems.Add($"المستند {Txt(r["n"])} بحالة غير معروفة «{Txt(r["st"])}».");

            rep.Checks.Add("حركات عكس مكررة");
            foreach (var r in Rows(c, null, $"SELECT \"ReversalOfMovementID\" AS m, COUNT(*) AS n FROM {Q(mt.Name)} WHERE \"ReversalOfMovementID\" IS NOT NULL GROUP BY \"ReversalOfMovementID\" HAVING COUNT(*) > 1"))
                rep.Problems.Add($"الحركة رقم {Txt(r["m"])} معكوسة {Txt(r["n"])} مرات.");

            // ---- 1.5.1: invariants of the movement ledger itself (a tampered or half-written ledger is detected, never silently trusted)
            var eps = 0.5 / Math.Pow(10, set.QuantityDecimals);
            var sign = new { tin = S.MoveIn, ttin = S.MoveTransferIn, tadj = S.MoveAdjust, tout = S.MoveOut, ttout = S.MoveTransferOut, eps, dec = set.QuantityDecimals };
            rep.Checks.Add("اتجاه أثر كل حركة على الرصيد حسب نوعها");
            foreach (var r in Rows(c, null, $"SELECT \"MovementNumber\" AS n, \"MovementType\" AS t, \"BaseQuantity\" AS b, \"BalanceEffect\" AS e FROM {Q(mt.Name)} " +
                                             "WHERE (\"MovementType\" IN (@tin, @ttin, @tadj) AND ABS(COALESCE(\"BalanceEffect\", 0) - COALESCE(\"BaseQuantity\", 0)) > @eps) " +
                                             "OR (\"MovementType\" IN (@tout, @ttout) AND ABS(COALESCE(\"BalanceEffect\", 0) + COALESCE(\"BaseQuantity\", 0)) > @eps) " +
                                             "OR \"MovementType\" NOT IN (@tin, @ttin, @tadj, @tout, @ttout) OR \"MovementType\" IS NULL LIMIT 500", sign))
                rep.Problems.Add($"الحركة {Txt(r["n"])} («{Txt(r["t"])}»): أثرها على الرصيد {Txt(r["e"])} لا يطابق نوعها وكميتها الأساسية {Txt(r["b"])}.");

            rep.Checks.Add("الكمية الأساسية = الكمية × معامل التحويل المحفوظ");
            foreach (var r in Rows(c, null, $"SELECT \"MovementNumber\" AS n FROM {Q(mt.Name)} WHERE ABS(COALESCE(\"BaseQuantity\", 0) - ROUND(COALESCE(\"Quantity\", 0) * COALESCE(\"ConversionFactor\", 0), @dec)) > @eps LIMIT 500", sign))
                rep.Problems.Add($"الحركة {Txt(r["n"])}: الكمية الأساسية لا تساوي الكمية × المعامل المحفوظ.");

            rep.Checks.Add("تساوي طرفي كل تحويل (صادر المصدر = وارد الوجهة)");
            foreach (var r in Rows(c, null, $"SELECT d.\"DocumentNumber\" AS n, m.\"DocumentLineID\" AS l, TOTAL(CASE WHEN m.\"MovementType\" = @ttout THEN m.\"BaseQuantity\" END) AS o, " +
                                             $"TOTAL(CASE WHEN m.\"MovementType\" = @ttin THEN m.\"BaseQuantity\" END) AS i, SUM(m.\"MovementType\" = @ttout) AS co, SUM(m.\"MovementType\" = @ttin) AS ci " +
                                             $"FROM {Q(mt.Name)} m LEFT JOIN {Q(dt.Name)} d ON d.\"id\" = m.\"DocumentID\" WHERE m.\"MovementType\" IN (@ttout, @ttin) " +
                                             "GROUP BY m.\"DocumentID\", m.\"DocumentLineID\", COALESCE(m.\"IsReversal\", 0) HAVING co <> ci OR ABS(o - i) > @eps LIMIT 500", sign))
                rep.Problems.Add($"التحويل {Txt(r["n"])} (البند #{Txt(r["l"])}): الطرف الصادر {Txt(r["o"])} لا يساوي الطرف الوارد {Txt(r["i"])}.");

            rep.Checks.Add("حركات العكس مطابقة لعكس الحركة الأصلية");
            foreach (var r in Rows(c, null, $"SELECT x.\"MovementNumber\" AS n, o.\"MovementNumber\" AS o FROM {Q(mt.Name)} x JOIN {Q(mt.Name)} o ON o.\"id\" = x.\"ReversalOfMovementID\" " +
                                             "WHERE ABS(COALESCE(x.\"BalanceEffect\", 0) + COALESCE(o.\"BalanceEffect\", 0)) > @eps OR x.\"ItemID\" IS NOT o.\"ItemID\" OR x.\"WarehouseID\" IS NOT o.\"WarehouseID\" " +
                                             "OR x.\"DocumentID\" IS NOT o.\"DocumentID\" LIMIT 500", sign))
                rep.Problems.Add($"حركة العكس {Txt(r["n"])} لا تطابق عكس الحركة الأصلية {Txt(r["o"])} (الصنف أو المخزن أو المستند أو الكمية).");

            rep.Checks.Add("حركات تطابق صنف بندها ومخزن مستندها");
            foreach (var r in Rows(c, null, $"SELECT m.\"MovementNumber\" AS n FROM {Q(mt.Name)} m JOIN {Q(dt.Name)} d ON d.\"id\" = m.\"DocumentID\" LEFT JOIN {Q(lt.Name)} l ON l.\"id\" = m.\"DocumentLineID\" " +
                                             "WHERE (l.\"id\" IS NOT NULL AND l.\"ItemID\" IS NOT m.\"ItemID\") " +
                                             "OR (m.\"MovementType\" = @ttout AND d.\"SourceWarehouseID\" IS NOT m.\"WarehouseID\") OR (m.\"MovementType\" = @ttin AND d.\"DestinationWarehouseID\" IS NOT m.\"WarehouseID\") " +
                                             "OR (m.\"MovementType\" IN (@tin, @tout, @tadj) AND d.\"WarehouseID\" IS NOT m.\"WarehouseID\") LIMIT 500", sign))
                rep.Problems.Add($"الحركة {Txt(r["n"])} لا تطابق صنف بندها أو مخزن مستندها.");

            rep.Checks.Add("بنود غير صفرية في مستند مرحّل بلا حركة (ترحيل جزئي)");
            foreach (var r in Rows(c, null, $"SELECT d.\"DocumentNumber\" AS n, l.\"LineNo\" AS ln FROM {Q(lt.Name)} l JOIN {Q(dt.Name)} d ON d.\"id\" = l.\"DocumentID\" " +
                                             $"WHERE d.\"Status\" IN (@p, @r) AND COALESCE(l.\"EnteredQuantity\", 0) <> 0 AND NOT EXISTS (SELECT 1 FROM {Q(mt.Name)} m WHERE m.\"DocumentLineID\" = l.\"id\" AND COALESCE(m.\"IsReversal\", 0) = 0) LIMIT 500",
                                             new { p = S.Posted, r = S.Reversed }))
                rep.Problems.Add($"المستند {Txt(r["n"])} مرحّل لكن البند {Txt(r["ln"])} بلا حركة.");

            if (Ctx.Design.Table(S.Categories) is { } cat && cat.Field("ParentCategoryID") is not null)
            {
                rep.Checks.Add("تصنيفات بتسلسل دائري");
                var loops = c.Query<long>($"WITH RECURSIVE walk(start, cur, depth) AS (SELECT \"id\", \"ParentCategoryID\", 1 FROM {Q(cat.Name)} WHERE \"ParentCategoryID\" IS NOT NULL " +
                                          $"UNION ALL SELECT w.start, c.\"ParentCategoryID\", w.depth + 1 FROM walk w JOIN {Q(cat.Name)} c ON c.\"id\" = w.cur WHERE w.cur <> w.start AND w.depth < 1000) " +
                                          "SELECT DISTINCT start FROM walk WHERE cur = start LIMIT 100").ToList();
                rep.Problems.AddRange(loops.Select(id => $"التصنيف #{id} يدخل في تسلسل دائري (أب لنفسه بشكل غير مباشر)."));
            }

            rep.Checks.Add("كميات جرد فعلية سالبة");
            foreach (var r in Rows(c, null, $"SELECT \"StockCountID\" AS n, COUNT(*) AS k FROM {Q(Table(S.StockCountLines).Name)} WHERE \"ActualQuantity\" < 0 GROUP BY \"StockCountID\""))
                rep.Problems.Add($"الجرد #{Txt(r["n"])} فيه {Txt(r["k"])} بنداً بكمية فعلية سالبة.");
        }
        rep.Checks.Add("مطابقة الأرصدة المخزّنة مع الحركات");
        rep.BalanceDifferences = Rebuild(s, apply: false);
        rep.Problems.AddRange(rep.BalanceDifferences.Select(d => $"رصيد مخزّن غير مطابق: الصنف #{d.ItemId} المخزن #{d.WarehouseId}: من الحركات {Fmt(d.FromMovements)} والمخزّن {(d.Cached is null ? "غير موجود" : Fmt(d.Cached.Value))}."));
        _sys.Audit.Write(s, "فحص سلامة المخزون", null, null, null, newValues: new Dictionary<string, object?> { ["Problems"] = rep.Problems.Count }, source: Source);
        return rep;
    }

    // ================================================================== statistics (dashboard semantics)
    /// <summary>Totals in base units for a period/warehouse. Transfers are reported separately and never counted as inbound/outbound.</summary>
    public InventoryStats Stats(UserSession s, DateTime? from = null, DateTime? to = null, long? warehouseId = null)
    {
        s = Live(s);
        var mt = Table(S.StockMovements); var dt = Table(S.Documents);
        NeedTable(s, mt, TablePermission.View);
        var visible = VisibleWarehouses(s);
        NeedWarehouses(s, visible, warehouseId);
        var set = Settings();
        using var c = Ctx.Db.Open();
        var where = "1=1"; var p = new DynamicParameters();
        if (from is not null) { where += " AND \"MovementDate\" >= @f"; p.Add("@f", from.Value.ToString("yyyy-MM-dd", Inv)); }
        if (to is not null) { where += " AND \"MovementDate\" <= @t"; p.Add("@t", to.Value.ToString("yyyy-MM-dd", Inv)); }
        if (warehouseId is not null) { where += " AND \"WarehouseID\" = @w"; p.Add("@w", warehouseId); }
        // warehouse record scope: totals only over the warehouses the user may see (ids are longs read from the DB)
        string In(string col) => visible is null ? "" : visible.Count == 0 ? " AND 1=0" : $" AND {col} IN ({string.Join(",", visible)})";
        if (warehouseId is null) where += In("\"WarehouseID\"");
        var sums = c.Query<(string? Type, double Base, double Effect)>($"SELECT \"MovementType\", TOTAL(\"BaseQuantity\"), TOTAL(\"BalanceEffect\") FROM {Q(mt.Name)} WHERE {where} GROUP BY \"MovementType\"", p)
            .ToDictionary(r => r.Type ?? "", r => (Base: Dec(r.Base), Effect: Dec(r.Effect)));
        decimal Sum(string type, bool effect) => sums.TryGetValue(type, out var v) ? Round(effect ? v.Effect : v.Base, set.QuantityDecimals) : 0m;
        var docScope = warehouseId is null
            ? visible is null ? "" : visible.Count == 0 ? " AND 1=0" : $" AND (\"WarehouseID\" IN ({string.Join(",", visible)}) OR \"SourceWarehouseID\" IN ({string.Join(",", visible)}) OR \"DestinationWarehouseID\" IN ({string.Join(",", visible)}))"
            : " AND (\"WarehouseID\" = @w OR \"SourceWarehouseID\" = @w OR \"DestinationWarehouseID\" = @w)";
        var pending = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(dt.Name)} WHERE \"Status\" = @st" + docScope, new { st = S.Pending, w = warehouseId });
        var whScope = warehouseId is null ? In("\"WarehouseID\"") : " AND \"WarehouseID\" = @w";
        var negative = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(Table(S.StockBalances).Name)} WHERE \"Quantity\" < 0" + whScope, new { w = warehouseId });
        var alerts = Ctx.Design.Table(S.Alerts) is { } at ? c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(at.Name)} WHERE \"Status\" = @st" + whScope, new { st = S.AlertNew, w = warehouseId }) : 0;
        return new InventoryStats(Sum(S.MoveIn, false), Sum(S.MoveOut, false), Sum(S.MoveTransferIn, false), Sum(S.MoveAdjust, true), pending, negative, alerts);
    }
}
