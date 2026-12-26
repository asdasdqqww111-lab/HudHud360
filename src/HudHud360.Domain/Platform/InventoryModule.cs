using HudHud360.Domain.Data;

namespace HudHud360.Domain.Platform;

/// <summary>
/// Marks a system whose design contains the native warehouse module (template «هدهد — إدارة المخازن»).
/// When enabled the inventory engine guards the operational tables and the design validator refuses
/// design changes that remove or retype a field the engine depends on.
/// </summary>
public sealed class InventoryModuleDef
{
    public bool Enabled { get; set; }
    /// <summary>Module structure version (independent of the platform version).</summary>
    public int Version { get; set; } = InventorySchema.Version;
}

/// <summary>Fixed internal names of the warehouse module. Display names stay fully editable.</summary>
public static class InventorySchema
{
    public const int Version = 1;
    public const string TemplateId = "warehouse-pro";

    // ---------------------------------------------------------------- tables
    public const string Categories = "Categories", Units = "Units", Items = "Items", ItemUnits = "ItemUnits", Warehouses = "Warehouses",
        Suppliers = "Suppliers", Recipients = "Recipients", Documents = "Documents", DocumentLines = "DocumentLines",
        StockMovements = "StockMovements", StockBalances = "StockBalances", StockCounts = "StockCounts", StockCountLines = "StockCountLines",
        StockAdjustments = "StockAdjustments", Settings = "InventorySettings", NumberSeries = "NumberSeries", AlertRules = "AlertRules",
        Alerts = "Alerts", CustomLists = "CustomLists";

    // ---------------------------------------------------------------- document types / statuses
    public const string TypeIn = "وارد", TypeOut = "صادر", TypeTransfer = "تحويل", TypeAdjust = "تسوية";
    public static readonly string[] DocumentTypes = [TypeIn, TypeOut, TypeTransfer, TypeAdjust];

    public const string Draft = "مسودة", Pending = "بانتظار الاعتماد", Approved = "معتمد", Posted = "مرحّل", Rejected = "مرفوض", Cancelled = "ملغي", Reversed = "معكوس";
    public static readonly string[] DocumentStatuses = [Draft, Pending, Approved, Posted, Rejected, Cancelled, Reversed];
    /// <summary>States in which the document header and its lines may still be edited.</summary>
    public static readonly string[] EditableStatuses = [Draft, Rejected];

    public const string MoveIn = "وارد", MoveOut = "صادر", MoveTransferOut = "تحويل صادر", MoveTransferIn = "تحويل وارد", MoveAdjust = "تسوية";
    public static readonly string[] MovementTypes = [MoveIn, MoveOut, MoveTransferOut, MoveTransferIn, MoveAdjust];

    public const string CountDraft = "مسودة", CountPending = "بانتظار الاعتماد", CountApproved = "معتمد", CountRejected = "مرفوض", CountCancelled = "ملغي", CountAdjusted = "مسوّى";
    public static readonly string[] CountStatuses = [CountDraft, CountPending, CountApproved, CountRejected, CountCancelled, CountAdjusted];

    public const string AlertReorder = "حد إعادة الطلب", AlertNegative = "رصيد سالب";
    public const string AlertNew = "جديد", AlertReviewed = "تمت المراجعة", AlertClosed = "مغلق";

    // ---------------------------------------------------------------- fine-grained action keys (deny unless granted)
    public static class Keys
    {
        public const string DocIn = "inv:doc.in", DocOut = "inv:doc.out", DocTransfer = "inv:doc.transfer", DocAdjust = "inv:doc.adjust";
        public const string Submit = "inv:submit", Approve = "inv:approve", Reject = "inv:reject", Cancel = "inv:cancel", Reverse = "inv:reverse";
        public const string PostIn = "inv:post.in", PostOut = "inv:post.out", PostTransfer = "inv:post.transfer", PostAdjust = "inv:post.adjust";
        public const string CountEdit = "inv:count.edit", CountApprove = "inv:count.approve";
        public const string Maintenance = "inv:maintenance", ItemCard = "inv:itemcard";

        public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
        {
            [DocIn] = "إنشاء وتعديل سندات الوارد", [DocOut] = "إنشاء وتعديل سندات الصادر", [DocTransfer] = "إنشاء وتعديل سندات التحويل",
            [DocAdjust] = "إنشاء وتعديل سندات التسوية", [Submit] = "إرسال المستند للاعتماد", [Approve] = "اعتماد المستندات",
            [Reject] = "رفض المستندات", [Cancel] = "إلغاء المستندات", [Reverse] = "عكس المستندات المرحّلة",
            [PostIn] = "ترحيل الوارد", [PostOut] = "ترحيل الصادر", [PostTransfer] = "ترحيل التحويلات", [PostAdjust] = "ترحيل التسويات",
            [CountEdit] = "إعداد الجرد وإرساله", [CountApprove] = "اعتماد الجرد", [Maintenance] = "صيانة المخزون (إعادة الاحتساب والفحص)",
            [ItemCard] = "عرض وتصدير كرت الصنف",
        };

        public static string DocFor(string type) => type switch { TypeIn => DocIn, TypeOut => DocOut, TypeTransfer => DocTransfer, _ => DocAdjust };
        public static string PostFor(string type) => type switch { TypeIn => PostIn, TypeOut => PostOut, TypeTransfer => PostTransfer, _ => PostAdjust };
    }

    /// <summary>Fields the engine reads or writes. Removing or retyping any of them is refused by the design validator.</summary>
    public static readonly IReadOnlyDictionary<string, (string Field, FieldType Type)[]> Required = new Dictionary<string, (string, FieldType)[]>
    {
        [Categories] = [("Name", FieldType.ShortText), ("ParentCategoryID", FieldType.Relation)],
        [Units] = [("Name", FieldType.ShortText)],
        [Items] = [("Code", FieldType.ShortText), ("Name", FieldType.ShortText), ("ItemType", FieldType.SingleChoice), ("BaseUnitID", FieldType.Relation), ("CategoryID", FieldType.Relation), ("IsActive", FieldType.Boolean), ("ReorderLevel", FieldType.Decimal)],
        [ItemUnits] = [("ItemID", FieldType.Relation), ("UnitID", FieldType.Relation), ("ConversionFactor", FieldType.Decimal), ("IsBaseUnit", FieldType.Boolean), ("IsActive", FieldType.Boolean)],
        [Warehouses] = [("Name", FieldType.ShortText), ("IsActive", FieldType.Boolean)],
        [Suppliers] = [("Name", FieldType.ShortText)],
        [Recipients] = [("Name", FieldType.ShortText)],
        [Documents] = [("DocumentNumber", FieldType.ShortText), ("DocumentType", FieldType.SingleChoice), ("DocumentDate", FieldType.Date), ("WarehouseID", FieldType.Relation),
            ("SourceWarehouseID", FieldType.Relation), ("DestinationWarehouseID", FieldType.Relation), ("SupplierID", FieldType.Relation), ("RecipientID", FieldType.Relation),
            ("Status", FieldType.SingleChoice), ("Reason", FieldType.ShortText), ("CreatedByName", FieldType.ShortText), ("SubmittedBy", FieldType.ShortText), ("SubmittedAt", FieldType.DateTime),
            ("ApprovedBy", FieldType.ShortText), ("ApprovedAt", FieldType.DateTime), ("PostedBy", FieldType.ShortText), ("PostedAt", FieldType.DateTime),
            ("RejectedBy", FieldType.ShortText), ("RejectedAt", FieldType.DateTime), ("RejectionReason", FieldType.ShortText), ("CancelledBy", FieldType.ShortText), ("CancelledAt", FieldType.DateTime),
            ("ReversedBy", FieldType.ShortText), ("ReversedAt", FieldType.DateTime), ("ReversalReason", FieldType.ShortText), ("StockCountID", FieldType.Relation)],
        [DocumentLines] = [("DocumentID", FieldType.Relation), ("LineNo", FieldType.Integer), ("ItemID", FieldType.Relation), ("ItemType", FieldType.ShortText), ("UnitID", FieldType.Relation),
            ("EnteredQuantity", FieldType.Decimal), ("ConversionFactor", FieldType.Decimal), ("BaseQuantity", FieldType.Decimal)],
        [StockMovements] = [("MovementNumber", FieldType.ShortText), ("DocumentID", FieldType.Relation), ("DocumentLineID", FieldType.Relation), ("ItemID", FieldType.Relation), ("WarehouseID", FieldType.Relation),
            ("MovementType", FieldType.SingleChoice), ("Quantity", FieldType.Decimal), ("UnitID", FieldType.Relation), ("ConversionFactor", FieldType.Decimal), ("BaseQuantity", FieldType.Decimal),
            ("BalanceEffect", FieldType.Decimal), ("MovementDate", FieldType.Date), ("PostedAt", FieldType.DateTime), ("PostedBy", FieldType.ShortText), ("ReversalOfMovementID", FieldType.Relation), ("IsReversal", FieldType.Boolean)],
        [StockBalances] = [("ItemID", FieldType.Relation), ("WarehouseID", FieldType.Relation), ("Quantity", FieldType.Decimal), ("LastMovementID", FieldType.Integer)],
        [StockCounts] = [("CountNumber", FieldType.ShortText), ("WarehouseID", FieldType.Relation), ("CountDate", FieldType.Date), ("Status", FieldType.SingleChoice), ("SnapshotAt", FieldType.DateTime),
            ("ApprovedBy", FieldType.ShortText), ("ApprovedAt", FieldType.DateTime), ("AdjustmentDocumentID", FieldType.Relation)],
        [StockCountLines] = [("StockCountID", FieldType.Relation), ("ItemID", FieldType.Relation), ("BookQuantity", FieldType.Decimal), ("ActualQuantity", FieldType.Decimal), ("DifferenceQuantity", FieldType.Decimal)],
        [StockAdjustments] = [("DocumentID", FieldType.Relation), ("StockCountID", FieldType.Relation), ("Reason", FieldType.ShortText), ("PostedAt", FieldType.DateTime)],
        [Settings] = [("AllowNegativeStock", FieldType.Boolean), ("QuantityDecimals", FieldType.Integer), ("RequireApproval", FieldType.Boolean), ("EnableAlerts", FieldType.Boolean)],
        [NumberSeries] = [("DocumentType", FieldType.SingleChoice), ("Prefix", FieldType.ShortText), ("Padding", FieldType.Integer)],
        [AlertRules] = [("AlertType", FieldType.SingleChoice), ("ItemID", FieldType.Relation), ("WarehouseID", FieldType.Relation), ("Threshold", FieldType.Decimal), ("IsActive", FieldType.Boolean)],
        [Alerts] = [("AlertType", FieldType.SingleChoice), ("ItemID", FieldType.Relation), ("WarehouseID", FieldType.Relation), ("Quantity", FieldType.Decimal), ("Threshold", FieldType.Decimal),
            ("Message", FieldType.ShortText), ("Status", FieldType.SingleChoice), ("RaisedAt", FieldType.DateTime)],
        [CustomLists] = [("ListName", FieldType.ShortText), ("Value", FieldType.ShortText)],
    };

    /// <summary>Tables written only by the inventory engine (users and automation may read them, never write).</summary>
    public static readonly string[] EngineOnlyTables = [StockMovements, StockBalances, StockAdjustments];
}
