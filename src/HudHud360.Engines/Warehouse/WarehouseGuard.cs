using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Records;
using HudHud360.Security;
using S = HudHud360.Domain.Platform.WarehouseSchema;

namespace HudHud360.Engines.Warehouse;

/// <summary>
/// Enforces the warehouse invariants on every generic write: movements are written ONLY by the warehouse engine
/// (atomic save/update/cancel), so a direct form save can never bypass the balance update; the stored item balance
/// is engine-owned; movements are never deleted (cancel instead) and never archived (they are the history).
/// </summary>
public sealed class WarehouseGuard(System.SystemContext ctx) : IRecordGuard
{
    private static string N(TableDef t) => t.Name;
    private static object? V(IReadOnlyDictionary<string, object?>? d, string k) => d is not null && d.TryGetValue(k, out var v) ? v : null;

    private static readonly HashSet<string> WarehouseTables = new(StringComparer.OrdinalIgnoreCase) { S.Items, S.StockMovements };

    private bool Enabled => ctx.Design.Warehouse?.Enabled == true;

    public void BeforeSave(RecordGuardContext g)
    {
        if (!Enabled) return;
        var t = g.Table;
        if (!WarehouseTables.Contains(N(t))) return;

        if (N(t) == S.StockMovements)
        {
            // the engine writes movements (Save/Update/Cancel) through the repository directly; a generic
            // form/grid save would bypass the atomic balance update, so it is refused.
            g.Errors.Add(new ValidationError(null, "حفظ الحركات يتم عبر محرك المخزون (زر حفظ الحركة) لضمان تحديث الرصيد ذرياً؛ لا يمكن حفظها أو تعديلها مباشرة من النموذج."));
            return;
        }

        if (N(t) == S.Items)
        {
            // the stored balance is engine-owned: restore it on edit, force zero on create
            var f = t.Field("Balance");
            if (f is not null)
            {
                if (g.IsNew) g.Work["Balance"] = 0L;
                else if (V(g.Old, "Balance") is { } ov) g.Work["Balance"] = ov;
            }
        }
    }

    public void BeforeDelete(UserSession s, TableDef t, long id, IReadOnlyDictionary<string, object?> old)
    {
        if (!Enabled) return;
        if (N(t) == S.StockMovements)
            throw new HudHudException(ErrorCategory.Conflict, "لا تُحذف الحركات؛ تُلغى بدل الحذف للحفاظ على تاريخ المخزون.");
        if (N(t) == S.Items)
            throw new HudHudException(ErrorCategory.Conflict, "لا يُحذف الصنف؛ عطّله (نشط = لا) بدل الحذف للحفاظ على تاريخه وحركاته.");
    }

    public void BeforeArchive(UserSession s, TableDef t, long id, bool archived)
    {
        if (!Enabled) return;
        if (N(t) == S.StockMovements)
            throw new HudHudException(ErrorCategory.Conflict, "لا تُؤرشف الحركات لأنها مصدر تاريخ المخزون.");
    }
}
