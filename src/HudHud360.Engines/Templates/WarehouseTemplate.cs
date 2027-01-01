using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using S = HudHud360.Domain.Platform.InventorySchema;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Native template «هدهد — إدارة المخازن» (Product ID: warehouse-pro): a complete multi-warehouse inventory
/// system built entirely on the platform's existing engines. Structure only — no demo or operational data.
/// The inventory engine (InventoryService) owns the operational tables (movements, balances, adjustments,
/// alerts) and enforces the document workflow, units/conversions, counts, reversals and fine-grained RBAC.
/// This template defines the data model, relations, forms, screens, reports, dashboards and roles that the
/// engine reads and writes; it contains no business logic itself.
/// </summary>
public static class WarehouseTemplate
{
    public const string Id = S.TemplateId;
    public const string Name = "هدهد — إدارة المخازن";
    public const string SystemName = "هدهد لإدارة المخازن";

    private const TablePermission RO = TablePermission.View | TablePermission.Print | TablePermission.Export | TablePermission.Search | TablePermission.Filter;
    private const TablePermission VIEW_APPROVE = RO | TablePermission.Approve;
    private const TablePermission RW = RO | TablePermission.Add | TablePermission.Edit | TablePermission.Attach;
    private const TablePermission RW_APPROVE = RW | TablePermission.Approve | TablePermission.Reject;
    private const TablePermission RWD = RW | TablePermission.Delete;
    private const TablePermission Full = RWD | TablePermission.Approve | TablePermission.Reject | TablePermission.Import | TablePermission.Archive | TablePermission.Restore;

    private sealed class Ctx
    {
        public readonly SystemDesign D = new();
        public readonly Dictionary<string, TableDef> T = [];
        public readonly Dictionary<string, RelationDef> Rel = [];
        public TableDef this[string name] => T[name];
        public FieldDef F(string table, string field) => T[table].Field(field) ?? throw new InvalidOperationException($"{table}.{field}");
    }

    public static TemplateResult Build()
    {
        var x = new Ctx();
        var d = x.D;
        d.Inventory = new InventoryModuleDef { Enabled = true };
        d.Theme = new ThemeDef
        {
            Name = Name, IsDark = true, Primary = "#F5A623", Accent = "#F5A623",
            Background = "#0C0E12", Surface = "#16181D", Text = "#F5F5F5", MutedText = "#A7A9AD",
            Border = "#454A55", InputBackground = "#20232A", InputBorder = "#454A55"
        };
        d.Settings.RightToLeft = true;
        d.Settings.Language = "ar";
        d.Settings.RequireDeleteReason = true;
        Tables(x);
        Relations(x);
        Tune(x);
        var forms = Forms(x);
        var screens = Screens(x, forms);
        Reports(x);
        Queries(x);
        Rules(x);
        Workflows(x);
        Navigation(x, screens);
        return new TemplateResult { Design = d, Roles = Roles(x) };
    }

    // ================================================================== tables
    private static TableDef Table(Ctx x, string name, string display, string icon, string fields, string? description = null)
    {
        var t = DesignOps.AddTable(x.D, display, name, withNameField: false);
        t.Icon = icon; t.Description = description;
        FieldSpec.AddFields(x.D, t, fields);
        x.T[name] = t;
        return t;
    }

    private static void Tables(Ctx x)
    {
        Table(x, S.Categories, "التصنيفات", "🗂",
            "Name|اسم التصنيف|text*;IsActive|نشط|bool;Description|الوصف|long",
            "تصنيفات هرمية للأصناف (تصنيف أب اختياري).");
        Table(x, S.Units, "الوحدات", "📐",
            "Name|اسم الوحدة|text*;IsActive|نشط|bool;Description|الوصف|long",
            "وحدات القياس. تُحدَّد معامل التحويل لكل وحدة مقابل الوحدة الأساسية لكل صنف.");
        Table(x, S.Items, "الأصناف", "📦",
            "Code|رمز الصنف|text*!;Name|اسم الصنف|text*;ItemType|نوع الصنف|choice(مخزني/خدمي/مواد أولية/منتجات);" +
            "IsActive|نشط|bool;ReorderLevel|حد إعادة الطلب|dec;Description|الوصف|long",
            "كل صنف له وحدة أساسية ووحدات مقترنة بمعاملات تحويل. الرصيد يُحفَظ مركزياً في جدول الأرصدة وتُحدََّث ذرياً من الحركات المرحّلة.");
        Table(x, S.ItemUnits, "وحدات الصنف", "🔗",
            "ConversionFactor|معامل التحويل|dec*;IsBaseUnit|هل وحدة أساسية|bool;IsActive|نشط|bool",
            "معامل التحويل من كل وحدة إلى الوحدة الأساسية. الوحدة الأساسية معاملها ١.");
        Table(x, S.Warehouses, "المخازن", "🏬",
            "Name|اسم المخزن|text*;Code|رمز المخزن|text;IsActive|نشط|bool;Location|الموقع|text;Manager|المسؤول|text;Notes|ملاحظات|long",
            "مخازن غير محدودة. كل مستند يُرسَل إلى مخزن واحد (الوارد/الصادر) أو بين مخازن (التحويل).");
        Table(x, S.Suppliers, "الموردون", "🚚",
            "Name|اسم المورد|text*;Contact|جهة الاتصال|text;Phone|الهاتف|text;Notes|ملاحظات|long",
            "الموردون الذين تُرسَل إليهم سندات الوارد.");
        Table(x, S.Recipients, "الجهات المستلمة", "📥",
            "Name|اسم الجهة|text*;Contact|جهة الاتصال|text;Phone|الهاتف|text;Notes|ملاحظات|long",
            "الجهات التي تُستلم منها سندات الصادر.");
        Table(x, S.Documents, "المستندات", "📄",
            "DocumentNumber|رقم المستند|text;DocumentType|نوع المستند|choice(وارد/صادر/تحويل/تسوية)*;DocumentDate|تاريخ المستند|date*;" +
            "Status|الحالة|choice(مسودة/بانتظار الاعتماد/معتمد/مرحّل/مرفوض/ملغي/معكوس);Reason|السبب|text;" +
            "CreatedByName|المُنشِئ|text;SubmittedBy|المُرسَل|text;SubmittedAt|وقت الإرسال|datetime;ApprovedBy|المُعتمِد|text;ApprovedAt|وقت الاعتماد|datetime;" +
            "PostedBy|المُرحِّل|text;PostedAt|وقت الترحيل|datetime;RejectedBy|الرافض|text;RejectedAt|وقت الرفض|datetime;RejectionReason|سبب الرفض|text;" +
            "CancelledBy|المُلقِّي|text;CancelledAt|وقت الإلغاء|datetime;ReversedBy|المُعكِس|text;ReversedAt|وقت العكس|datetime;ReversalReason|سبب العكس|text;Notes|ملاحظات|long",
            "سندات الوارد/الصادر/التحويل/التسوية بدورة اعتماد وترحيل. يُنشئ المحرك رقم المستند تلقائياً ولا يُعدَّل يدوياً.");
        Table(x, S.DocumentLines, "بنود المستندات", "📋",
            "LineNo|رقم البند|int;ItemType|نوع الصنف|text;EnteredQuantity|الكمية المُدخلة|dec;ConversionFactor|معامل التحويل|dec;BaseQuantity|الكمية الأساسية|dec;Notes|ملاحظات|long",
            "بنود المستند. تُحوَّل الكمية المُدخلة إلى الكمية الأساسية بضربها في معامل التحويل المرتبط بالوحدة.");
        Table(x, S.StockMovements, "حركات المخزون", "↔",
            "MovementNumber|رقم الحركة|text;MovementType|نوع الحركة|choice(وارد/صادر/تحويل صادر/تحويل وارد/تسوية)*;" +
            "Quantity|الكمية|dec;ConversionFactor|معامل التحويل|dec;BaseQuantity|الكمية الأساسية|dec;BalanceEffect|الأثر على الرصيد|dec;" +
            "MovementDate|تاريخ الحركة|date;PostedAt|وقت الترحيل|datetime;PostedBy|المُرحِّل|text;IsReversal|هل عكس|bool;Notes|ملاحظات|long",
            "سجل الحركات النهائي الذي يكتبه المحرك عند الترحيل. حركات نهائية لا تُعدَّل وتُحفَظ (العكس ينشئ حركة جديدة).");
        Table(x, S.StockBalances, "أرصدة المخزون", "⚖",
            "Quantity|الرصيد|dec;LastMovementID|آخر حركة|int",
            "الرصيد المركز لكل صنف/مخزن. يُحدَّث ذرياً عند كل ترحيل ويمكن إعادة احتسابه من الحركات (المصدر النهائي).");
        Table(x, S.StockCounts, "الجرد", "🔢",
            "CountNumber|رقم الجرد|text;CountDate|تاريخ الجرد|date;Status|الحالة|choice(مسودة/بانتظار الاعتماد/معتمد/مرفوض/ملغي/مسوّى);" +
            "SnapshotAt|وقت اللقطة|datetime;ApprovedBy|المُعتمِد|text;ApprovedAt|وقت الاعتماد|datetime;Notes|ملاحظات|long",
            "جرد المخزون. يُحمَّل الرصيد الدفتري تلقائياً؛ لا تغيّر الموافقة الأرصدة إلا عند ترحيل التسوية.");
        Table(x, S.StockCountLines, "بنود الجرد", "📑",
            "BookQuantity|الرصيد الدفتري|dec;ActualQuantity|الكمية الفعلية|dec;DifferenceQuantity|الفرق|dec",
            "مقارنة الرصيد الدفتري بالكمية الفعلية. الفرق = الفعلية − الدفتري.");
        Table(x, S.StockAdjustments, "التسويات", "🔧",
            "Reason|السبب|text;PostedAt|وقت الترحيل|datetime",
            "تسوية تنشأ من الجرد المعتمد وتُرحَّل كحركة تسوية لتصحيح الرصيد.");
        Table(x, S.Settings, "إعدادات المخزون", "🛠",
            "AllowNegativeStock|السماح بالرصيد السالب|bool;QuantityDecimals|منازل الكميات العشرية|int;RequireApproval|اشتراط الاعتماد|bool;EnableAlerts|تفعيل التنبيهات|bool;Notes|ملاحظات|long",
            "سجل واحد نشط. القيم الافتراضية: السماح بالسالب، ٣ منازل، الاعتماد مطلوب، التنبيهات مفعّلة.");
        Table(x, S.NumberSeries, "ترقيم المستندات", "🔢",
            "DocumentType|نوع المستند|choice(وارد/صادر/تحويل/تسوية)*;Prefix|البادئة|text;Padding|عدد الأرقام|int",
            "سلسلة ترقيم منفصلة لكل نوع مستند (وارد/صادر/تحويل/تسوية).");
        Table(x, S.AlertRules, "قواعد التنبيه", "🔔",
            "AlertType|نوع التنبيه|choice(حد إعادة الطلب/رصيد سالب)*;Threshold|الحد|dec;IsActive|نشط|bool",
            "قواعد التنبيه على حد إعادة الطلب أو الرصيد السالب (لكل صنف/مخزن أو جميعها).");
        Table(x, S.Alerts, "التنبيهات", "🔔",
            "AlertType|نوع التنبيه|choice(حد إعادة الطلب/رصيد سالب)*;Quantity|الكمية|dec;Threshold|الحد|dec;Message|الرسالة|text;Status|الحالة|choice(جديد/تمت المراجعة/مغلق);RaisedAt|وقت الإشعار|datetime",
            "التنبيهات التي ينشئها المحرك من الأرصدة الحقيقية.");
        Table(x, S.CustomLists, "قوائم مخصصة", "📑",
            "ListName|اسم القائمة|text;Value|القيمة|text",
            "قوائم قيم مخصصة للاستخدام العام.");
    }

    // ================================================================== relations
    private static FieldDef Rel(Ctx x, string parent, string child, string fk, string display, bool required = false, ReferentialAction del = ReferentialAction.Restrict)
    {
        var rel = DesignOps.AddRelation(x.D, x[parent], x[child], RelationType.OneToMany, del, $"{x[parent]} ← {x[child]} ({display})");
        var f = x[child].Field(rel.ForeignKeyFieldId!)!;
        f.Name = fk; f.DisplayName = display; f.Required = required && del != ReferentialAction.SetNull;
        rel.Name = $"{child}_{fk}";
        x.Rel[$"{child}.{fk}"] = rel;
        return f;
    }

    private static void Relations(Ctx x)
    {
        Rel(x, S.Categories, S.Categories, "ParentCategoryID", "التصنيف الأب", del: ReferentialAction.SetNull);
        Rel(x, S.Categories, S.Items, "CategoryID", "التصنيف");
        Rel(x, S.Units, S.Items, "BaseUnitID", "الوحدة الأساسية", required: true);
        Rel(x, S.Items, S.ItemUnits, "ItemID", "الصنف", required: true);
        Rel(x, S.Units, S.ItemUnits, "UnitID", "الوحدة", required: true);
        Rel(x, S.Warehouses, S.Documents, "WarehouseID", "المخزن");
        Rel(x, S.Warehouses, S.Documents, "SourceWarehouseID", "المخزن المصدر");
        Rel(x, S.Warehouses, S.Documents, "DestinationWarehouseID", "المخزن الواصل");
        Rel(x, S.Suppliers, S.Documents, "SupplierID", "المورد");
        Rel(x, S.Recipients, S.Documents, "RecipientID", "الجهة المستلمة");
        Rel(x, S.StockCounts, S.Documents, "StockCountID", "الجرد");
        Rel(x, S.Documents, S.DocumentLines, "DocumentID", "المستند", required: true, del: ReferentialAction.Cascade);
        Rel(x, S.Items, S.DocumentLines, "ItemID", "الصنف", required: true);
        Rel(x, S.Units, S.DocumentLines, "UnitID", "الوحدة", required: true);
        Rel(x, S.Documents, S.StockMovements, "DocumentID", "المستند");
        Rel(x, S.DocumentLines, S.StockMovements, "DocumentLineID", "البند");
        Rel(x, S.Items, S.StockMovements, "ItemID", "الصنف", required: true);
        Rel(x, S.Warehouses, S.StockMovements, "WarehouseID", "المخزن", required: true);
        Rel(x, S.Units, S.StockMovements, "UnitID", "الوحدة", required: true);
        Rel(x, S.StockMovements, S.StockMovements, "ReversalOfMovementID", "الحركة المعكوسة");
        Rel(x, S.Items, S.StockBalances, "ItemID", "الصنف", required: true);
        Rel(x, S.Warehouses, S.StockBalances, "WarehouseID", "المخزن", required: true);
        Rel(x, S.Warehouses, S.StockCounts, "WarehouseID", "المخزن", required: true);
        Rel(x, S.Documents, S.StockCounts, "AdjustmentDocumentID", "مستند التسوية");
        Rel(x, S.StockCounts, S.StockCountLines, "StockCountID", "الجرد", required: true, del: ReferentialAction.Cascade);
        Rel(x, S.Items, S.StockCountLines, "ItemID", "الصنف", required: true);
        Rel(x, S.Documents, S.StockAdjustments, "DocumentID", "المستند");
        Rel(x, S.StockCounts, S.StockAdjustments, "StockCountID", "الجرد");
        Rel(x, S.Items, S.AlertRules, "ItemID", "الصنف");
        Rel(x, S.Warehouses, S.AlertRules, "WarehouseID", "المخزن");
        Rel(x, S.Items, S.Alerts, "ItemID", "الصنف");
        Rel(x, S.Warehouses, S.Alerts, "WarehouseID", "المخزن");
    }

    // ================================================================== field tuning
    private static void Order(TableDef t, params string[] names)
    {
        var i = 0;
        foreach (var n in names) if (t.Field(n) is { } f) f.Order = i++;
        foreach (var f in t.Fields.Where(f => !names.Contains(f.Name)).OrderBy(f => f.Order)) f.Order = i++;
    }
    private static void ReadOnly(TableDef t, params string[] names) { foreach (var n in names) t.Field(n)!.ReadOnly = true; }

    private static void Tune(Ctx x)
    {
        foreach (var t in x.T.Values)
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Decimal)) f.Settings.Decimals = null;
        foreach (var t in x.T.Values)
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Boolean && f.Name is "IsActive" or "IsBaseUnit")) f.DefaultValue = "true";

        // engine-computed fields are read-only in the UI (the guard enforces at the engine level)
        ReadOnly(x[S.Documents], "DocumentNumber", "Status", "CreatedByName", "SubmittedBy", "SubmittedAt", "ApprovedBy", "ApprovedAt", "PostedBy", "PostedAt", "RejectedBy", "RejectedAt", "RejectionReason", "CancelledBy", "CancelledAt", "ReversedBy", "ReversedAt", "ReversalReason");
        ReadOnly(x[S.DocumentLines], "LineNo", "ItemType", "ConversionFactor", "BaseQuantity", "Notes");
        ReadOnly(x[S.StockMovements], "MovementNumber", "MovementType", "Quantity", "ConversionFactor", "BaseQuantity", "BalanceEffect", "MovementDate", "PostedAt", "PostedBy", "IsReversal", "Notes");
        ReadOnly(x[S.StockBalances], "Quantity", "LastMovementID");
        ReadOnly(x[S.StockCounts], "CountNumber", "Status", "SnapshotAt", "ApprovedBy", "ApprovedAt");
        ReadOnly(x[S.StockCountLines], "BookQuantity", "DifferenceQuantity");
        ReadOnly(x[S.StockAdjustments], "PostedAt");
        ReadOnly(x[S.Alerts], "AlertType", "Quantity", "Threshold", "RaisedAt");

        x.F(S.Documents, "DocumentDate").DefaultValue = "=TODAY()";
        x.F(S.Documents, "Status").DefaultValue = S.Draft;
        x.F(S.Documents, "DocumentType").DefaultValue = S.TypeIn;
        x.F(S.Settings, "AllowNegativeStock").DefaultValue = "true";
        x.F(S.Settings, "QuantityDecimals").DefaultValue = "3";
        x.F(S.Settings, "QuantityDecimals").Settings.Min = 0; x.F(S.Settings, "QuantityDecimals").Settings.Max = 6;
        x.F(S.Settings, "RequireApproval").DefaultValue = "true";
        x.F(S.Settings, "EnableAlerts").DefaultValue = "true";
        x.F(S.NumberSeries, "Padding").DefaultValue = "6";
        x.F(S.StockCounts, "CountDate").DefaultValue = "=TODAY()";
        x.F(S.StockCounts, "Status").DefaultValue = S.CountDraft;
        x.F(S.Alerts, "Status").DefaultValue = S.AlertNew;

        // list columns
        x.F(S.StockMovements, "DocumentID").HiddenInLists = true;
        x.F(S.StockMovements, "DocumentLineID").HiddenInLists = true;
        x.F(S.StockMovements, "UnitID").HiddenInLists = false;
        x.F(S.StockBalances, "LastMovementID").HiddenInLists = true;

        Order(x[S.Categories], "Name", "ParentCategoryID", "IsActive", "Description");
        Order(x[S.Units], "Name", "IsActive", "Description");
        Order(x[S.Items], "Code", "Name", "ItemType", "CategoryID", "BaseUnitID", "IsActive", "ReorderLevel", "Description");
        Order(x[S.ItemUnits], "ItemID", "UnitID", "ConversionFactor", "IsBaseUnit", "IsActive");
        Order(x[S.Warehouses], "Code", "Name", "IsActive", "Location", "Manager", "Notes");
        Order(x[S.Suppliers], "Name", "Contact", "Phone", "Notes");
        Order(x[S.Recipients], "Name", "Contact", "Phone", "Notes");
        Order(x[S.Documents], "DocumentNumber", "DocumentType", "DocumentDate", "WarehouseID", "SupplierID", "RecipientID", "SourceWarehouseID", "DestinationWarehouseID", "Status", "Reason", "Notes");
        Order(x[S.DocumentLines], "LineNo", "ItemID", "UnitID", "ItemType", "EnteredQuantity", "ConversionFactor", "BaseQuantity");
        Order(x[S.StockMovements], "MovementNumber", "MovementDate", "MovementType", "ItemID", "WarehouseID", "UnitID", "Quantity", "BaseQuantity", "BalanceEffect", "DocumentID", "IsReversal");
        Order(x[S.StockBalances], "ItemID", "WarehouseID", "Quantity", "LastMovementID");
        Order(x[S.StockCounts], "CountNumber", "CountDate", "WarehouseID", "Status", "SnapshotAt", "Notes");
        Order(x[S.StockCountLines], "StockCountID", "ItemID", "BookQuantity", "ActualQuantity", "DifferenceQuantity");
        Order(x[S.StockAdjustments], "StockCountID", "DocumentID", "Reason", "PostedAt");
        Order(x[S.Settings], "AllowNegativeStock", "QuantityDecimals", "RequireApproval", "EnableAlerts", "Notes");
        Order(x[S.NumberSeries], "DocumentType", "Prefix", "Padding");
        Order(x[S.AlertRules], "AlertType", "ItemID", "WarehouseID", "Threshold", "IsActive");
        Order(x[S.Alerts], "AlertType", "ItemID", "WarehouseID", "Quantity", "Threshold", "Message", "Status", "RaisedAt");
        Order(x[S.CustomLists], "ListName", "Value");

        foreach (var (table, fn) in new (string, string)[] { (S.Categories, "Name"), (S.Units, "Name"), (S.Items, "Name"), (S.ItemUnits, "UnitID"), (S.Warehouses, "Name"), (S.Suppliers, "Name"), (S.Recipients, "Name"), (S.Documents, "DocumentNumber"), (S.DocumentLines, "LineNo"), (S.StockMovements, "MovementNumber"), (S.StockBalances, "ItemID"), (S.StockCounts, "CountNumber"), (S.StockCountLines, "ItemID"), (S.StockAdjustments, "StockCountID"), (S.Settings, "AllowNegativeStock"), (S.NumberSeries, "DocumentType"), (S.AlertRules, "AlertType"), (S.Alerts, "AlertType"), (S.CustomLists, "ListName") })
            x[table].DisplayFieldId = x.F(table, fn).Id;

        IndexDef Ix(Ctx c, string table, bool unique, params string[] fields) => new() { Name = string.Join("_", fields), Unique = unique, FieldIds = fields.Select(f => c.F(table, f).Id).ToList() };
        x[S.Documents].Indexes.Add(Ix(x, S.Documents, false, "DocumentType", "Status"));
        x[S.Documents].Indexes.Add(Ix(x, S.Documents, false, "WarehouseID", "DocumentDate"));
        x[S.Documents].Indexes.Add(Ix(x, S.Documents, false, "SupplierID"));
        x[S.Documents].Indexes.Add(Ix(x, S.Documents, false, "RecipientID"));
        x[S.DocumentLines].Indexes.Add(Ix(x, S.DocumentLines, false, "DocumentID", "LineNo"));
        x[S.StockMovements].Indexes.Add(Ix(x, S.StockMovements, false, "ItemID", "MovementDate"));
        x[S.StockMovements].Indexes.Add(Ix(x, S.StockMovements, false, "WarehouseID", "MovementDate"));
        x[S.StockMovements].Indexes.Add(Ix(x, S.StockMovements, false, "MovementType", "MovementDate"));
        x[S.StockBalances].Indexes.Add(Ix(x, S.StockBalances, true, "ItemID", "WarehouseID"));
        x[S.StockCountLines].Indexes.Add(Ix(x, S.StockCountLines, false, "StockCountID", "ItemID"));
        x[S.Items].Indexes.Add(Ix(x, S.Items, false, "Code"));
        x.F(S.Documents, "DocumentDate").Indexed = true;
        x.F(S.StockMovements, "MovementDate").Indexed = true;
        x.F(S.StockBalances, "ItemID").Indexed = true;
    }

    // ================================================================== forms
    private static FormFieldDef FF(Ctx x, string table, string field, string? label = null, bool ro = false, bool hidden = false, string? def = null, int span = 1, bool? required = null) =>
        new() { FieldId = x.F(table, field).Id, Label = label, ReadOnly = ro || x.F(table, field).ReadOnly, Hidden = hidden, DefaultValue = def, ColumnSpan = span, Required = required };

    private sealed record FormSet(FormDef Inbound, FormDef Outbound, FormDef Transfer, FormDef Adjust, Dictionary<string, FormDef> ByTable);

    private static FormSet Forms(Ctx x)
    {
        // InboundForm: first section carries exactly [رقم الحركة, التاريخ, المخزن, المورد, الملاحظة]
        var fin = new FormDef { Name = "InboundForm", Title = "سند وارد", TableId = x[S.Documents].Id, Width = 860, AllowDrafts = true };
        var s0 = new FormSection { Title = "بيانات المستند", Columns = 2 };
        s0.Fields.Add(FF(x, S.Documents, "DocumentNumber", "رقم الحركة", ro: true));
        s0.Fields.Add(FF(x, S.Documents, "DocumentDate", "التاريخ", required: true));
        s0.Fields.Add(FF(x, S.Documents, "WarehouseID", "المخزن", required: true));
        s0.Fields.Add(FF(x, S.Documents, "SupplierID", "المورد"));
        s0.Fields.Add(FF(x, S.Documents, "Reason", "الملاحظة", span: 2));
        fin.Sections.Add(s0);
        var s1 = new FormSection { Title = "التفاصيل والحالة", Columns = 2 };
        s1.Fields.Add(FF(x, S.Documents, "DocumentType", "نوع المستند", ro: true));
        s1.Fields.Add(FF(x, S.Documents, "Status", "الحالة", ro: true));
        s1.Fields.Add(FF(x, S.Documents, "RecipientID", "الجهة المستلمة"));
        s1.Fields.Add(FF(x, S.Documents, "Notes", "ملاحظات", span: 2));
        fin.Sections.Add(s1);
        fin.ChildRelationIds = [x.Rel[$"{S.DocumentLines}.DocumentID"].Id];
        x.D.Forms.Add(fin);

        FormDef DocForm(string name, string title)
        {
            var f = new FormDef { Name = name, Title = title, TableId = x[S.Documents].Id, Width = 860, AllowDrafts = true };
            var sec = new FormSection { Title = title, Columns = 2 };
            sec.Fields.Add(FF(x, S.Documents, "DocumentNumber", "رقم المستند", ro: true));
            sec.Fields.Add(FF(x, S.Documents, "DocumentType", "نوع المستند", ro: true));
            sec.Fields.Add(FF(x, S.Documents, "DocumentDate", "التاريخ", required: true));
            sec.Fields.Add(FF(x, S.Documents, "WarehouseID", "المخزن", required: true));
            sec.Fields.Add(FF(x, S.Documents, "SupplierID", "المورد"));
            sec.Fields.Add(FF(x, S.Documents, "RecipientID", "الجهة المستلمة"));
            sec.Fields.Add(FF(x, S.Documents, "SourceWarehouseID", "المخزن المصدر"));
            sec.Fields.Add(FF(x, S.Documents, "DestinationWarehouseID", "المخزن الواصل"));
            sec.Fields.Add(FF(x, S.Documents, "Reason", "السبب", span: 2));
            sec.Fields.Add(FF(x, S.Documents, "Notes", "ملاحظات", span: 2));
            f.Sections.Add(sec);
            f.ChildRelationIds = [x.Rel[$"{S.DocumentLines}.DocumentID"].Id];
            x.D.Forms.Add(f);
            return f;
        }
        var fout = DocForm("OutboundForm", "سند صادر");
        var ftr = DocForm("TransferForm", "سند تحويل");
        var fadj = DocForm("AdjustForm", "سند تسوية");

        var byTable = new Dictionary<string, FormDef>();
        foreach (var name in new[] { S.Categories, S.Units, S.Items, S.ItemUnits, S.Warehouses, S.Suppliers, S.Recipients, S.DocumentLines, S.StockBalances, S.StockCounts, S.StockCountLines, S.StockAdjustments, S.Settings, S.NumberSeries, S.AlertRules, S.Alerts, S.CustomLists })
            byTable[name] = DesignOps.GenerateForm(x.D, x[name]);
        byTable[S.Items].ChildRelationIds = [x.Rel[$"{S.ItemUnits}.ItemID"].Id, x.Rel[$"{S.StockBalances}.ItemID"].Id];
        byTable[S.Items].Width = 760;
        byTable[S.Settings].AllowDrafts = false;
        byTable[S.Alerts].AllowDrafts = false;
        byTable[S.StockAdjustments].AllowDrafts = false;
        return new FormSet(fin, fout, ftr, fadj, byTable);
    }

    // ================================================================== screen helpers
    private static ComponentDef C(ComponentType type, string name, double x, double y, double w, double h, string? text = null) =>
        new() { Type = type, Name = name, X = x, Y = y, Width = w, Height = h, Text = text };
    private static ActionStep A(ActionType t, params (string K, string V)[] p) => new() { Type = t, Params = p.ToDictionary(v => v.K, v => v.V) };
    private static ComponentDef Btn(string name, double x, double y, double w, string text, params ActionStep[] steps)
    {
        var b = C(ComponentType.Button, name, x, y, w, 36, text);
        b.Events["Click"] = [.. steps];
        return b;
    }
    private static ComponentDef Title(string text)
    {
        var l = C(ComponentType.Label, "lblTitle", 20, 12, 1160, 40, text);
        l.Props[PropKeys.FontSize] = "22"; l.Props[PropKeys.FontWeight] = "Bold";
        return l;
    }
    private static ComponentDef Grid(string name, TableDef t, FormDef? form, double x, double y, double w, double h, ConditionNode? filter = null, string? columns = null, bool readOnly = false)
    {
        var g = C(ComponentType.DataGrid, name, x, y, w, h);
        g.Props[PropKeys.TableId] = t.Id; g.Props[PropKeys.PageSize] = "50"; g.Props[PropKeys.ShowToolbar] = "compact";
        if (form is not null) { g.Props[PropKeys.FormId] = form.Id; g.Events["RowDoubleClick"] = [A(ActionType.OpenRecord, ("FormId", form.Id), ("TableId", t.Id))]; }
        if (filter is not null) g.Props[PropKeys.Filter] = Json.Serialize(filter, false);
        if (columns is not null) g.Props[PropKeys.Columns] = columns;
        if (readOnly) { g.Props[PropKeys.AllowAdd] = "false"; g.Props[PropKeys.AllowDelete] = "false"; }
        return g;
    }
    private static ScreenDef Screen(Ctx x, string name, string title, string icon, ScreenKind kind = ScreenKind.Page)
    {
        var s = new ScreenDef { Name = name, Title = title, Icon = icon, Kind = kind };
        x.D.Screens.Add(s);
        return s;
    }
    private static void Z(ScreenDef s) { for (var i = 0; i < s.Components.Count; i++) s.Components[i].ZIndex = i; }
    private static ScreenDef ListScreen(Ctx x, string table, FormDef form, bool readOnly = false, string? title = null)
    {
        var s = DesignOps.GenerateListScreen(x.D, x[table], form);
        if (title is not null) { s.Title = title; if (s.FindComponent("lblTitle") is { } l) l.Text = title; }
        if (readOnly)
        {
            s.Components.RemoveAll(c => c.Name is "btnAdd" or "btnDelete" or "btnAttach");
            if (s.FindComponent("btnEdit") is { } e) e.Text = "عرض";
            if (s.FindComponent("grid") is { } g) { g.Props[PropKeys.AllowAdd] = "false"; g.Props[PropKeys.AllowDelete] = "false"; }
        }
        return s;
    }

    private static Dictionary<string, ScreenDef> Screens(Ctx x, FormSet forms)
    {
        var sc = new Dictionary<string, ScreenDef>();
        sc["dashboard"] = Dashboard(x);
        sc["in"] = DocumentScreen(x, forms.Inbound, "InboundScreen", "الوارد", "📥", S.TypeIn, "SupplierID");
        sc["out"] = DocumentScreen(x, forms.Outbound, "OutboundScreen", "الصادر", "📤", S.TypeOut, "RecipientID");
        sc["transfer"] = DocumentScreen(x, forms.Transfer, "TransferScreen", "التحويل", "🔁", S.TypeTransfer, null);
        sc["adjust"] = DocumentScreen(x, forms.Adjust, "AdjustScreen", "التسوية", "🔧", S.TypeAdjust, null);
        sc["items"] = ItemsScreen(x, forms.ByTable[S.Items]);
        sc["stock"] = StockScreen(x);
        sc["count"] = CountScreen(x, forms.ByTable[S.StockCounts]);
        return sc;
    }

    private static ScreenDef DocumentScreen(Ctx x, FormDef form, string name, string title, string icon, string type, string? counterField)
    {
        var t = x[S.Documents];
        var s = Screen(x, name, title, icon);
        var refresh = A(ActionType.Refresh, ("Target", "grid"));
        var search = C(ComponentType.SearchBox, "txtSearch", 460, 108, 360, 34);
        search.Props[PropKeys.TargetComponent] = "grid"; search.Props[PropKeys.Placeholder] = $"ابحث في {title}...";
        s.Components.AddRange([Title(title), search]);
        double bx = 20; const double by = 62;
        void Add(ComponentDef b) { b.X = bx; b.Y = by; bx += b.Width + 8; s.Components.Add(b); }
        Add(Btn("btnNew", 0, 0, 110, "＋ جديد", A(ActionType.Add, ("TableId", t.Id), ("FormId", form.Id)), refresh));
        Add(Btn("btnOpen", 0, 0, 90, "فتح", A(ActionType.OpenRecord, ("TableId", t.Id), ("FormId", form.Id)), refresh));
        Add(Btn("btnDelete", 0, 0, 110, "حذف", A(ActionType.Delete, ("TableId", t.Id)), refresh));
        Add(Btn("btnExport", 0, 0, 130, "تصدير Excel", A(ActionType.ExportXlsx, ("TableId", t.Id))));
        Add(Btn("btnSubmit", 0, 0, 130, "إرسال", A(ActionType.InventorySubmit, ("TableId", t.Id)), refresh));
        Add(Btn("btnApprove", 0, 0, 130, "اعتماد", A(ActionType.InventoryApprove, ("TableId", t.Id)), refresh));
        Add(Btn("btnPost", 0, 0, 120, "ترحيل", A(ActionType.InventoryPost, ("TableId", t.Id)), refresh));
        Add(Btn("btnReverse", 0, 0, 110, "عكس", A(ActionType.InventoryReverse, ("TableId", t.Id)), refresh));
        var filter = ConditionNode.Compare("DocumentType", CompareOp.Equals, type);
        s.Components.Add(Grid("grid", t, form, 20, 154, 1160, 560, filter,
            "DocumentNumber,DocumentType,DocumentDate,WarehouseID,SupplierID,RecipientID,Status"));
        Z(s);
        return s;
    }

    private static ScreenDef ItemsScreen(Ctx x, FormDef form)
    {
        var s = ListScreen(x, S.Items, form);
        var t = x[S.Items];
        s.Components.Add(Btn("btnCard", 1030, 70, 150, "كرت الصنف",
            A(ActionType.InventoryItemCard, ("TableId", t.Id))));
        if (s.FindComponent("grid") is { } g) { g.Height = 590; g.Props[PropKeys.Columns] = "Code,Name,ItemType,CategoryID,BaseUnitID,IsActive,ReorderLevel"; }
        Z(s);
        return s;
    }

    private static ScreenDef StockScreen(Ctx x)
    {
        var s = Screen(x, "StockScreen", "المخزون", "∑");
        var items = x[S.Items]; var mv = x[S.StockMovements]; var bal = x[S.StockBalances]; var docs = x[S.Documents];
        s.Components.Add(Title("المخزون"));
        var hint = C(ComponentType.Label, "lblHint", 20, 104, 1160, 50,
            "الأرصدة تُحفظ مركزياً وتُحدَّث ذرياً عند كل ترحيل. يمكن إعادة احتسابها من الحركات (المصدر النهائي) عبر «صيانة المخزون».");
        hint.Props[PropKeys.FontSize] = "13";
        s.Components.Add(hint);
        ComponentDef Kpi(string name, double kx, double ky, string text, TableDef t, AggregateKind agg, string? valueField, ConditionNode? filter, string icon, string format)
        {
            var k = C(ComponentType.Kpi, name, kx, ky, 280, 110, text);
            k.Props[PropKeys.TableId] = t.Id; k.Props[PropKeys.Aggregate] = agg.ToString(); k.Props[PropKeys.Icon] = icon;
            if (valueField is not null) k.Props[PropKeys.ValueFieldId] = t.Field(valueField)!.Id;
            if (filter is not null) k.Props[PropKeys.Filter] = Json.Serialize(filter, false);
            k.Props[PropKeys.Format] = format;
            return k;
        }
        ConditionNode Type(string v) => ConditionNode.Compare("MovementType", CompareOp.Equals, v);
        s.Components.AddRange([
            Kpi("kpiItems", 20, 160, "إجمالي الأصناف", items, AggregateKind.Count, null, ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "📦", "#,0"),
            Kpi("kpiWh", 310, 160, "المخازن", x[S.Warehouses], AggregateKind.Count, null, null, "🏬", "#,0"),
            Kpi("kpiInQty", 600, 160, "إجمالي الوارد", mv, AggregateKind.Sum, "Quantity", Type(S.MoveIn), "📥", "#,0.###"),
            Kpi("kpiOutQty", 890, 160, "إجمالي الصادر", mv, AggregateKind.Sum, "Quantity", Type(S.MoveOut), "📤", "#,0.###"),
            Kpi("kpiNeg", 20, 280, "أرصدة سالبة", bal, AggregateKind.Count, null, ConditionNode.Compare("Quantity", CompareOp.LessThan, "0"), "🔴", "#,0"),
            Kpi("kpiPending", 310, 280, "بانتظار الاعتماد", docs, AggregateKind.Count, null, ConditionNode.Compare("Status", CompareOp.Equals, S.Pending), "⏳", "#,0")]);
        var byType = C(ComponentType.Chart, "chartType", 20, 410, 570, 300, "الكميات حسب نوع الحركة");
        byType.Props[PropKeys.TableId] = mv.Id; byType.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byType.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byType.Props[PropKeys.GroupFieldId] = mv.Field("MovementType")!.Id;
        byType.Props[PropKeys.ChartType] = "Bar";
        var balGrid = Grid("grid", bal, null, 610, 410, 570, 300, columns: "ItemID,WarehouseID,Quantity", readOnly: true);
        s.Components.AddRange([byType, balGrid]);
        s.Height = 820;
        Z(s);
        return s;
    }

    private static ScreenDef CountScreen(Ctx x, FormDef form)
    {
        var s = ListScreen(x, S.StockCounts, form);
        var t = x[S.StockCounts];
        s.Components.Add(Title("الجرد"));
        s.Components.Add(Btn("btnLoad", 20, 70, 140, "تحميل الرصيد",
            A(ActionType.InventoryLoadCount, ("TableId", t.Id))));
        s.Components.Add(Btn("btnSubmit", 170, 70, 140, "إرسال",
            A(ActionType.InventorySubmitCount, ("TableId", t.Id))));
        s.Components.Add(Btn("btnApprove", 320, 70, 140, "اعتماد",
            A(ActionType.InventoryApproveCount, ("TableId", t.Id))));
        s.Components.Add(Btn("btnAdjust", 470, 70, 160, "تسوية من الجرد",
            A(ActionType.InventoryAdjustFromCount, ("TableId", t.Id))));
        if (s.FindComponent("grid") is { } g) g.Props[PropKeys.Columns] = "CountNumber,CountDate,WarehouseID,Status,ApprovedBy";
        Z(s);
        return s;
    }

    private static ScreenDef Dashboard(Ctx x)
    {
        var s = Screen(x, "WarehouseDashboard", "الرئيسية", "📊", ScreenKind.Dashboard);
        var items = x[S.Items]; var mv = x[S.StockMovements]; var docs = x[S.Documents]; var bal = x[S.StockBalances];
        s.Components.Add(Title("لوحة إدارة المخازن"));
        // filter controls registered as variables for btnApply
        var cmbWh = C(ComponentType.ComboBox, "cmbWarehouse", 20, 62, 240, 34);
        cmbWh.Props[PropKeys.TableId] = x[S.Warehouses].Id; cmbWh.Props[PropKeys.Placeholder] = "كل المخازن";
        var dtFrom = C(ComponentType.DatePicker, "dtFrom", 270, 62, 150, 34);
        var dtTo = C(ComponentType.DatePicker, "dtTo", 430, 62, 150, 34);
        var conditions = "[{\"Field\":\"WarehouseID\",\"Operator\":\"Equals\",\"Value\":\"=[cmbWarehouse]\"}," +
                         "{\"Field\":\"MovementDate\",\"Operator\":\"GreaterOrEqual\",\"Value\":\"=[dtFrom]\"}," +
                         "{\"Field\":\"MovementDate\",\"Operator\":\"LessOrEqual\",\"Value\":\"=[dtTo]\"}]";
        s.Components.AddRange([cmbWh, dtFrom, dtTo,
            Btn("btnApply", 590, 62, 130, "تطبيق الفلتر", A(ActionType.Filter, ("Target", "grid"), ("Conditions", conditions))),
            Btn("btnReset", 730, 62, 130, "مسح", A(ActionType.Refresh, ("Target", "grid")))]);

        ComponentDef Kpi(string name, double kx, double ky, string text, TableDef t, AggregateKind agg, string? valueField, ConditionNode? filter, string icon, string format)
        {
            var k = C(ComponentType.Kpi, name, kx, ky, 280, 110, text);
            k.Props[PropKeys.TableId] = t.Id; k.Props[PropKeys.Aggregate] = agg.ToString(); k.Props[PropKeys.Icon] = icon;
            if (valueField is not null) k.Props[PropKeys.ValueFieldId] = t.Field(valueField)!.Id;
            if (filter is not null) k.Props[PropKeys.Filter] = Json.Serialize(filter, false);
            k.Props[PropKeys.Format] = format;
            return k;
        }
        ConditionNode Type(string v) => ConditionNode.Compare("MovementType", CompareOp.Equals, v);
        ConditionNode DocType(string v) => ConditionNode.Compare("DocumentType", CompareOp.Equals, v);
        s.Components.AddRange([
            Kpi("kpiInDocs", 20, 110, "سندات الوارد", docs, AggregateKind.Count, null, DocType(S.TypeIn), "📥", "#,0"),
            Kpi("kpiOutDocs", 310, 110, "سندات الصادر", docs, AggregateKind.Count, null, DocType(S.TypeOut), "📤", "#,0"),
            Kpi("kpiTransfers", 600, 110, "سندات التحويل", docs, AggregateKind.Count, null, DocType(S.TypeTransfer), "🔁", "#,0"),
            Kpi("kpiAdjusts", 890, 110, "سندات التسوية", docs, AggregateKind.Count, null, DocType(S.TypeAdjust), "🔧", "#,0"),
            Kpi("kpiInQty", 20, 230, "إجمالي الوارد", mv, AggregateKind.Sum, "Quantity", Type(S.MoveIn), "📥", "#,0.###"),
            Kpi("kpiOutQty", 310, 230, "إجمالي الصادر", mv, AggregateKind.Sum, "Quantity", Type(S.MoveOut), "📤", "#,0.###"),
            Kpi("kpiItems", 600, 230, "الأصناف", items, AggregateKind.Count, null, null, "📦", "#,0"),
            Kpi("kpiPending", 890, 230, "بانتظار الاعتماد", docs, AggregateKind.Count, null, ConditionNode.Compare("Status", CompareOp.Equals, S.Pending), "⏳", "#,0")]);

        var byType = C(ComponentType.Chart, "chartType", 20, 360, 570, 300, "الكميات حسب نوع الحركة");
        byType.Props[PropKeys.TableId] = mv.Id; byType.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byType.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byType.Props[PropKeys.GroupFieldId] = mv.Field("MovementType")!.Id;
        byType.Props[PropKeys.ChartType] = "Bar";
        var byMonth = C(ComponentType.Chart, "chartMonth", 610, 360, 570, 300, "الكميات شهرياً");
        byMonth.Props[PropKeys.TableId] = mv.Id; byMonth.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byMonth.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byMonth.Props[PropKeys.GroupFieldId] = mv.Field("MovementDate")!.Id;
        byMonth.Props[PropKeys.ChartType] = "Line"; byMonth.Props[PropKeys.Period] = "month";
        var recent = Grid("grid", mv, null, 20, 680, 1160, 220, columns: "MovementNumber,MovementDate,MovementType,ItemID,WarehouseID,Quantity,BalanceEffect", readOnly: true);
        s.Components.AddRange([byType, byMonth, recent]);
        s.Height = 920;
        Z(s);
        return s;
    }

    // ================================================================== reports (20)
    private static void Reports(Ctx x)
    {
        void R(string name, string title, string table, string columns, ConditionNode? filter = null, string? sort = null, string? group = null, bool landscape = false, params string[] totals)
        {
            var t = x[table];
            var r = new ReportDef { Name = name, Title = title, TableId = t.Id, Filter = filter, GroupBy = group, Landscape = landscape,
                Signatures = ["أمين المخزن", "المراجع", "المعتمد"], RightToLeft = true };
            foreach (var c in columns.Split(','))
                r.Columns.Add(new ReportColumn { Path = c, Header = t.Field(c.Split('.')[0])?.DisplayName ?? c, Aggregate = totals.Contains(c) ? AggregateKind.Sum : AggregateKind.None });
            if (sort is not null) foreach (var p in sort.Split(',')) r.Sort.Add(new SortSpec { Path = p.TrimStart('-'), Descending = p.StartsWith('-') });
            x.D.Reports.Add(r);
        }
        var dt = "DocumentType";
        R("RptItems", "دليل الأصناف", S.Items, "Code,Name,ItemType,CategoryID,BaseUnitID,IsActive,ReorderLevel,Description", sort: "Code");
        R("RptCategories", "التصنيفات", S.Categories, "Name,ParentCategoryID,IsActive,Description", sort: "Name");
        R("RptUnits", "الوحدات", S.Units, "Name,IsActive,Description", sort: "Name");
        R("RptWarehouses", "المخازن", S.Warehouses, "Code,Name,IsActive,Location,Manager");
        R("RptSuppliers", "الموردون", S.Suppliers, "Name,Contact,Phone,Notes", sort: "Name");
        R("RptRecipients", "الجهات المستلمة", S.Recipients, "Name,Contact,Phone,Notes", sort: "Name");
        R("RptInbound", "تقرير الوارد", S.Documents, "DocumentNumber,DocumentDate,WarehouseID,SupplierID,Status,Reason", ConditionNode.Compare(dt, CompareOp.Equals, S.TypeIn), "DocumentDate", landscape: true);
        R("RptOutbound", "تقرير الصادر", S.Documents, "DocumentNumber,DocumentDate,WarehouseID,RecipientID,Status,Reason", ConditionNode.Compare(dt, CompareOp.Equals, S.TypeOut), "DocumentDate", landscape: true);
        R("RptTransfers", "تقرير التحويلات", S.Documents, "DocumentNumber,DocumentDate,SourceWarehouseID,DestinationWarehouseID,Status", ConditionNode.Compare(dt, CompareOp.Equals, S.TypeTransfer), "DocumentDate", landscape: true);
        R("RptAdjustments", "تقرير التسويات", S.Documents, "DocumentNumber,DocumentDate,WarehouseID,Status,Reason", ConditionNode.Compare(dt, CompareOp.Equals, S.TypeAdjust), "DocumentDate", landscape: true);
        R("RptDocuments", "جميع المستندات", S.Documents, "DocumentNumber,DocumentType,DocumentDate,WarehouseID,SupplierID,RecipientID,Status", sort: "-DocumentDate", landscape: true);
        R("RptDocumentLines", "تفاصيل المستندات", S.DocumentLines, "DocumentID,LineNo,ItemID,UnitID,ItemType,EnteredQuantity,BaseQuantity", sort: "DocumentID,LineNo", landscape: true);
        R("RptMovements", "حركات المخزون", S.StockMovements, "MovementNumber,MovementDate,MovementType,ItemID,WarehouseID,UnitID,Quantity,BaseQuantity,BalanceEffect,IsReversal", sort: "-MovementDate", landscape: true, totals: ["Quantity", "BaseQuantity"]);
        R("RptBalances", "أرصدة المخزون", S.StockBalances, "ItemID,WarehouseID,Quantity", sort: "ItemID", landscape: true, totals: "Quantity");
        R("RptNegativeBalances", "الأرصدة السالبة", S.StockBalances, "ItemID,WarehouseID,Quantity", ConditionNode.Compare("Quantity", CompareOp.LessThan, "0"), "ItemID", landscape: true, totals: "Quantity");
        R("RptStockCounts", "الجرد", S.StockCounts, "CountNumber,CountDate,WarehouseID,Status,ApprovedBy", sort: "-CountDate", landscape: true);
        R("RptAlerts", "التنبيهات", S.Alerts, "AlertType,ItemID,WarehouseID,Quantity,Threshold,Message,Status,RaisedAt", ConditionNode.Compare("Status", CompareOp.Equals, S.AlertNew), "-RaisedAt", landscape: true);
        R("RptItemCards", "كرت الصنف (تجميع)", S.StockMovements, "MovementDate,MovementNumber,MovementType,Quantity,BalanceEffect", sort: "ItemID,MovementDate", group: "ItemID", landscape: true, totals: "Quantity");
        R("RptPendingDocs", "بانتظار الاعتماد", S.Documents, "DocumentNumber,DocumentType,DocumentDate,WarehouseID,SupplierID,RecipientID", ConditionNode.Compare("Status", CompareOp.Equals, S.Pending), "DocumentDate", landscape: true);
        R("RptReversals", "المستندات المعكوسة", S.Documents, "DocumentNumber,DocumentType,DocumentDate,WarehouseID,Status,ReversalReason", ConditionNode.Compare("Status", CompareOp.Equals, S.Reversed), "-DocumentDate", landscape: true);
    }

    // ================================================================== queries (visual, runnable)
    private static void Queries(Ctx x)
    {
        var docs = x[S.Documents]; var mv = x[S.StockMovements]; var items = x[S.Items];
        TemplateEnrichment.AddQuery(x.D, docs, "مستندات بانتظار الاعتماد", "DocumentNumber,DocumentType,DocumentDate,WarehouseID,SupplierID,RecipientID,Status,CreatedByName",
            ConditionNode.Compare("Status", CompareOp.Equals, S.Pending), "DocumentDate");
        TemplateEnrichment.AddQuery(x.D, docs, "المستندات المرحّلة", "DocumentNumber,DocumentType,DocumentDate,WarehouseID,Status,PostedBy,PostedAt",
            ConditionNode.Compare("Status", CompareOp.Equals, S.Posted), "-DocumentDate");
        TemplateEnrichment.AddQuery(x.D, mv, "سجل حركات المخزون", "MovementNumber,MovementDate,MovementType,ItemID,WarehouseID,Quantity,BalanceEffect,PostedBy",
            sort: "-MovementDate");
        TemplateEnrichment.AddQuery(x.D, x[S.StockBalances], "أرصدة المخزون الحالية", "ItemID,WarehouseID,Quantity,LastMovementID", sort: "ItemID");
        TemplateEnrichment.AddQuery(x.D, x[S.StockBalances], "أرصدة سالبة", "ItemID,WarehouseID,Quantity,LastMovementID",
            ConditionNode.Compare("Quantity", CompareOp.LessThan, "0"), "ItemID");
        TemplateEnrichment.AddQuery(x.D, items, "أصناف بحد إعادة طلب", "Code,Name,ItemType,ReorderLevel,IsActive",
            ConditionNode.Compare("ReorderLevel", CompareOp.GreaterThan, "0"), "Code");
        TemplateEnrichment.AddQuery(x.D, x[S.Alerts], "تنبيهات جديدة", "AlertType,ItemID,WarehouseID,Quantity,Threshold,Message,Status,RaisedAt",
            ConditionNode.Compare("Status", CompareOp.Equals, S.AlertNew), "-RaisedAt");
        TemplateEnrichment.AddGroupQuery(x.D, mv, "إجمالي الحركات حسب النوع", "MovementType", "Quantity", QueryAggregate.Sum, "إجمالي الكمية");
        TemplateEnrichment.AddGroupQuery(x.D, mv, "عدد الحركات حسب النوع", "MovementType", null, QueryAggregate.Count, "عدد الحركات");
        // document lines joined to the item catalogue (one row per line, item name resolved)
        var lines = TemplateEnrichment.AddQuery(x.D, x[S.DocumentLines], "بنود المستندات مع اسم الصنف",
            "t.LineNo:رقم البند,i.Name:اسم الصنف,t.ItemType:نوع الصنف,t.EnteredQuantity:الكمية المدخلة,t.BaseQuantity:الكمية الأساسية,t.Notes:ملاحظات",
            sort: "t.DocumentID");
        lines.Joins.Add(new QueryJoin { Alias = "i", TableId = items.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{S.DocumentLines}.ItemID"].ForeignKeyFieldId!, Kind = JoinKind.Left });
    }

    // ================================================================== rules (notification only — the inventory engine owns posting/approval)
    private static void Rules(Ctx x)
    {
        TemplateEnrichment.AddNotifyRule(x.D, x[S.Documents], "تنبيه مستند بانتظار الاعتماد",
            ConditionNode.Compare("Status", CompareOp.Equals, S.Pending),
            "المستند «{DocumentNumber}» ({DocumentType}) بانتظار الاعتماد.");
        TemplateEnrichment.AddNotifyRule(x.D, x[S.Documents], "تنبيه رفض مستند",
            ConditionNode.Compare("Status", CompareOp.Equals, S.Rejected),
            "رُفض المستند «{DocumentNumber}»: {RejectionReason}");
        TemplateEnrichment.AddNotifyRule(x.D, x[S.StockBalances], "تنبيه رصيد سالب",
            ConditionNode.Compare("Quantity", CompareOp.LessThan, "0"),
            "رصيد سالب: الصنف {ItemID} في المخزن {WarehouseID} بمقدار {Quantity}.");
        TemplateEnrichment.AddNotifyRule(x.D, x[S.Alerts], "تنبيه مخزون جديد",
            ConditionNode.Compare("Status", CompareOp.Equals, S.AlertNew),
            "تنبيه مخزون: {Message}");
    }

    // ================================================================== workflows (notification only)
    private static void Workflows(Ctx x)
    {
        TemplateEnrichment.AddStatusWorkflow(x.D, x[S.Documents], "Status", S.Pending,
            "إشعار مستند بانتظار الاعتماد", "مستند بانتظار الاعتماد: {DocumentNumber}", "النوع {DocumentType} — المخزن {WarehouseID}");
        TemplateEnrichment.AddStatusWorkflow(x.D, x[S.Documents], "Status", S.Posted,
            "إشعار ترحيل مستند", "رُحّل المستند: {DocumentNumber}", "النوع {DocumentType} — المخزن {WarehouseID}");
        TemplateEnrichment.AddStatusWorkflow(x.D, x[S.StockCounts], "Status", S.Pending,
            "إشعار جرد بانتظار الاعتماد", "محضر الجرد {CountNumber} بانتظار الاعتماد");
    }

    // ================================================================== navigation
    private static void Navigation(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var d = x.D;
        d.HomeScreenId = sc["dashboard"].Id;
        DesignOps.AddNav(d, "الرئيسية", NavTargetType.Screen, sc["dashboard"].Id, "📊");
        var ops = DesignOps.AddNav(d, "الحركات", NavTargetType.Group, null, "↔");
        DesignOps.AddNav(d, "الوارد", NavTargetType.Screen, sc["in"].Id, "📥", ops);
        DesignOps.AddNav(d, "الصادر", NavTargetType.Screen, sc["out"].Id, "📤", ops);
        DesignOps.AddNav(d, "التحويل", NavTargetType.Screen, sc["transfer"].Id, "🔁", ops);
        DesignOps.AddNav(d, "التسوية", NavTargetType.Screen, sc["adjust"].Id, "🔧", ops);
        var stock = DesignOps.AddNav(d, "المخزون", NavTargetType.Group, null, "∑");
        DesignOps.AddNav(d, "الأصناف", NavTargetType.Screen, sc["items"].Id, "📦", stock);
        DesignOps.AddNav(d, "المخزون", NavTargetType.Screen, sc["stock"].Id, "∑", stock);
        DesignOps.AddNav(d, "الجرد", NavTargetType.Screen, sc["count"].Id, "🔢", stock);
        DesignOps.EnsureStandardNavigation(d);
        DesignOps.AddNav(d, "سجل التدقيق", NavTargetType.Audit, null, "🛡");
    }

    // ================================================================== roles (7)
    private static List<RoleTemplate> Roles(Ctx x)
    {
        Dictionary<string, TablePermission> All(TablePermission p) => x.T.Keys.ToDictionary(k => k, _ => p);
        RoleTemplate Role(string name, string description, SystemPermission sys, Dictionary<string, TablePermission> tables, params string[] keys) =>
            new() { Name = name, Description = description, System = sys, TablesByName = tables, Actions = keys.ToDictionary(k => k, _ => true) };
        void Set(Dictionary<string, TablePermission> t, TablePermission p, params string[] names) { foreach (var n in names) t[n] = p; }

        var allKeys = new[]
        {
            S.Keys.DocIn, S.Keys.DocOut, S.Keys.DocTransfer, S.Keys.DocAdjust, S.Keys.Submit, S.Keys.Approve, S.Keys.Reject, S.Keys.Cancel, S.Keys.Reverse,
            S.Keys.PostIn, S.Keys.PostOut, S.Keys.PostTransfer, S.Keys.PostAdjust, S.Keys.CountEdit, S.Keys.CountApprove, S.Keys.Maintenance, S.Keys.ItemCard
        };

        var admin = All(Full);
        Set(admin, Full, S.Items, S.Categories, S.Units, S.ItemUnits, S.Warehouses, S.Suppliers, S.Recipients, S.Documents, S.DocumentLines, S.StockMovements, S.StockBalances, S.StockCounts, S.StockCountLines, S.StockAdjustments, S.Settings, S.NumberSeries, S.AlertRules, S.Alerts, S.CustomLists);

        var keeper = All(RO);
        Set(keeper, RW, S.Items, S.Categories, S.Units, S.ItemUnits, S.Warehouses, S.Suppliers, S.Recipients, S.Documents, S.DocumentLines, S.StockCounts, S.StockCountLines, S.Settings, S.NumberSeries, S.AlertRules);

        var inbound = All(RO);
        Set(inbound, RW, S.Items, S.Categories, S.Units, S.ItemUnits, S.Warehouses, S.Suppliers, S.Documents, S.DocumentLines, S.Settings, S.NumberSeries);

        var outbound = All(RO);
        Set(outbound, RW, S.Items, S.Categories, S.Units, S.ItemUnits, S.Warehouses, S.Recipients, S.Documents, S.DocumentLines, S.Settings, S.NumberSeries);

        var counter = All(RO);
        Set(counter, RW, S.StockCounts, S.StockCountLines);

        var reviewer = All(RO);
        Set(reviewer, VIEW_APPROVE | TablePermission.Reject, S.Documents);

        var reader = All(RO);

        return
        [
            Role("مدير النظام التشغيلي", "يدير كل بيانات وإعدادات وحركات المخزون والجرد والتقارير والنسخ الاحتياطي داخل هذا النظام فقط؛ ليس مديراً للمنصة ولا يملك صلاحيات التصميم أو استعادة النظام.",
                SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup | SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks | SystemPermission.DesignReports | SystemPermission.ManageReports,
                admin, allKeys),
            Role("أمين المخزن", "إدارة الأصناف والوحدات والمخازن والموردين والجهات، وإنشاء وتعديل وإلغاء سندات الوارد والصادر والتحويل والتسوية وترحيلها.",
                SystemPermission.Run | SystemPermission.ManageTasks,
                keeper, S.Keys.DocIn, S.Keys.DocOut, S.Keys.DocTransfer, S.Keys.DocAdjust, S.Keys.Submit, S.Keys.Cancel, S.Keys.PostIn, S.Keys.PostOut, S.Keys.PostTransfer, S.Keys.PostAdjust, S.Keys.CountEdit, S.Keys.ItemCard, S.Keys.Maintenance),
            Role("مسؤول الوارد", "إنشاء وتعديل سندات الوارد وترحيلها. لا يعتمد أعماله ولا يعكس المستندات.",
                SystemPermission.Run,
                inbound, S.Keys.DocIn, S.Keys.Submit, S.Keys.PostIn, S.Keys.Cancel, S.Keys.ItemCard),
            Role("مسؤول الصادر", "إنشاء وتعديل سندات الصادر وترحيلها. لا يعتمد أعماله ولا يعكس المستندات.",
                SystemPermission.Run,
                outbound, S.Keys.DocOut, S.Keys.Submit, S.Keys.PostOut, S.Keys.Cancel, S.Keys.ItemCard),
            Role("مسؤول الجرد", "إعداد الجرد وتحميل الرصيد الدفتري وإرساله واعتماده وإنشاء تسوية منه. لا ينشئ سندات وارد أو صادر.",
                SystemPermission.Run,
                counter, S.Keys.CountEdit, S.Keys.CountApprove, S.Keys.ItemCard),
            Role("المراجع/المعتمد", "اعتماد أو رفض المستندات المرسلة. لا ينشئ مستندات ولا يرحَّلها.",
                SystemPermission.Run,
                reviewer, S.Keys.Approve, S.Keys.Reject, S.Keys.Cancel),
            Role("قراءة فقط", "عرض وطباعة وتصدير التقارير والأرصدة والكروت دون أي تعديل.",
                SystemPermission.Run,
                reader, S.Keys.ItemCard),
        ];
    }
}
