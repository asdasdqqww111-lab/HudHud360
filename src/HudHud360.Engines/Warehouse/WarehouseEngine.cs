using System.Globalization;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Records;
using HudHud360.Security;
using Microsoft.Data.Sqlite;
using S = HudHud360.Domain.Platform.WarehouseSchema;

namespace HudHud360.Engines.Warehouse;

/// <summary>Result of an atomic movement save.</summary>
public sealed record WarehouseSaveResult(long MovementId, string MovementType, decimal InboundQty, decimal OutboundQty, decimal Effect, decimal BalanceAfter);

/// <summary>Result of an atomic movement update (the balance delta between old and new effect).</summary>
public sealed record WarehouseUpdateResult(long MovementId, decimal OldEffect, decimal NewEffect, decimal Delta, decimal BalanceAfter);

/// <summary>A computed balance line for the stock panel (totals derived from movements, balance from the stored item field).</summary>
public sealed record WarehouseBalanceRow(long ItemId, string ItemName, string ItemType, string Unit, decimal InboundTotal, decimal OutboundTotal, decimal Balance, string Notes);

/// <summary>A movement row in an item's history (running balance), ordered by date then id.</summary>
public sealed record WarehouseMovementRow(long Id, string Date, string MovementType, decimal InboundQty, decimal OutboundQty, decimal Effect, decimal BalanceAfter, string? ReceiptRef, string? ReceivedBy, string? Notes, bool Cancelled);

/// <summary>Dashboard aggregates.</summary>
public sealed record WarehouseStats(long InboundCount, long OutboundCount, long ItemsCount, long PositiveCount, long ZeroCount, long NegativeCount, decimal InboundTotal, decimal OutboundTotal);

/// <summary>
/// «هدهد مخزن» warehouse engine: single warehouse, atomic movement saves, stored balance on items.
/// Every save/update/cancel runs in ONE SQLite transaction (insert/update movement + adjust item balance + audit),
/// so a movement and its balance change commit together — never one without the other. Negative balances are allowed.
/// The engine is the only writer of movements and of the stored item balance.
/// </summary>
public sealed class WarehouseEngine
{
    public const string Source = "محرك مخزن هدهد";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly SystemServices _sys;

    public WarehouseEngine(SystemServices sys) => _sys = sys;

    private System.SystemContext Ctx => _sys.Context;
    public bool Enabled => Ctx.Design.Warehouse?.Enabled == true;

    public TableDef Table(string name) =>
        (Enabled ? Ctx.Design.Table(name) : null) ?? throw new HudHudException(ErrorCategory.NotFound, Enabled ? $"جدول المخزن «{name}» غير موجود." : "هذا النظام لا يحتوي وحدة مخزن هدهد.");

    // ------------------------------------------------------------------ field names (internal, fixed)
    private const string FMovementDate = "MovementDate";
    private const string FItemID = "ItemID";
    private const string FItemType = "ItemType";
    private const string FUnit = "Unit";
    private const string FInboundQty = "InboundQty";
    private const string FOutboundQty = "OutboundQty";
    private const string FMovementType = "MovementType";
    private const string FSupplier = "Supplier";
    private const string FRecipient = "Recipient";
    private const string FReceivedBy = "ReceivedBy";
    private const string FReceiptRef = "ReceiptRef";
    private const string FNotes = "Notes";
    private const string FStatus = "Status";
    private const string FName = "Name";
    private const string FIsActive = "IsActive";
    private const string FBalance = "Balance";

    private const int Decimals = 3;

    // ------------------------------------------------------------------ permissions
    public static bool Has(UserSession s, string key) =>
        !s.IsRevoked && (s.IsAdmin || s.IsPlatformAdmin || s.Effective.Actions.TryGetValue(key, out var v) && v);

    public static void Need(UserSession s, string key)
    {
        if (!Has(s, key)) throw s.Deny($"ليست لديك صلاحية «{S.Keys.Names.GetValueOrDefault(key, key)}».");
    }

    internal UserSession Live(UserSession s)
    {
        if (s.User.Id == "system") return s;
        if (s.IsRevoked) throw s.Deny("الجلسة منتهية.");
        try { return _sys.Users.Refresh(s); }
        catch (HudHudException ex) when (ex is not PermissionDeniedException) { throw s.Deny(ex.Message); }
    }

    // ------------------------------------------------------------------ helpers
    private static string Q(string name) => Identifiers.Q(name);
    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv);
    private static decimal Num(object? v) => Values.TryNumber(v, out var d) ? d : 0m;
    private static long? Id(object? v) => Values.TryNumber(v, out var d) && d > 0 ? (long)d : null;
    private static string Txt(object? v) => Values.Text(v);
    private static decimal Dec(double v) => double.IsFinite(v) ? (decimal)v : 0m;
    private static decimal Round(decimal v) => Math.Round(v, Decimals, MidpointRounding.AwayFromZero);
    private static UserRef Ref(UserSession s) => new(s.User.Id, s.UserName);
    private static Dictionary<string, object?> ToDict(object row) =>
        new(((IDictionary<string, object>)row).Select(kv => new KeyValuePair<string, object?>(kv.Key, kv.Value is DBNull ? null : kv.Value)), StringComparer.OrdinalIgnoreCase);
    private static List<Dictionary<string, object?>> Rows(SqliteConnection c, SqliteTransaction? tx, string sql, object? p = null) =>
        c.Query(sql, p, tx).Select(r => ToDict((object)r)).ToList();

    private Dictionary<string, object?>? Row(string table, long id, SqliteConnection? c = null, SqliteTransaction? tx = null)
    {
        var t = Table(table);
        if (c is not null) return Rows(c, tx, $"SELECT * FROM {Q(t.Name)} WHERE \"id\" = @id", new { id }).FirstOrDefault();
        using var conn = Ctx.Db.Open();
        return Rows(conn, null, $"SELECT * FROM {Q(t.Name)} WHERE \"id\" = @id", new { id }).FirstOrDefault();
    }

    private T InTransaction<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        using var c = Ctx.Db.Open();
        using var tx = c.BeginTransaction(deferred: false);
        try { var r = work(c, tx); tx.Commit(); return r; }
        catch (SqliteException ex) { tx.Rollback(); throw RecordRepository.Translate(ex); }
        catch { tx.Rollback(); throw; }
    }

    /// <summary>The signed balance effect of a movement: وارد adds, صادر subtracts.</summary>
    private static decimal Effect(Dictionary<string, object?> m) =>
        Txt(m.GetValueOrDefault(FMovementType)) == S.TypeIn ? Num(m.GetValueOrDefault(FInboundQty)) : -Num(m.GetValueOrDefault(FOutboundQty));

    /// <summary>Normalizes a new/edited movement body: fixes type, zeroes the wrong quantity, validates it, snapshots type/unit.</summary>
    private Dictionary<string, object?> NormalizeMovement(UserSession s, IDictionary<string, object?> input, string type, SqliteConnection? c = null, SqliteTransaction? tx = null, long? excludeId = null)
    {
        var mvt = Table(S.StockMovements);
        var items = Table(S.Items);
        var work = new Dictionary<string, object?>(input, StringComparer.OrdinalIgnoreCase);
        work[FMovementType] = type;
        work[FStatus] = S.StatusActive;

        var itemId = Id(work.GetValueOrDefault(FItemID)) ?? throw new HudHudException(ErrorCategory.Validation, "اسم الصنف مطلوب.");
        var inbound = Num(work.GetValueOrDefault(FInboundQty));
        var outbound = Num(work.GetValueOrDefault(FOutboundQty));
        if (type == S.TypeIn)
        {
            outbound = 0m;
            if (inbound <= 0) throw new HudHudException(ErrorCategory.Validation, "الكميه الوارده يجب أن تكون أكبر من صفر.");
        }
        else
        {
            inbound = 0m;
            if (outbound <= 0) throw new HudHudException(ErrorCategory.Validation, "الكميه الصادره يجب أن تكون أكبر من صفر.");
        }
        work[FInboundQty] = (double)Round(inbound);
        work[FOutboundQty] = (double)Round(outbound);

        var item = (c is not null ? Row(S.Items, itemId, c, tx) : Row(S.Items, itemId));
        if (item is null) throw new HudHudException(ErrorCategory.NotFound, "الصنف غير موجود.");
        if (!Values.Truthy(item.GetValueOrDefault(FIsActive)))
            throw new HudHudException(ErrorCategory.Conflict, $"الصنف «{Txt(item.GetValueOrDefault(FName))}» غير نشط ولا يمكن تسجيل حركة له.");
        work[FItemID] = itemId;
        work[FItemType] = Txt(item.GetValueOrDefault(FItemType));   // snapshot at entry: later edits never rewrite history
        work[FUnit] = Txt(item.GetValueOrDefault(FUnit));

        // movement date required
        if (Values.IsEmpty(work.GetValueOrDefault(FMovementDate)))
            work[FMovementDate] = DateTime.Today.ToString("yyyy-MM-dd", Inv);

        if (mvt.Field(FStatus) is { } sf) work[FStatus] = S.StatusActive;
        // drop fields that don't exist on the table
        foreach (var k in work.Keys.ToList()) if (mvt.Field(k) is null) work.Remove(k);
        return work;
    }

    // ================================================================== save (inbound / outbound)
    public WarehouseSaveResult Save(UserSession s, IDictionary<string, object?> values, string type) =>
        _sys.Engine.Invoke("warehouse",s,()=>SaveCore(s,values,type));
    private WarehouseSaveResult SaveCore(UserSession s, IDictionary<string, object?> values, string type)
    {
        s = Live(s);
        if (type is not (S.TypeIn or S.TypeOut)) throw new HudHudException(ErrorCategory.Validation, "نوع الحركة يجب أن يكون وارداً أو صادراً.");
        Need(s, type == S.TypeIn ? S.Keys.DocIn : S.Keys.DocOut);
        var mvt = Table(S.StockMovements);
        s.Demand(mvt.Id, TablePermission.Add, mvt.ToString());
        var items = Table(S.Items);

        var work = NormalizeMovement(s, values, type);
        var itemId = (long)work[FItemID]!;
        var effect = Effect(work);

        return InTransaction((c, tx) =>
        {
            // re-read the item inside the transaction so the balance is the latest committed value
            var item = Row(S.Items, itemId, c, tx)!;
            var curBal = Round(Dec((double)Num(item.GetValueOrDefault(FBalance))));
            var newBal = Round(curBal + effect);   // negative allowed — no floor
            var mid = Ctx.Repository.Insert(mvt, work, Ref(s), c, tx);
            Ctx.Repository.Update(items, itemId, new Dictionary<string, object?> { [FBalance] = (double)newBal }, Ref(s), c, tx);
            _sys.Audit.Write(s, $"حفظ حركة {type}", mvt.Id, mvt.Name, mid,
                newValues: new Dictionary<string, object?> { [FMovementType] = type, [FItemID] = itemId, [FInboundQty] = (double)Num(work[FInboundQty]), [FOutboundQty] = (double)Num(work[FOutboundQty]), [FStatus] = S.StatusActive, [FBalance] = (double)newBal },
                source: Source, conn: c, tx: tx);
            return new WarehouseSaveResult(mid, type, Num(work[FInboundQty]), Num(work[FOutboundQty]), effect, newBal);
        });
    }

    // ================================================================== update
    public WarehouseUpdateResult Update(UserSession s, long id, IDictionary<string, object?> values)
    {
        s = Live(s);
        Need(s, S.Keys.EditMovement);
        var mvt = Table(S.StockMovements);
        var items = Table(S.Items);
        s.Demand(mvt.Id, TablePermission.Edit, mvt.ToString());

        var old = Row(S.StockMovements, id) ?? throw new HudHudException(ErrorCategory.NotFound, "الحركة غير موجودة.");
        if (Txt(old.GetValueOrDefault(FStatus)) == S.StatusCancelled)
            throw new HudHudException(ErrorCategory.Conflict, "لا يمكن تعديل حركة ملغاة.");
        var type = Txt(old.GetValueOrDefault(FMovementType));
        var oldEffect = Effect(old);

        // merge old + new; type cannot change after creation
        var merged = new Dictionary<string, object?>(old, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in values) if (!Values.IsEmpty(v)) merged[k] = v;
        merged[FMovementType] = type;
        var work = NormalizeMovement(s, merged, type, excludeId: id);
        var itemId = (long)work[FItemID]!;
        var newEffect = Effect(work);
        var delta = Round(newEffect - oldEffect);

        return InTransaction((c, tx) =>
        {
            var item = Row(S.Items, itemId, c, tx)!;
            var curBal = Round(Dec((double)Num(item.GetValueOrDefault(FBalance))));
            var newBal = Round(curBal + delta);
            // optimistic: the movement must still be active & un-cancelled
            var fresh = Row(S.StockMovements, id, c, tx)!;
            if (Txt(fresh.GetValueOrDefault(FStatus)) != S.StatusActive)
                throw new HudHudException(ErrorCategory.Conflict, "تغيّرت حالة الحركة أثناء التعديل؛ أعد المحاولة.");
            if (Ctx.Repository.Update(mvt, id, work, Ref(s), c, tx, Convert.ToInt64(old["_version"])) != 1)
                throw new HudHudException(ErrorCategory.Conflict, "تغيّرت الحركة. أعد تحميلها قبل المحاولة.");
            if (itemId != Id(old.GetValueOrDefault(FItemID)))
                throw new HudHudException(ErrorCategory.Conflict, "لا يمكن نقل حركة إلى صنف آخر؛ ألغِها وأنشئ حركة جديدة للصنف المطلوب.");
            Ctx.Repository.Update(items, itemId, new Dictionary<string, object?> { [FBalance] = (double)newBal }, Ref(s), c, tx);
            _sys.Audit.Write(s, "تعديل حركة", mvt.Id, mvt.Name, id,
                new Dictionary<string, object?> { [FInboundQty] = (double)Num(old.GetValueOrDefault(FInboundQty)), [FOutboundQty] = (double)Num(old.GetValueOrDefault(FOutboundQty)), [FMovementType] = type, [FBalance] = (double)curBal },
                new Dictionary<string, object?> { [FInboundQty] = (double)Num(work[FInboundQty]), [FOutboundQty] = (double)Num(work[FOutboundQty]), [FBalance] = (double)newBal },
                source: Source, conn: c, tx: tx);
            return new WarehouseUpdateResult(id, oldEffect, newEffect, delta, newBal);
        });
    }

    // ================================================================== cancel (documented, never deletes history)
    public void Cancel(UserSession s, long id, string? reason)
    {
        s = Live(s);
        Need(s, S.Keys.CancelMovement);
        var mvt = Table(S.StockMovements);
        var items = Table(S.Items);
        s.Demand(mvt.Id, TablePermission.Edit, mvt.ToString());

        var old = Row(S.StockMovements, id) ?? throw new HudHudException(ErrorCategory.NotFound, "الحركة غير موجودة.");
        if (Txt(old.GetValueOrDefault(FStatus)) == S.StatusCancelled)
            throw new HudHudException(ErrorCategory.Conflict, "الحركة ملغاة مسبقاً.");
        var type = Txt(old.GetValueOrDefault(FMovementType));
        var effect = Effect(old);
        var itemId = Id(old.GetValueOrDefault(FItemID)) ?? throw new HudHudException(ErrorCategory.Schema, "الحركة لا تشير إلى صنف.");

        InTransaction((c, tx) =>
        {
            var fresh = Row(S.StockMovements, id, c, tx)!;
            if (Txt(fresh.GetValueOrDefault(FStatus)) != S.StatusActive)
                throw new HudHudException(ErrorCategory.Conflict, "تغيّرت حالة الحركة أثناء الإلغاء؛ أعد المحاولة.");
            var item = Row(S.Items, itemId, c, tx)!;
            var curBal = Round(Dec((double)Num(item.GetValueOrDefault(FBalance))));
            var newBal = Round(curBal - effect);   // reverse the effect; negative result is fine
            if (Ctx.Repository.Update(mvt, id, new Dictionary<string, object?> { [FStatus] = S.StatusCancelled }, Ref(s), c, tx, Convert.ToInt64(old["_version"])) != 1)
                throw new HudHudException(ErrorCategory.Conflict, "تغيّرت الحركة. أعد تحميلها قبل المحاولة.");
            Ctx.Repository.Update(items, itemId, new Dictionary<string, object?> { [FBalance] = (double)newBal }, Ref(s), c, tx);
            _sys.Audit.Write(s, "إلغاء حركة", mvt.Id, mvt.Name, id,
                new Dictionary<string, object?> { [FMovementType] = type, [FStatus] = S.StatusActive, [FInboundQty] = (double)Num(old.GetValueOrDefault(FInboundQty)), [FOutboundQty] = (double)Num(old.GetValueOrDefault(FOutboundQty)), [FBalance] = (double)curBal },
                new Dictionary<string, object?> { [FStatus] = S.StatusCancelled, [FBalance] = (double)newBal },
                source: Source, reason: reason, conn: c, tx: tx);
            return 0;
        });
    }

    // ================================================================== reads
    public decimal Balance(UserSession s, long itemId)
    {
        var items = Table(S.Items);
        s.Demand(items.Id, TablePermission.View, items.ToString());
        var item = Row(S.Items, itemId) ?? throw new HudHudException(ErrorCategory.NotFound, "الصنف غير موجود.");
        return Round(Dec((double)Num(item.GetValueOrDefault(FBalance))));
    }

    /// <summary>Recomputes the stored balance from the movements (source of truth) and, when <paramref name="apply"/>, fixes the stored value. Returns the diff per item.</summary>
    public List<(long ItemId, decimal FromMovements, decimal Stored, decimal Diff)> Recompute(UserSession s, bool apply)
    {
        s = Live(s);
        var mvt = Table(S.StockMovements);
        var items = Table(S.Items);
        Need(s, S.Keys.CancelMovement);   // maintenance is a privileged operation
        s.Demand(items.Id, TablePermission.Edit, items.ToString());

        return InTransaction((c, tx) =>
        {
            var from = Rows(c, tx, $"SELECT \"ItemID\", TOTAL(\"InboundQty\") AS InTot, TOTAL(\"OutboundQty\") AS OutTot FROM {Q(mvt.Name)} WHERE \"Status\" <> @cancelled GROUP BY \"ItemID\"", new { cancelled = S.StatusCancelled });
            var diffs = new List<(long, decimal, decimal, decimal)>();
            foreach (var r in from)
            {
                var itemId = Id(r.GetValueOrDefault("ItemID"));
                if (itemId is null) continue;
                var computed = Round(Num(r.GetValueOrDefault("InTot")) - Num(r.GetValueOrDefault("OutTot")));
                var item = Row(S.Items, itemId.Value, c, tx)!;
                var stored = Round(Dec((double)Num(item.GetValueOrDefault(FBalance))));
                if (apply && stored != computed)
                    Ctx.Repository.Update(items, itemId.Value, new Dictionary<string, object?> { [FBalance] = (double)computed }, Ref(s), c, tx);
                diffs.Add((itemId.Value, computed, stored, Round(computed - stored)));
            }
            _sys.Audit.Write(s, "إعادة احتساب أرصدة المخزن", items.Id, items.Name, null,
                new Dictionary<string, object?> { [FBalance] = null }, new Dictionary<string, object?> { [FBalance] = (double)0 }, source: Source, conn: c, tx: tx);
            return diffs;
        });
    }

    /// <summary>Computed stock-panel rows: totals from active movements, balance from the stored item field.</summary>
    public List<WarehouseBalanceRow> Balances(UserSession s)
    {
        var mvt = Table(S.StockMovements);
        var items = Table(S.Items);
        s.Demand(items.Id, TablePermission.View, items.ToString());
        using var c = Ctx.Db.Open();
        var rows = Rows(c, null, $"SELECT i.\"id\" AS ItemId, i.\"Name\" AS ItemName, i.\"ItemType\" AS ItemType, i.\"Unit\" AS Unit, i.\"Balance\" AS Bal, i.\"Notes\" AS Notes, COALESCE(t.InTot, 0) AS InTot, COALESCE(t.OutTot, 0) AS OutTot FROM {Q(items.Name)} i LEFT JOIN (SELECT \"ItemID\", TOTAL(\"InboundQty\") AS InTot, TOTAL(\"OutboundQty\") AS OutTot FROM {Q(mvt.Name)} WHERE \"Status\" <> @cancelled GROUP BY \"ItemID\") t ON t.\"ItemID\" = i.\"id\" WHERE i.\"_archived\" = 0 AND i.\"_draft\" = 0 ORDER BY i.\"Name\"", new { cancelled = S.StatusCancelled });
        return rows.Select(r => new WarehouseBalanceRow(
            Id(r.GetValueOrDefault("ItemId"))!.Value, Txt(r.GetValueOrDefault("ItemName")), Txt(r.GetValueOrDefault("ItemType")), Txt(r.GetValueOrDefault("Unit")),
            Round(Num(r.GetValueOrDefault("InTot"))), Round(Num(r.GetValueOrDefault("OutTot"))), Round(Dec((double)Num(r.GetValueOrDefault("Bal")))), Txt(r.GetValueOrDefault("Notes")))).ToList();
    }

    /// <summary>An item's movement history with a running balance, ordered by date then id (stable).</summary>
    public List<WarehouseMovementRow> Movements(UserSession s, long itemId, DateTime? from = null, DateTime? to = null)
    {
        var mvt = Table(S.StockMovements);
        var items = Table(S.Items);
        s.Demand(items.Id, TablePermission.View, items.ToString());
        using var c = Ctx.Db.Open();
        var p = new { itemId, cancelled = S.StatusCancelled, from = from?.ToString("yyyy-MM-dd", Inv), to = to?.ToString("yyyy-MM-dd", Inv) };
        var rows = Rows(c, null, $"SELECT m.\"id\", m.\"MovementDate\", m.\"MovementType\", m.\"InboundQty\", m.\"OutboundQty\", m.\"Status\", m.\"ReceiptRef\", m.\"ReceivedBy\", m.\"Notes\" FROM {Q(mvt.Name)} m WHERE m.\"ItemID\" = @itemId AND (@from IS NULL OR m.\"MovementDate\" >= @from) AND (@to IS NULL OR m.\"MovementDate\" <= @to) ORDER BY m.\"MovementDate\", m.\"id\"", p);
        // running balance over active movements only (cancelled ones are excluded from the running total)
        var bal = Balance(s, itemId);
        var list = new List<WarehouseMovementRow>();
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            var r = rows[i];
            var cancelled = Txt(r.GetValueOrDefault(FStatus)) == S.StatusCancelled;
            var eff = Effect(r);
            if (!cancelled) bal = Round(bal - eff);   // step back: the running balance BEFORE this movement
            var effAfter = Effect(r);
            list.Add(new WarehouseMovementRow(Id(r.GetValueOrDefault("id"))!.Value, Txt(r.GetValueOrDefault(FMovementDate)), Txt(r.GetValueOrDefault(FMovementType)),
                Num(r.GetValueOrDefault(FInboundQty)), Num(r.GetValueOrDefault(FOutboundQty)), eff, bal + (cancelled ? 0m : effAfter),
                Txt(r.GetValueOrDefault(FReceiptRef)) is { Length: > 0 } rr ? rr : null,
                Txt(r.GetValueOrDefault(FReceivedBy)) is { Length: > 0 } rcv ? rcv : null,
                Txt(r.GetValueOrDefault(FNotes)) is { Length: > 0 } nt ? nt : null, cancelled));
        }
        return list.AsEnumerable().Reverse().ToList();
    }

    /// <summary>Dashboard aggregates (all real, computed from the data).</summary>
    public WarehouseStats Stats(UserSession s)
    {
        var mvt = Table(S.StockMovements);
        var items = Table(S.Items);
        s.Demand(items.Id, TablePermission.View, items.ToString());
        using var c = Ctx.Db.Open();
        var cancelled = S.StatusCancelled;
        var inCount = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(mvt.Name)} WHERE \"MovementType\" = @t AND \"Status\" <> @c", new { t = S.TypeIn, c = cancelled });
        var outCount = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(mvt.Name)} WHERE \"MovementType\" = @t AND \"Status\" <> @c", new { t = S.TypeOut, c = cancelled });
        var itemsCount = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(items.Name)} WHERE \"_archived\" = 0 AND \"_draft\" = 0");
        var pos = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(items.Name)} WHERE \"Balance\" > 0 AND \"_archived\" = 0 AND \"_draft\" = 0");
        var zero = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(items.Name)} WHERE \"Balance\" = 0 AND \"_archived\" = 0 AND \"_draft\" = 0");
        var neg = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(items.Name)} WHERE \"Balance\" < 0 AND \"_archived\" = 0 AND \"_draft\" = 0");
        var inTotal = Round(Dec(c.ExecuteScalar<double>($"SELECT COALESCE(TOTAL(\"InboundQty\"),0) FROM {Q(mvt.Name)} WHERE \"MovementType\" = @t AND \"Status\" <> @c", new { t = S.TypeIn, c = cancelled })));
        var outTotal = Round(Dec(c.ExecuteScalar<double>($"SELECT COALESCE(TOTAL(\"OutboundQty\"),0) FROM {Q(mvt.Name)} WHERE \"MovementType\" = @t AND \"Status\" <> @c", new { t = S.TypeOut, c = cancelled })));
        return new WarehouseStats(inCount, outCount, itemsCount, pos, zero, neg, inTotal, outTotal);
    }

    // ================================================================== export (item card / movement log)
    /// <summary>Exports an item's movement log with a running balance via the platform renderers (PDF/XLSX/CSV).</summary>
    public string ExportItemCard(UserSession s, long itemId, DateTime? from, DateTime? to, string format, string path)
    {
        var items = Table(S.Items);
        s.Demand(items.Id, TablePermission.View, items.ToString());
        Need(s, S.Keys.ItemCard);
        var item = Row(S.Items, itemId) ?? throw new HudHudException(ErrorCategory.NotFound, "الصنف غير موجود.");
        var rows = Movements(s, itemId, from, to);
        var tab = new Engines.Actions.TabularExport
        {
            Title = $"كرت الصنف — {Txt(item.GetValueOrDefault(FName))}",
            Subtitle = $"النوع: {Txt(item.GetValueOrDefault(FItemType))} · الوحدة: {Txt(item.GetValueOrDefault(FUnit))}",
            Landscape = format == "pdf",
        };
        tab.Columns.Add(("تاريخ الحركة", false, 3));
        tab.Columns.Add(("نوع الحركة", false, 3));
        tab.Columns.Add(("كمية الوارد", true, 2.5));
        tab.Columns.Add(("كمية الصادر", true, 2.5));
        tab.Columns.Add(("الرصيد بعد الحركة", true, 2.5));
        tab.Columns.Add(("مرجع السند", false, 3));
        tab.Columns.Add(("المستلم", false, 3));
        tab.Columns.Add(("ملاحظه", false, 4));
        foreach (var r in rows)
            tab.Rows.Add([r.Date, r.MovementType, r.InboundQty.ToString("0.######", Inv), r.OutboundQty.ToString("0.######", Inv),
                r.BalanceAfter.ToString("0.######", Inv), r.ReceiptRef ?? "", r.ReceivedBy ?? "", r.Notes ?? ""]);
        var closing = rows.Count > 0 ? rows[^1].BalanceAfter : Balance(s, itemId);
        tab.Totals = [null, null, null, null, closing.ToString("0.######", Inv), null, null, null];
        tab.Signatures.AddRange(new[] { "أمين المخزن", "المراجع", "المعتمد" });
        var exporter = _sys.Exporter ?? throw new HudHudException(ErrorCategory.Unexpected, "خدمة التصدير غير متاحة.");
        return exporter.ExportTabular(s, tab, format, path);
    }

    /// <summary>Exports the full 7-column stock balances (name, type, unit, total in, total out, balance, notes) via the platform renderers.</summary>
    public string ExportBalances(UserSession s, string format, string path)
    {
        var items = Table(S.Items);
        s.Demand(items.Id, TablePermission.View, items.ToString());
        Need(s, S.Keys.ItemCard);
        var rows = Balances(s);
        var tab = new Engines.Actions.TabularExport
        {
            Title = "أرصدة المخزون",
            Subtitle = "المتبقي = اجمالي الوارد - اجمالي الصادر",
            Landscape = format == "pdf",
        };
        tab.Columns.Add(("اسم_الصنف", false, 4));
        tab.Columns.Add(("النوع", false, 3));
        tab.Columns.Add(("الوحدة", false, 2));
        tab.Columns.Add(("اجمالي_الوارد", true, 2.5));
        tab.Columns.Add(("اجمالي_الصادر", true, 2.5));
        tab.Columns.Add(("المتبقي", true, 2.5));
        tab.Columns.Add(("ملاحظه", false, 4));
        foreach (var r in rows)
            tab.Rows.Add([r.ItemName, r.ItemType, r.Unit, r.InboundTotal.ToString("0.######", Inv), r.OutboundTotal.ToString("0.######", Inv), r.Balance.ToString("0.######", Inv), r.Notes ?? ""]);
        decimal sumIn = 0, sumOut = 0;
        foreach (var r in rows) { sumIn += r.InboundTotal; sumOut += r.OutboundTotal; }
        tab.Totals = [null, null, null, sumIn.ToString("0.######", Inv), sumOut.ToString("0.######", Inv), (sumIn - sumOut).ToString("0.######", Inv), null];
        tab.Signatures.AddRange(new[] { "أمين المخزن", "المراجع", "المعتمد" });
        var exporter = _sys.Exporter ?? throw new HudHudException(ErrorCategory.Unexpected, "خدمة التصدير غير متاحة.");
        return exporter.ExportTabular(s, tab, format, path);
    }
}
