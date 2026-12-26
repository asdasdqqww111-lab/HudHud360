using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Records;
using HudHud360.Security;
using S = HudHud360.Domain.Platform.InventorySchema;

namespace HudHud360.Engines.Inventory;

/// <summary>
/// Enforces the warehouse invariants on every generic write (forms, grids, imports, bulk edits, actions, workflows, plugins):
/// engine-only tables, immutable posted documents, status changes only through the engine, unit/factor snapshots on lines,
/// per-type document rights, and count lines that cannot fake book quantities.
/// </summary>
public sealed class InventoryGuard(InventoryService inv) : IRecordGuard, IRecordReadScope
{
    private static readonly string[] DocumentEngineFields =
        ["Status", "DocumentNumber", "CreatedByName", "SubmittedBy", "SubmittedAt", "ApprovedBy", "ApprovedAt", "PostedBy", "PostedAt", "RejectedBy", "RejectedAt",
         "RejectionReason", "CancelledBy", "CancelledAt", "ReversedBy", "ReversedAt", "ReversalReason", "StockCountID"];
    private static readonly string[] CountEngineFields = ["Status", "CountNumber", "SnapshotAt", "ApprovedBy", "ApprovedAt", "AdjustmentDocumentID"];

    private static string N(TableDef t) => t.Name;
    private static object? V(IReadOnlyDictionary<string, object?>? d, string k) => d is not null && d.TryGetValue(k, out var v) ? v : null;
    private static void Restore(RecordGuardContext g, IEnumerable<string> fields)
    {
        foreach (var f in fields.Where(f => g.Table.Field(f) is not null))
            g.Work[f] = g.IsNew ? null : V(g.Old, f);
    }
    private static void Error(RecordGuardContext g, string message) => g.Errors.Add(new ValidationError(null, message));
    private static bool Same(object? a, object? b) => Values.Text(a) == Values.Text(b);

    private static readonly HashSet<string> InventoryTables = new(StringComparer.OrdinalIgnoreCase)
    {
        S.Categories, S.Units, S.Items, S.ItemUnits, S.Warehouses, S.Suppliers, S.Recipients, S.Documents, S.DocumentLines, S.StockMovements, S.StockBalances,
        S.StockCounts, S.StockCountLines, S.StockAdjustments, S.Settings, S.NumberSeries, S.AlertRules, S.Alerts, S.CustomLists
    };

    // ------------------------------------------------------------------ read scope (warehouse record scope applied to dependent tables)
    public ConditionNode? ReadFilter(UserSession s, TableDef t)
    {
        if (!inv.Enabled) return null;
        var n = N(t);
        if (n is not (S.Documents or S.StockMovements or S.StockBalances or S.StockCounts or S.Alerts)) return null;
        var visible = inv.VisibleWarehouses(s);
        if (visible is null) return null;
        var list = string.Join(",", visible);
        if (n == S.Documents)
            return ConditionNode.Any(ConditionNode.Compare("WarehouseID", CompareOp.In, list), ConditionNode.Compare("SourceWarehouseID", CompareOp.In, list),
                ConditionNode.Compare("DestinationWarehouseID", CompareOp.In, list));
        return ConditionNode.Compare("WarehouseID", CompareOp.In, list);
    }

    private static readonly string[] WarehouseFields = ["WarehouseID", "SourceWarehouseID", "DestinationWarehouseID"];

    /// <summary>Every warehouse referenced by the new and the old values must be inside the user's warehouse scope.</summary>
    private void Warehouses(RecordGuardContext g, IReadOnlyDictionary<string, object?>? record = null)
    {
        var visible = inv.VisibleWarehouses(g.Session);
        if (visible is null) return;
        var refs = WarehouseFields.SelectMany(f => record is not null ? [V(record, f)] : new[] { V(g.Work, f), V(g.Old, f) }).Select(InventoryService.Id);
        if (refs.Any(w => !InventoryService.Visible(visible, w)))
            Error(g, "المخزن المحدد خارج نطاق المخازن المسموح لك بها.");
    }

    public void BeforeSave(RecordGuardContext g)
    {
        if (!inv.Enabled) return;
        var t = g.Table;
        if (InventoryTables.Contains(N(t)))
        {
            // the account/roles are re-read: a disabled account or a withdrawn right cannot keep writing through an open window
            var live = inv.Live(g.Session);
            g = new RecordGuardContext { Session = live, Table = g.Table, Id = g.Id, Old = g.Old, Work = g.Work, Changed = g.Changed, Errors = g.Errors, Options = g.Options };
        }
        if (S.EngineOnlyTables.Contains(N(t), StringComparer.OrdinalIgnoreCase))
        {
            Error(g, $"جدول «{t}» يُكتب بواسطة محرك المخزون فقط (الترحيل والعكس والتسوية)؛ لا يمكن إضافة سجلاته أو تعديلها يدوياً.");
            return;
        }
        switch (N(t))
        {
            case S.Documents: Document(g); break;
            case S.DocumentLines: Line(g); break;
            case S.Items: Item(g); break;
            case S.Categories: Category(g); break;
            case S.ItemUnits: ItemUnit(g); break;
            case S.StockCounts: Count(g); break;
            case S.StockCountLines: CountLine(g); break;
            case S.Alerts:
                if (g.IsNew) { Error(g, "التنبيهات يولّدها محرك المخزون؛ لا يمكن إنشاؤها يدوياً."); return; }
                foreach (var f in t.Fields.Where(f => !string.Equals(f.Name, "Status", StringComparison.OrdinalIgnoreCase))) g.Work[f.Name] = V(g.Old, f.Name);
                break;
            case S.Settings:
                if (Values.TryNumber(V(g.Work, "QuantityDecimals"), out var qd) && qd is < 0 or > 6) Error(g, "عدد المنازل العشرية للكميات يجب أن يكون بين ٠ و٦.");
                break;
            case S.NumberSeries:
                if (Values.TryNumber(V(g.Work, "Padding"), out var pd) && pd is < 1 or > 12) Error(g, "طول الترقيم يجب أن يكون بين ١ و١٢.");
                break;
        }
    }

    // ------------------------------------------------------------------ documents
    private void Document(RecordGuardContext g)
    {
        var s = g.Session;
        if (g.IsNew)
        {
            var type = Values.Text(V(g.Work, "DocumentType"));
            if (!S.DocumentTypes.Contains(type)) { Error(g, "نوع المستند مطلوب (وارد، صادر، تحويل، تسوية)."); return; }
            if (!InventoryService.Has(s, S.Keys.DocFor(type))) { Error(g, $"ليست لديك صلاحية إنشاء مستندات «{type}»."); return; }
            Restore(g, DocumentEngineFields);
            g.Work["Status"] = S.Draft;
            g.Work["CreatedByName"] = s.UserName;
            g.Work["DocumentNumber"] = inv.NextNumber(type);
        }
        else
        {
            var status = Values.Text(V(g.Old, "Status"));
            var type = Values.Text(V(g.Old, "DocumentType"));
            if (!S.EditableStatuses.Contains(status))
            {
                Error(g, $"لا يمكن تعديل مستند حالته «{status}». المستند المرحّل لا يُعدَّل أبداً؛ صحّح بالعكس أو بمستند تسوية.");
                return;
            }
            if (!InventoryService.Has(s, S.Keys.DocFor(type))) { Error(g, $"ليست لديك صلاحية تعديل مستندات «{type}»."); return; }
            var requested = Values.Text(V(g.Work, "DocumentType"));
            if (requested.Length > 0 && requested != type) { Error(g, $"لا يمكن تغيير نوع المستند من «{type}» إلى «{requested}» بعد إنشائه؛ أنشئ مستنداً جديداً."); return; }
            Restore(g, DocumentEngineFields);
            g.Work["DocumentType"] = type;   // the type defines the effect of every line: immutable after creation
        }
        var docType = Values.Text(V(g.Work, "DocumentType"));
        if (docType == S.TypeTransfer && V(g.Work, "SourceWarehouseID") is { } a && V(g.Work, "DestinationWarehouseID") is { } b && Same(a, b))
            Error(g, "لا يجوز أن يكون المخزن المصدر هو نفسه المخزن الوجهة.");
        Warehouses(g);
    }

    private Dictionary<string, object?>? ParentDocument(object? id) =>
        InventoryService.Id(id) is { } docId ? inv.Row(S.Documents, docId) : null;

    private void Line(RecordGuardContext g)
    {
        if (!g.IsNew && !Same(V(g.Work, "DocumentID"), V(g.Old, "DocumentID"))) { Error(g, "لا يمكن نقل بند إلى مستند آخر."); return; }
        var doc = ParentDocument(V(g.Work, "DocumentID"));
        if (doc is null) { Error(g, "البند يجب أن يتبع مستنداً موجوداً."); return; }
        var status = Values.Text(V(doc, "Status")); var type = Values.Text(V(doc, "DocumentType"));
        if (!S.EditableStatuses.Contains(status)) { Error(g, $"لا يمكن تعديل بنود مستند حالته «{status}»."); return; }
        if (!InventoryService.Has(g.Session, S.Keys.DocFor(type))) { Error(g, $"ليست لديك صلاحية تعديل مستندات «{type}»."); return; }
        Warehouses(g, doc); if (g.Errors.Count > 0) return;
        var itemId = InventoryService.Id(V(g.Work, "ItemID")); var unitId = InventoryService.Id(V(g.Work, "UnitID"));
        if (itemId is null) { Error(g, "الصنف مطلوب."); return; }
        if (unitId is null) { Error(g, "الوحدة مطلوبة."); return; }
        var item = inv.Row(S.Items, itemId.Value);
        if (item is null) { Error(g, "الصنف غير موجود."); return; }
        var changedIdentity = g.IsNew || !Same(V(g.Work, "ItemID"), V(g.Old, "ItemID")) || !Same(V(g.Work, "UnitID"), V(g.Old, "UnitID"));
        if (changedIdentity && !Values.Truthy(V(item, "IsActive"))) { Error(g, $"الصنف «{Values.Text(V(item, "Name"))}» غير نشط ولا يمكن استخدامه."); return; }
        var set = inv.Settings();
        decimal factor;
        if (changedIdentity || !Values.TryNumber(V(g.Old, "ConversionFactor"), out factor) || factor <= 0)
        {
            using var c = inv.OpenConnection();
            var f = inv.UnitFactor(c, null, item, unitId.Value, out var err);
            if (err is not null) { Error(g, err); return; }
            factor = f!.Value;
        }
        if (!Values.TryNumber(V(g.Work, "EnteredQuantity"), out var qty)) { Error(g, "الكمية مطلوبة."); return; }
        if (type == S.TypeTransfer && qty <= 0) { Error(g, "كمية التحويل يجب أن تكون أكبر من صفر."); return; }
        qty = InventoryService.Round(qty, set.QuantityDecimals);
        g.Work["EnteredQuantity"] = (double)qty;
        g.Work["ConversionFactor"] = (double)factor;   // stored at entry time; later factor changes never rewrite history
        g.Work["BaseQuantity"] = (double)InventoryService.Round(qty * factor, set.QuantityDecimals);
        g.Work["ItemType"] = Values.Text(V(item, "ItemType"));
        if (Values.IsEmpty(V(g.Work, "LineNo")))
        {
            using var c = inv.OpenConnection();
            g.Work["LineNo"] = inv.NextLineNo(c, InventoryService.Id(doc["id"])!.Value);
        }
    }

    // ------------------------------------------------------------------ master data
    private void Item(RecordGuardContext g)
    {
        if (g.IsNew || Same(V(g.Work, "BaseUnitID"), V(g.Old, "BaseUnitID"))) return;
        if (inv.ItemIsUsed(g.Id!.Value)) Error(g, "لا يمكن تغيير الوحدة الأساسية لصنف له بنود أو حركات؛ الأرصدة محفوظة بالوحدة الأساسية.");
    }

    /// <summary>A category cannot be its own ancestor (the tree would loop forever in pickers, reports and roll-ups).</summary>
    private void Category(RecordGuardContext g)
    {
        if (g.IsNew || InventoryService.Id(V(g.Work, "ParentCategoryID")) is not { } parent) return;
        if (parent == g.Id || inv.IsCategoryAncestor(g.Id!.Value, parent))
            Error(g, "لا يمكن جعل التصنيف تابعاً لنفسه أو لأحد فروعه (تسلسل دائري).");
    }

    private void ItemUnit(RecordGuardContext g)
    {
        if (!g.IsNew && !Same(V(g.Work, "ItemID"), V(g.Old, "ItemID"))) { Error(g, "لا يمكن نقل وحدة إلى صنف آخر."); return; }
        var itemId = InventoryService.Id(V(g.Work, "ItemID")); var unitId = InventoryService.Id(V(g.Work, "UnitID"));
        if (itemId is null || unitId is null) { Error(g, "الصنف والوحدة مطلوبان."); return; }
        var item = inv.Row(S.Items, itemId.Value);
        if (item is null) { Error(g, "الصنف غير موجود."); return; }
        if (!Values.TryNumber(V(g.Work, "ConversionFactor"), out var f) || f <= 0) { Error(g, "معامل التحويل يجب أن يكون رقماً أكبر من صفر."); return; }
        var isBaseUnit = InventoryService.Id(V(item, "BaseUnitID")) == unitId;
        var flaggedBase = Values.Truthy(V(g.Work, "IsBaseUnit"));
        if (flaggedBase && !isBaseUnit) { Error(g, "الوحدة المعلَّمة أساسية يجب أن تطابق الوحدة الأساسية للصنف."); return; }
        if (isBaseUnit && f != 1m) { Error(g, "معامل الوحدة الأساسية يجب أن يساوي ١."); return; }
        if (isBaseUnit) g.Work["IsBaseUnit"] = 1L;
        if (inv.ItemUnitExists(itemId.Value, unitId.Value, g.Id)) Error(g, "هذه الوحدة معرّفة مسبقاً لهذا الصنف.");
    }

    // ------------------------------------------------------------------ counts
    private void Count(RecordGuardContext g)
    {
        if (!InventoryService.Has(g.Session, S.Keys.CountEdit)) { Error(g, "ليست لديك صلاحية «إعداد الجرد وإرساله»."); return; }
        Warehouses(g); if (g.Errors.Count > 0) return;
        if (g.IsNew)
        {
            Restore(g, CountEngineFields);
            g.Work["Status"] = S.CountDraft;
            g.Work["CountNumber"] = inv.NextNumber("جرد");
            return;
        }
        var status = Values.Text(V(g.Old, "Status"));
        if (status is not (S.CountDraft or S.CountRejected)) { Error(g, $"لا يمكن تعديل جرد حالته «{status}»."); return; }
        Restore(g, CountEngineFields);
        if (!Same(V(g.Work, "WarehouseID"), V(g.Old, "WarehouseID")) && inv.CountHasLines(g.Id!.Value))
            Error(g, "لا يمكن تغيير مخزن جرد له بنود؛ احذف البنود أو أنشئ جرداً جديداً.");
    }

    private void CountLine(RecordGuardContext g)
    {
        if (!InventoryService.Has(g.Session, S.Keys.CountEdit)) { Error(g, "ليست لديك صلاحية «إعداد الجرد وإرساله»."); return; }
        if (!g.IsNew && !Same(V(g.Work, "StockCountID"), V(g.Old, "StockCountID"))) { Error(g, "لا يمكن نقل بند إلى جرد آخر."); return; }
        var countId = InventoryService.Id(V(g.Work, "StockCountID"));
        var count = countId is null ? null : inv.Row(S.StockCounts, countId.Value);
        if (count is null) { Error(g, "البند يجب أن يتبع جرداً موجوداً."); return; }
        var status = Values.Text(V(count, "Status"));
        if (status is not (S.CountDraft or S.CountRejected)) { Error(g, $"لا يمكن تعديل بنود جرد حالته «{status}»."); return; }
        Warehouses(g, count); if (g.Errors.Count > 0) return;
        if (Values.TryNumber(V(g.Work, "ActualQuantity"), out var counted) && counted < 0) { Error(g, "الكمية الفعلية المعدودة لا يمكن أن تكون سالبة."); return; }
        var itemId = InventoryService.Id(V(g.Work, "ItemID"));
        if (itemId is null) { Error(g, "الصنف مطلوب."); return; }
        var set = inv.Settings();
        decimal book;
        if (g.IsNew || !Same(V(g.Work, "ItemID"), V(g.Old, "ItemID")))
            book = InventoryService.Id(V(count, "WarehouseID")) is { } wh ? inv.Balance(itemId.Value, wh) : 0;   // book quantity always comes from movements
        else book = InventoryService.Num(V(g.Old, "BookQuantity"));
        g.Work["BookQuantity"] = (double)book;
        var actual = V(g.Work, "ActualQuantity");
        g.Work["DifferenceQuantity"] = Values.IsEmpty(actual) ? null : (double)InventoryService.Round(InventoryService.Num(actual) - book, set.QuantityDecimals);
    }

    // ------------------------------------------------------------------ delete / archive
    public void BeforeDelete(UserSession s, TableDef t, long id, IReadOnlyDictionary<string, object?> old)
    {
        if (!inv.Enabled) return;
        string? why = N(t) switch
        {
            var n when S.EngineOnlyTables.Contains(n, StringComparer.OrdinalIgnoreCase) => $"لا يمكن حذف سجلات «{t}»؛ تُصحَّح الحركات بالعكس أو التسوية فقط.",
            S.Documents when !S.EditableStatuses.Contains(Values.Text(V(old, "Status"))) => $"لا يمكن حذف مستند حالته «{Values.Text(V(old, "Status"))}»؛ يمكن إلغاؤه قبل الترحيل أو عكسه بعده.",
            S.Documents when !InventoryService.Has(s, S.Keys.DocFor(Values.Text(V(old, "DocumentType")))) => $"ليست لديك صلاحية حذف مستندات «{Values.Text(V(old, "DocumentType"))}».",
            S.DocumentLines when ParentDocument(V(old, "DocumentID")) is { } d && !S.EditableStatuses.Contains(Values.Text(V(d, "Status"))) => "لا يمكن حذف بنود مستند غير قابل للتعديل.",
            S.StockCounts when Values.Text(V(old, "Status")) is not (S.CountDraft or S.CountRejected) => "لا يمكن حذف جرد بعد إرساله.",
            S.StockCountLines when InventoryService.Id(V(old, "StockCountID")) is { } cid && inv.Row(S.StockCounts, cid) is { } cnt
                && Values.Text(V(cnt, "Status")) is not (S.CountDraft or S.CountRejected) => "لا يمكن حذف بنود جرد بعد إرساله.",
            S.Alerts => "لا تُحذف التنبيهات؛ غيّر حالتها إلى «مغلق».",
            S.Items when inv.ItemIsUsed(id) => "لا يمكن حذف صنف مرتبط بمستندات أو حركات؛ عطّله بدلاً من الحذف (نشط = لا).",
            S.Warehouses when inv.WarehouseIsUsed(id) => "لا يمكن حذف مخزن مرتبط بمستندات أو حركات أو جرد؛ عطّله بدلاً من الحذف.",
            _ => null
        };
        if (why is not null) throw new HudHudException(ErrorCategory.Conflict, why);
    }

    public void BeforeArchive(UserSession s, TableDef t, long id, bool archived)
    {
        if (!inv.Enabled) return;
        if (S.EngineOnlyTables.Contains(N(t), StringComparer.OrdinalIgnoreCase))
            throw new HudHudException(ErrorCategory.Conflict, $"لا يمكن أرشفة سجلات «{t}» لأنها مصدر الأرصدة.");
    }
}
