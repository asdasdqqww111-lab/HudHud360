using HudHud360.Domain.Data;

namespace HudHud360.Domain.Platform;

/// <summary>
/// Marks a system whose design contains the «هدهد مخزن» template. When enabled the warehouse engine
/// guards the movement table and owns the stored balance on items atomically.
/// </summary>
public sealed class WarehouseModuleDef
{
    public bool Enabled { get; set; }
    /// <summary>Module structure version (independent of the platform version).</summary>
    public int Version { get; set; } = WarehouseSchema.Version;
}

/// <summary>
/// Fixed internal names for the «هدهد مخزن» (HudHud Warehouse) template.
/// Display names are set per-field in the template and stay fully editable; the internal names below
/// are what the engine, reports and relations reference and must not be renamed.
/// Structure version is independent of the platform version.
/// </summary>
public static class WarehouseSchema
{
    public const int Version = 1;
    public const string TemplateId = "hudhud-warehouse";
    public const string SystemName = "هدهد مخزن";
    public const string TemplateName = "هدهد مخزن — نظام إدارة المخزون";

    // ---------------------------------------------------------------- tables
    public const string Items = "Items";
    public const string StockMovements = "StockMovements";

    // ---------------------------------------------------------------- movements
    public const string TypeIn = "وارد";
    public const string TypeOut = "صادر";
    public static readonly string[] MovementTypes = [TypeIn, TypeOut];

    public const string StatusActive = "ساري";
    public const string StatusCancelled = "ملغي";
    public static readonly string[] MovementStatuses = [StatusActive, StatusCancelled];

    // ---------------------------------------------------------------- fine-grained action keys (deny unless granted)
    public static class Keys
    {
        public const string DocIn = "wh:doc.in";
        public const string DocOut = "wh:doc.out";
        public const string EditMovement = "wh:movement.edit";
        public const string CancelMovement = "wh:movement.cancel";
        public const string ItemCard = "wh:itemcard";
        public const string Count = "wh:count";

        public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
        {
            [DocIn] = "إنشاء وحفظ حركات الوارد",
            [DocOut] = "إنشاء وحفظ حركات الصادر",
            [EditMovement] = "تعديل الحركات السابقة",
            [CancelMovement] = "إلغاء الحركات",
            [ItemCard] = "عرض وتصدير كرت الصنف وسجل حركاته",
            [Count] = "إعداد تقرير الجرد",
        };
    }

    /// <summary>Tables the warehouse engine reads or writes. The design validator refuses removal or retyping.</summary>
    public static readonly IReadOnlyDictionary<string, (string Field, FieldType Type)[]> Required = new Dictionary<string, (string, FieldType)[]>
    {
        [Items] =
        [
            ("Name", FieldType.ShortText),
            ("ItemType", FieldType.ShortText),
            ("Unit", FieldType.ShortText),
            ("IsActive", FieldType.Boolean),
            ("Notes", FieldType.LongText),
            ("Balance", FieldType.Decimal),
        ],
        [StockMovements] =
        [
            ("MovementDate", FieldType.Date),
            ("ItemID", FieldType.Relation),
            ("ItemType", FieldType.ShortText),
            ("Unit", FieldType.ShortText),
            ("InboundQty", FieldType.Decimal),
            ("OutboundQty", FieldType.Decimal),
            ("MovementType", FieldType.SingleChoice),
            ("Supplier", FieldType.ShortText),
            ("Recipient", FieldType.ShortText),
            ("ReceivedBy", FieldType.ShortText),
            ("ReceiptRef", FieldType.ShortText),
            ("Notes", FieldType.LongText),
            ("Status", FieldType.SingleChoice),
        ],
    };

    /// <summary>Tables the engine owns (read-only to the user; written by the engine atomically).</summary>
    public static readonly string[] EngineOnlyTables = [];
}
