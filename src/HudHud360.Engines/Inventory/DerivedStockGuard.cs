using System.Globalization;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Records;
using HudHud360.Security;

namespace HudHud360.Engines.Inventory;

/// <summary>
/// Engine guard for derived-balance stock designs (<see cref="DerivedStockDef"/>): the movements log is
/// the only source of truth, so this guard makes the negative-balance policy real on every write path
/// (forms, grids, imports, actions, workflows): when the settings row forbids negative balances (the
/// default), any save/edit/delete/archive that would drive an item's balance — or, when
/// <see cref="DerivedStockDef.PreventHistoricalNegative"/> is on, its running balance at any point in
/// time — below zero is refused with the actual numbers. It also stamps item snapshots (code/name/type/
/// unit) onto movements of registered items so unregistered movement entries keep their own snapshot
/// text while registered ones always carry the item's values at write time.
///
/// Checks are serialized per open system (the gate lock): within the process, concurrent outbound saves
/// against the same balance cannot both pass. Across processes sharing one system folder the check is
/// still applied on every write, but a last-moment race between two processes remains possible because
/// platform record guards run immediately before the write transaction — this limitation is documented
/// in the template completion report. The guard is a no-op for designs without the derived-stock def.
/// </summary>
public sealed class DerivedStockGuard(System.SystemContext ctx) : IRecordGuard
{
    private readonly object _gate = new();
    private DerivedStockDef? Def => ctx.Design.DerivedStock is { Enabled: true } d ? d : null;

    private static object? V(IReadOnlyDictionary<string, object?>? d, string k) => d is not null && d.TryGetValue(k, out var v) ? v : null;
    private static string Q(string ident) => "\"" + ident.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private sealed record Row(string Date, bool Out, decimal Qty, long Seq);

    // ------------------------------------------------------------------ BeforeSave
    public void BeforeSave(RecordGuardContext g)
    {
        if (Def is not { } def) return;
        if (!string.Equals(g.Table.Name, def.MovementsTable, StringComparison.OrdinalIgnoreCase)) return;
        lock (_gate)
        {
            StampSnapshots(g, def);
            if (AllowNegative(def)) return;
            var affected = new HashSet<long>();
            if (ToId(V(g.Work, def.ItemField)) is { } nw) affected.Add(nw);
            if (!g.IsNew && ToId(V(g.Old, def.ItemField)) is { } ow) affected.Add(ow);
            var candidate = RowOf(g.Work, def, g.IsNew ? long.MaxValue : g.Id!.Value);
            foreach (var itemId in affected)
            {
                // for the item being left (edit changed the item), the candidate does not belong to it:
                // its old row simply leaves that item's balance (removeSeq without a candidate).
                var isNewItem = ToId(V(g.Work, def.ItemField)) == itemId;
                var forItem = isNewItem ? candidate : null;
                var snapName = isNewItem
                    ? Values.Text(V(g.Work, def.SnapshotNameField))
                    : Values.Text(V(g.Old, def.SnapshotNameField));
                CheckItem(g.Errors, def, itemId, forItem, g.IsNew ? null : g.Id!.Value, snapName);
            }
        }
    }

    public void BeforeDelete(UserSession s, TableDef t, long id, IReadOnlyDictionary<string, object?> old)
    {
        if (Def is not { } def) return;
        if (!string.Equals(t.Name, def.MovementsTable, StringComparison.OrdinalIgnoreCase)) return;
        lock (_gate)
        {
            if (AllowNegative(def)) return;
            if (ToId(V(old, def.ItemField)) is not { } itemId) return;
            var errors = new List<ValidationError>();
            CheckItem(errors, def, itemId, candidate: null, removeSeq: id, Values.Text(V(old, def.SnapshotNameField)));
            if (errors.Count > 0) throw new HudHudException(ErrorCategory.Validation, errors[0].Message);
        }
    }

    public void BeforeArchive(UserSession s, TableDef t, long id, bool archived)
    {
        if (Def is not { } def) return;
        if (!string.Equals(t.Name, def.MovementsTable, StringComparison.OrdinalIgnoreCase)) return;
        lock (_gate)
        {
            if (AllowNegative(def)) return;
            var row = ctx.Repository.Get(t, id);
            if (row is null || ToId(V(row, def.ItemField)) is not { } itemId) return;
            var errors = new List<ValidationError>();
            // archiving excludes the row from balances (like a delete); unarchiving re-includes it (like an insert)
            CheckItem(errors, def, itemId, archived ? null : RowOf(row, def, id), removeSeq: id, Values.Text(V(row, def.SnapshotNameField)));
            if (errors.Count > 0) throw new HudHudException(ErrorCategory.Validation, errors[0].Message);
        }
    }

    // ------------------------------------------------------------------ core check
    /// <summary>Recomputes the item's balance as it would be WITH the candidate applied (null = row removed)
    /// and records an error when the negative-balance policy would be violated.</summary>
    private void CheckItem(List<ValidationError> errors, DerivedStockDef def, long itemId, Row? candidate, long? removeSeq, string? snapshotName)
    {
        var rows = LoadRows(def, itemId);
        var before = rows.Sum(r => r.Out ? -r.Qty : r.Qty); // balance as stored now (includes the row being edited/deleted)
        if (removeSeq is not null) rows.RemoveAll(r => r.Seq == removeSeq.Value);
        if (candidate is not null) rows.Add(candidate);
        rows.Sort(static (a, b) =>
        {
            var c = string.CompareOrdinal(a.Date, b.Date);
            return c != 0 ? c : a.Seq.CompareTo(b.Seq);
        });

        decimal running = 0, lowest = 0;
        foreach (var r in rows)
        {
            running += r.Out ? -r.Qty : r.Qty;
            if (running < lowest) lowest = running;
        }
        var bad = def.PreventHistoricalNegative ? lowest < 0 : running < 0;
        if (!bad) return;

        var name = snapshotName;
        if (string.IsNullOrWhiteSpace(name) && ctx.Design.Table(def.ItemsTable) is { } items)
            name = Values.Text(V(ctx.Repository.Get(items, itemId), def.ItemNameField));
        if (string.IsNullOrWhiteSpace(name)) name = $"#{itemId}";
        var effect = candidate is null ? 0m : candidate.Out ? -candidate.Qty : candidate.Qty;
        errors.Add(new ValidationError(null,
            $"لا يمكن الحفظ: سيصبح رصيد الصنف «{name}» سالبًا (الرصيد الحالي {Fmt(before)}، أثر هذه الحركة {Fmt(effect)}، أدنى رصيد متوقع {Fmt(lowest)}). " +
            "فعّل إعداد «السماح بالرصيد السالب» من شاشة الإعدادات إن كان التجاوز مقصودًا، أو عدّل الكمية."));
    }

    private static string Fmt(decimal d) => d.ToString("0.###", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ data access
    private List<Row> LoadRows(DerivedStockDef def, long itemId)
    {
        using var c = ctx.Db.Open();
        var sql = $"SELECT rowid AS rid, {Q(def.TypeField)} AS typ, {Q(def.QuantityField)} AS qty, {Q(def.DateField)} AS dt " +
                  $"FROM {Q(def.MovementsTable)} WHERE {Q(def.ItemField)} = @item AND \"_archived\" = 0 AND \"_draft\" = 0";
        var rows = new List<Row>();
        foreach (var r in c.Query(sql, new { item = itemId }))
        {
            var rid = (long)r.rid;
            var typ = r.typ as string ?? Values.Text(r.typ);
            object rawQty = r.qty;
            decimal qty;
            switch (rawQty)
            {
                case double dv: qty = (decimal)dv; break;
                case long lv: qty = lv; break;
                case decimal dm: qty = dm; break;
                case int iv: qty = iv; break;
                default: qty = Values.TryNumber(rawQty, out var parsed) ? parsed : 0m; break;
            }
            rows.Add(new Row(NormalizeDate(r.dt), string.Equals(typ, def.OutboundValue, StringComparison.Ordinal), qty, rid));
        }
        return rows;
    }

    private bool AllowNegative(DerivedStockDef def)
    {
        try
        {
            using var c = ctx.Db.Open();
            var v = c.ExecuteScalar<object>($"SELECT {Q(def.AllowNegativeField)} FROM {Q(def.SettingsTable)} ORDER BY rowid LIMIT 1");
            return v is not null && Values.Truthy(v);
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { return false; } // no settings table/row yet: policy default = forbid
    }

    private void StampSnapshots(RecordGuardContext g, DerivedStockDef def)
    {
        if (ToId(V(g.Work, def.ItemField)) is not { } itemId) return; // unregistered movement keeps its own snapshot text
        var items = ctx.Design.Table(def.ItemsTable);
        if (items is null) return;
        var row = ctx.Repository.Get(items, itemId);
        if (row is null) return;
        // force-refresh the snapshot when the movement is new or was relinked to another item,
        // so history always shows the item the movement actually belongs to
        var force = g.IsNew || ToId(V(g.Old, def.ItemField)) != itemId;
        Fill(g.Work, def.SnapshotCodeField, V(row, def.ItemCodeField), force);
        Fill(g.Work, def.SnapshotNameField, V(row, def.ItemNameField), force);
        Fill(g.Work, def.SnapshotTypeField, V(row, def.ItemTypeField), force);
        Fill(g.Work, def.SnapshotUnitField, V(row, def.ItemUnitField), force);
    }

    private static void Fill(Dictionary<string, object?> work, string field, object? value, bool force)
    {
        if (value is null) return;
        if (force || !work.TryGetValue(field, out var cur) || string.IsNullOrWhiteSpace(Values.Text(cur))) work[field] = value;
    }

    private Row RowOf(IReadOnlyDictionary<string, object?> values, DerivedStockDef def, long seq)
    {
        var out_ = string.Equals(Values.Text(V(values, def.TypeField)), def.OutboundValue, StringComparison.Ordinal);
        var qty = Values.TryNumber(V(values, def.QuantityField), out var q) ? q : 0m;
        return new Row(NormalizeDate(V(values, def.DateField)), out_, qty, seq);
    }

    private static string NormalizeDate(object? v)
    {
        var s = Values.Text(v).Trim();
        if (s.Length == 0) return "";
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return s.Length >= 10 ? s[..10] : s;
    }

    private static long? ToId(object? v) => v switch
    {
        long l => l,
        int i => i,
        string s when long.TryParse(s, out var p) => p,
        _ => Values.TryNumber(v, out var d) ? (long)d : null
    };
}
