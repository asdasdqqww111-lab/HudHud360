using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Importable template «نظام هدهد الذكي لإدارة المخزون» (Product ID: SmartInventory) — a complete,
/// professional smart inventory system built entirely on the platform's existing engines plus the
/// general derived-stock guard (<see cref="DerivedStockDef"/>). Structure only — no demo data.
///
/// Architecture (one movements log as the single source of truth):
/// <c>StockMovements</c> carries every movement with Type = وارد / صادر / تسوية. Dedicated screens and
/// forms exist per type («الوارد» shows «الكمية الواردة» + المورد, «الصادر» shows «الكمية المصروفة» +
/// الجهة المستلمة, «التسويات» shows كمية التسوية الموقّعة + سبب التسوية), while the log underneath is one
/// table so balances, guards and statements stay exact by construction:
///   الرصيد المتبقي = إجمالي الوارد − إجمالي الصادر + صافي التسويات
///                 = Σ BalanceEffect   (وارد +, صادر −, تسوية بإشارتها المدخلة)
/// Balances are NEVER stored or typed by hand. The guard enforces the negative-balance policy
/// (settings table, default: forbidden, including historically) on every write path and stamps item
/// snapshots (رمز/اسم/نوع/وحدة) onto each movement, so movements of unregistered items keep their own
/// data and registered items always show consistent card data. «تاريخ التسجيل» is stamped automatically.
///
/// Parties are first-class: Suppliers and Recipients are managed tables reachable from movement
/// pickers (their names are stamped onto the movement text fields, so history survives edits).
/// Smart layer: supplier auto-fill from the item's default supplier (LOOKUP rule), duplicate
/// name/barcode detection queries, classified low-stock alerts (status operation + dashboard grids),
/// a block-graph review-task scanner, adjustment-review workflow, and full grouped reporting.
/// </summary>
public static class SmartInventoryTemplate
{
    public const string Id = "SmartInventory";
    public const string Name = "نظام هدهد الذكي لإدارة المخزون";
    public const string SystemName = "نظام هدهد الذكي لإدارة المخزون";

    private const string Items = "Items", Movement = "StockMovements",
        Suppliers = "Suppliers", Recipients = "Recipients",
        Settings = "InventorySettings", OperationLog = "OperationLog";
    private const string TypeIn = "وارد", TypeOut = "صادر", TypeAdj = "تسوية";

    private const TablePermission RO = TablePermission.View | TablePermission.Print | TablePermission.Export | TablePermission.Search | TablePermission.Filter;
    private const TablePermission RW = RO | TablePermission.Add | TablePermission.Edit | TablePermission.Attach;
    private const TablePermission RWD = RW | TablePermission.Delete;
    private const TablePermission Full = RWD | TablePermission.Archive | TablePermission.Restore | TablePermission.Import;

    private sealed class Ctx
    {
        public readonly SystemDesign D = new();
        public readonly Dictionary<string, TableDef> T = [];
        public readonly Dictionary<string, RelationDef> Rel = [];
        public readonly Dictionary<string, ComplexOperation> Ops = [];
        public readonly Dictionary<string, QueryDef> Q = [];
        public TableDef this[string name] => T[name];
        public FieldDef F(string table, string field) => T[table].Field(field) ?? throw new InvalidOperationException($"{table}.{field}");
    }

    public static TemplateResult Build()
    {
        var x = new Ctx();
        var d = x.D;
        d.Theme = new ThemeDef
        {
            Name = "هدهد الذكي للمخزون", IsDark = true, Primary = "#0B6E4F", Accent = "#F59E0B",
            Background = "#0B0F0E", Surface = "#151A19", Text = "#F5F5F5", MutedText = "#A7A9AD",
            Border = "#454A55", InputBackground = "#1E2422", InputBorder = "#454A55"
        };
        d.Settings.RightToLeft = true;
        d.Settings.Language = "ar";
        d.Settings.RequireDeleteReason = true;      // إعدادات النظام: مطالبة بسبب الحذف
        d.Settings.DateFormat = "yyyy/MM/dd";
        d.Settings.AutoBackupHours = 24;             // نسخ احتياطي تلقائي كل 24 ساعة
        d.Settings.BackupRetention = 5;
        d.Tasks = new TaskSettings                   // إعدادات المهام (تظهر في سير العمل والكتل والمهام)
        {
            Statuses = ["جديدة", "قيد المتابعة", "بانتظار الاعتماد", "منجزة", "ملغاة"],
            Priorities = ["منخفضة", "متوسطة", "عالية", "عاجلة"],
            CompletedStatus = "منجزة"
        };
        // الرصيد المشتق: المتاح = مجموع أثر الحركات (وارد +، صادر −، تسوية بإشارتها)، ولا يُخزّن أبدًا.
        // الإعدادات في جدول InventorySettings والافتراضي منع الرصيد السالب (تاريخيًا أيضًا).
        d.DerivedStock = new DerivedStockDef { Enabled = true };
        Tables(x);
        Relations(x);
        Tune(x);
        var forms = Forms(x);
        StockOperations(x);   // عمليات التصنيف والتنبيه (ترتبط بها الاستعلامات واللوحة)
        Queries(x);
        Reports(x);
        var workflows = Workflows(x);
        var graphs = BlockGraphs(x);
        var screens = Screens(x, forms, workflows, graphs);
        Rules(x);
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
        Table(x, Items, "الأصناف", "📦",
            "Code|رقم الصنف|auto(SI)!;Name|اسم الصنف|text*;Barcode|الباركود|barcode!;ItemType|نوع الصنف|choice(منتج/مادة خام/قطع غيار/مستهلكات/خدمي/أخرى);" +
            "Unit|الوحدة|choice(قطعة/علبة/كرتون/كيلو/لتر/متر/حزمة/طرد);Location|المخزن/الموقع|text;CostPrice|سعر التكلفة|money;DefaultSupplier|المورد الافتراضي|text;" +
            "MinStock|الحد الأدنى للمخزون|dec;ReorderPoint|حد إعادة الطلب|dec;IsActive|نشط|bool;Notes|ملاحظات|long",
            "بطاقة الصنف: معرف فريد يُولَّد تلقائيًا (SI-00001)، وحدة واحدة فقط لكل صنف فلا تُجمع كميات وحدات مختلفة أبدًا. الباركود فريد عند تعبئته (يمنع التكرار، ويُسمح بتركه فارغًا). الموقع وسعر التكلفة بيانات مساعدة للبحث والجرد. «المورد الافتراضي» يُعبّأ تلقائيًا في حركات الوارد عند ترك حقل المورد فارغًا. الرصيد لا يُخزَّن هنا: يُشتق دائمًا من الحركات. قبل إضافة صنف جديد ابحث بالاسم أو الباركود (استعلاما «أصناف مكررة محتملة» و«باركودات مكررة» يكشفان التكرار). الصنف غير المستخدم يُعطَّل (نشط = لا) بدل حذفه فتبقى حركاته التاريخية سليمة.");
        Table(x, Movement, "حركات المخزون", "↔",
            "MovementNumber|رقم الحركة|auto(MOV)!;Type|نوع الحركة|choice(وارد/صادر/تسوية)*;MovementDate|تاريخ الحركة|date*;CreatedAt|تاريخ التسجيل|datetime;" +
            "ItemCodeSnapshot|رمز الصنف|text;ItemNameSnapshot|اسم الصنف|text;ItemTypeSnapshot|نوع الصنف|text;UnitSnapshot|الوحدة|text;" +
            "Quantity|الكمية|dec*;BalanceEffect|الأثر على الرصيد|dec;" +
            "Supplier|المورد|text;Recipient|الجهة المستلمة|text;AdjustmentReason|سبب التسوية|text;DocumentNumber|رقم المستند|text;Receiver|المستلم|text;Notes|ملاحظات|long",
            "سجل واحد للحركات بثلاثة أنواع: وارد وصادر وتسوية — ولكل نوع شاشة ونموذج مخصصان يعرضان حقل الكمية باسمه الدقيق (الكمية الواردة/الكمية المصروفة/كمية التسوية). الرصيد المتبقي = إجمالي الوارد − إجمالي الصادر + صافي التسويات، مشتقًا من هذا السجل فقط ولا يُدخَل يدويًا. رقم الحركة وتاريخ التسجيل تلقائيان. لقطات بيانات الصنف (الرمز والاسم والنوع والوحدة) تُختم من بطاقة الصنف عند اختياره، وتُحفظ كما سُجّلت لصنف غير مسجل. BalanceEffect محسوب تلقائيًا. عدة أصناف في سند واحد: اكتب رقم المستند نفسه لعدة حركات فيجمعها استعلام «سندات الوارد/الصادر».");
        Table(x, Suppliers, "الموردون", "🚚",
            "Code|رمز المورد|auto(SUP)!;Name|اسم المورد|text*;ContactPerson|مسؤول التواصل|text;Phone|الهاتف|phone;Email|البريد الإلكتروني|email;Address|العنوان|text;IsActive|نشط|bool;Notes|ملاحظات|long",
            "سجل الموردين المسجلين: يُختار المورد منهم في حركة الوارد (منتقي «المورد المسجل») فيُختم اسمه على الحركة تلقائيًا، أو يُكتب اسم مورد غير مسجل نصيًا. بطاقة المورد تعرض كل وارداته بشبكة ابنة. المورد المرتبط بحركات لا يُحذف (يحفظ التاريخ) — عطّله بدلًا من حذفه.");
        Table(x, Recipients, "الجهات المستلمة", "🏢",
            "Code|رمز الجهة|auto(DST)!;Name|اسم الجهة المستلمة|text*;RecipientType|نوع الجهة|choice(فرع داخلي/قسم/عميل/جهة حكومية/أخرى);ContactPerson|مسؤول الاستلام|text;Phone|الهاتف|phone;IsActive|نشط|bool;Notes|ملاحظات|long",
            "سجل الجهات المستلمة المسجلة (فروع وأقسام وعملاء وجهات): تُختار الجهة في حركة الصادر فيُختم اسمها على الحركة تلقائيًا، أو يُكتب الاسم نصيًا لجهة غير مسجلة. بطاقة الجهة تعرض كل صادراتها بشبكة ابنة. الجهة المرتبطة بحركات لا تُحذف — عطّلها بدلًا من حذفها.");
        Table(x, Settings, "إعدادات المخزون", "🛠",
            "OrganizationName|اسم الجهة|text;WarehouseName|اسم المخزن|text;WarehouseManager|مسؤول المخزن|text;" +
            "DefaultMinStock|الحد الافتراضي للمخزون|dec;DefaultUnit|الوحدة الافتراضية|choice(قطعة/علبة/كرتون/كيلو/لتر/متر/حزمة/طرد);" +
            "AllowNegativeStock|السماح بالرصيد السالب|bool;PrintHeader|ترويسة الطباعة|text;PrintFooter|تذييل الطباعة|text;Notes|ملاحظات|long",
            "سجل إعدادات واحد نشط. «السماح بالرصيد السالب» مفعّل/معطّل فعليًا في المحرك: عند التعطيل (الافتراضي) تُرفض أي حركة — واردًا أو صادرًا أو تسوية — تجعل رصيد صنف سالبًا في أي نقطة زمنية، مع عرض الأرقام. ترويسة/تذييل الطباعة يظهران في تقارير النظام عند اختيار «إظهار الترويسة».");
        Table(x, OperationLog, "سجل العمليات", "🛡",
            "Action|الإجراء|text*;TargetTable|الجدول|text;TargetRecord|السجل|text;Details|التفاصيل|long;" +
            "OldValues|القيم السابقة|long;NewValues|القيم الجديدة|long;PerformedBy|المُجري|text;PerformedAt|وقت التنفيذ|datetime",
            "سجل يدوي لعمليات المخزون المهمة. السجل الرسمي الكامل (بما فيه القيم السابقة والجديدة لكل تعديل) محفوظ في سجل تدقيق المنصة تلقائيًا.");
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
        // Restrict: an item with movements cannot be deleted (history and balances stay intact);
        // the relation field is optional so movements for unregistered items remain possible.
        Rel(x, Items, Movement, "ItemID", "الصنف");
        // Parties: optional pickers in movement forms; the text snapshots (Supplier/Recipient) are
        // stamped from these relations by rules, so printed history survives party edits/deactivation.
        Rel(x, Suppliers, Movement, "SupplierID", "المورد المسجل");
        Rel(x, Recipients, Movement, "RecipientID", "الجهة المستلمة المسجلة");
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
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Boolean && f.Name is "IsActive")) f.DefaultValue = "true";

        x.F(Items, "Code").Settings.AutoNumberPadding = 5;
        x.F(Items, "MinStock").Settings.Min = 0;
        x.F(Items, "ReorderPoint").Settings.Min = 0;
        x.F(Items, "CostPrice").Settings.Min = 0;
        x.F(Movement, "MovementNumber").Settings.AutoNumberPadding = 6;
        x.F(Suppliers, "Code").Settings.AutoNumberPadding = 4;
        x.F(Recipients, "Code").Settings.AutoNumberPadding = 4;
        x.F(Movement, "MovementDate").DefaultValue = "=TODAY()";
        x.F(Movement, "CreatedAt").DefaultValue = "=NOW()";   // تاريخ التسجيل: يُختم تلقائيًا عند الإنشاء
        x.F(Settings, "DefaultMinStock").Settings.Min = 0;
        x.F(Settings, "AllowNegativeStock").DefaultValue = "false"; // الافتراضي: منع الرصيد السالب
        x.F(OperationLog, "PerformedAt").DefaultValue = "=NOW()";

        ReadOnly(x[Movement], "BalanceEffect", "MovementNumber", "CreatedAt");
        // MovementNumber stays visible: it is the primary search key on every movement screen.

        Order(x[Items], "Code", "Name", "Barcode", "ItemType", "Unit", "Location", "CostPrice", "DefaultSupplier", "MinStock", "ReorderPoint", "IsActive", "Notes");
        Order(x[Movement], "MovementNumber", "MovementDate", "CreatedAt", "Type", "ItemID", "ItemCodeSnapshot", "ItemNameSnapshot", "ItemTypeSnapshot", "UnitSnapshot",
            "Quantity", "BalanceEffect", "Supplier", "Recipient", "AdjustmentReason", "DocumentNumber", "Receiver", "Notes");
        Order(x[Suppliers], "Code", "Name", "ContactPerson", "Phone", "Email", "Address", "IsActive", "Notes");
        Order(x[Recipients], "Code", "Name", "RecipientType", "ContactPerson", "Phone", "IsActive", "Notes");
        Order(x[Settings], "OrganizationName", "WarehouseName", "WarehouseManager", "DefaultMinStock", "DefaultUnit", "AllowNegativeStock", "PrintHeader", "PrintFooter", "Notes");
        Order(x[OperationLog], "PerformedAt", "Action", "TargetTable", "TargetRecord", "PerformedBy", "Details", "OldValues", "NewValues");

        x[Items].DisplayFieldId = x.F(Items, "Name").Id;
        x[Movement].DisplayFieldId = x.F(Movement, "MovementNumber").Id;
        x[Suppliers].DisplayFieldId = x.F(Suppliers, "Name").Id;
        x[Recipients].DisplayFieldId = x.F(Recipients, "Name").Id;
        x[Settings].DisplayFieldId = x.F(Settings, "WarehouseName").Id;
        x[OperationLog].DisplayFieldId = x.F(OperationLog, "Action").Id;

        IndexDef Ix(string table, bool unique, params string[] fields) => new() { Name = string.Join("_", fields), Unique = unique, FieldIds = fields.Select(f => x.F(table, f).Id).ToList() };
        x[Movement].Indexes.Add(Ix(Movement, false, "ItemID", "MovementDate"));
        x[Movement].Indexes.Add(Ix(Movement, false, "Type", "MovementDate"));
        x[Movement].Indexes.Add(Ix(Movement, false, "MovementDate", "MovementNumber"));
        x[Movement].Indexes.Add(Ix(Movement, false, "DocumentNumber", "MovementDate"));
        x[Items].Indexes.Add(Ix(Items, false, "Code"));
        x[Items].Indexes.Add(Ix(Items, false, "Barcode"));
        x[Suppliers].Indexes.Add(Ix(Suppliers, false, "Code"));
        x[Recipients].Indexes.Add(Ix(Recipients, false, "Code"));
        x[Movement].Field("MovementDate")!.Indexed = true;
        x[Items].Field("Code")!.Indexed = true;
        x[Items].Field("Barcode")!.Indexed = true;
    }

    // ================================================================== forms
    private static FormFieldDef FF(Ctx x, string table, string field, string? label = null, bool ro = false, bool hidden = false, string? def = null, int span = 1, bool? required = null) =>
        new() { FieldId = x.F(table, field).Id, Label = label, ReadOnly = ro || x.F(table, field).ReadOnly, Hidden = hidden, DefaultValue = def, ColumnSpan = span, Required = required };

    private static FormDef MovementForm(Ctx x, string name, string title, string? presetType)
    {
        var f = new FormDef { Name = name, Title = title, TableId = x[Movement].Id, Width = 680, AllowDrafts = false };
        var sec = new FormSection { Title = title, Columns = 2 };
        var qtyLabel = presetType == TypeIn ? "الكمية الواردة" : presetType == TypeOut ? "الكمية المصروفة"
            : presetType == TypeAdj ? "كمية التسوية (+ زيادة / − تصحيح)" : "الكمية";
        sec.Fields.Add(FF(x, Movement, "MovementNumber", "رقم الحركة", ro: true));
        sec.Fields.Add(FF(x, Movement, "CreatedAt", "تاريخ التسجيل", ro: true));
        if (presetType is null) sec.Fields.Add(FF(x, Movement, "Type", "نوع الحركة", required: true));
        else sec.Fields.Add(FF(x, Movement, "Type", "نوع الحركة", hidden: true, def: presetType, required: true));
        sec.Fields.Add(FF(x, Movement, "MovementDate", "تاريخ الحركة", required: true));
        sec.Fields.Add(FF(x, Movement, "ItemID", "الصنف"));
        sec.Fields.Add(FF(x, Movement, "ItemCodeSnapshot", "رمز الصنف"));
        sec.Fields.Add(FF(x, Movement, "ItemNameSnapshot", "اسم الصنف (لغير المسجل)"));
        sec.Fields.Add(FF(x, Movement, "ItemTypeSnapshot", "نوع الصنف"));
        sec.Fields.Add(FF(x, Movement, "UnitSnapshot", "الوحدة"));
        sec.Fields.Add(FF(x, Movement, "Quantity", qtyLabel, required: true));
        sec.Fields.Add(FF(x, Movement, "BalanceEffect", "الأثر على الرصيد", ro: true));
        sec.Fields.Add(FF(x, Movement, "SupplierID", "المورد المسجل", hidden: presetType is TypeOut or TypeAdj));
        sec.Fields.Add(FF(x, Movement, "Supplier", "اسم المورد", hidden: presetType is TypeOut or TypeAdj));
        sec.Fields.Add(FF(x, Movement, "RecipientID", "الجهة المستلمة المسجلة", hidden: presetType is TypeIn or TypeAdj));
        sec.Fields.Add(FF(x, Movement, "Recipient", "اسم الجهة المستلمة", hidden: presetType is TypeIn or TypeAdj));
        sec.Fields.Add(FF(x, Movement, "AdjustmentReason", "سبب التسوية", hidden: presetType is TypeIn or TypeOut, required: presetType == TypeAdj));
        sec.Fields.Add(FF(x, Movement, "DocumentNumber", "رقم المستند"));
        sec.Fields.Add(FF(x, Movement, "Receiver", presetType == TypeOut ? "المستلم (عند الحاجة)" : "المستلم"));
        sec.Fields.Add(FF(x, Movement, "Notes", "ملاحظات", span: 2));
        f.Sections.Add(sec);
        x.D.Forms.Add(f);
        return f;
    }

    private sealed record FormSet(FormDef Item, FormDef Inbound, FormDef Outbound, FormDef Adjustment, FormDef Movement, Dictionary<string, FormDef> ByTable);

    private static FormSet Forms(Ctx x)
    {
        var byTable = new Dictionary<string, FormDef>();
        foreach (var name in new[] { Items, Suppliers, Recipients, Settings, OperationLog })
            byTable[name] = DesignOps.GenerateForm(x.D, x[name]);
        // item card: the item form carries its full movement ledger as a child grid
        byTable[Items].ChildRelationIds = [x.Rel[$"{Movement}.ItemID"].Id];
        byTable[Suppliers].ChildRelationIds = [x.Rel[$"{Movement}.SupplierID"].Id];
        byTable[Recipients].ChildRelationIds = [x.Rel[$"{Movement}.RecipientID"].Id];
        byTable[Items].Width = 760;
        byTable[Settings].AllowDrafts = false;
        byTable[OperationLog].AllowDrafts = false;
        return new FormSet(
            byTable[Items],
            MovementForm(x, "InboundForm", "تسجيل وارد", TypeIn),
            MovementForm(x, "OutboundForm", "تسجيل صادر", TypeOut),
            MovementForm(x, "AdjustmentForm", "تسجيل تسوية", TypeAdj),
            MovementForm(x, "MovementForm", "حركة مخزون", null),
            byTable);
    }

    // ================================================================== stock operations (pure, reusable)
    private static void StockOperations(Ctx x)
    {
        ComplexOperation Make(string key, string name, string english, string description, string returnExpression, string returnName)
        {
            var start = new OperationNode { Kind = OperationKind.Start, Name = "بداية" };
            var ret = new OperationNode { Kind = OperationKind.Return, Name = returnName, Expression = returnExpression };
            start.Next = ret.Id;
            var op = new ComplexOperation
            {
                Name = name,
                EnglishName = english,
                Description = description,
                Category = "المخزون الذكي",
                Status = OperationStatus.Published,
                MaxRows = 10000, // platform cap (Plan validation: 1-10000); queries limit at 5000 rows
                Variables =
                [
                    // Nullable: aggregate inputs are NULL for items that never moved (LEFT JOIN sums)
                    new() { Name = "Balance", Type = OperationType.Decimal, Scope = OperationScope.Input, Nullable = true },
                    new() { Name = "MinStock", Type = OperationType.Decimal, Scope = OperationScope.Input, Nullable = true },
                    new() { Name = "ReorderPoint", Type = OperationType.Decimal, Scope = OperationScope.Input, Nullable = true }
                ],
                Nodes = [start, ret]
            };
            x.D.ComplexOperations.Add(op);
            x.Ops[key] = op;
            return op;
        }

        Make("StockStatus", "حالة المخزون", "StockStatus",
            "تصنيف حالة مخزون صنف من رصيده وحدوده: سالب ← صفري ← منخفض ← حد إعادة الطلب ← متوفر. اضبط حد إعادة الطلب أكبر من أو مساويًا للحد الأدنى لتمييز الحالات؛ وقيمة حد إعادة الطلب صفرًا تُلغي حالة حد إعادة الطلب.",
            "IF(COALESCE([Balance],0)<0,\"رصيد سالب\",IF(COALESCE([Balance],0)=0,\"رصيد صفري\",IF(COALESCE([Balance],0)<=COALESCE([MinStock],0),\"منخفض\",IF(COALESCE([Balance],0)<=COALESCE([ReorderPoint],0),\"وصل إلى حد إعادة الطلب\",\"متوفر\"))))",
            "الحالة");

        Make("IsLow", "صنف منخفض المخزون؟", "IsLowStock",
            "مرشح تنبيه لوحة التحكم: رصيد موجب لا يتجاوز الحد الأدنى للمخزون.",
            "COALESCE([Balance],0)>0 AND COALESCE([Balance],0)<=COALESCE([MinStock],0)", "النتيجة");
        Make("IsReorder", "صنف وصل إلى حد إعادة الطلب؟", "IsReorderPoint",
            "مرشح تنبيه لوحة التحكم: رصيد موجب فوق الحد الأدنى ولا يتجاوز حد إعادة الطلب.",
            "COALESCE([Balance],0)>0 AND COALESCE([Balance],0)>COALESCE([MinStock],0) AND COALESCE([Balance],0)<=COALESCE([ReorderPoint],0)", "النتيجة");
        Make("IsZero", "صنف ذو رصيد صفري؟", "IsZeroBalance",
            "مرشح تنبيه لوحة التحكم: الرصيد صفر تمامًا.",
            "COALESCE([Balance],0)=0", "النتيجة");
        Make("IsNegative", "صنف ذو رصيد سالب؟", "IsNegativeBalance",
            "مرشح تنبيه لوحة التحكم: الرصيد سالب (لا يظهر إلا عند السماح بالرصيد السالب من الإعدادات).",
            "COALESCE([Balance],0)<0", "النتيجة");
    }

    // ================================================================== queries
    private static void Queries(Ctx x)
    {
        var items = x[Items]; var mv = x[Movement];
        QueryColumn Grp(string alias, string field, string caption) => new() { Alias = alias, Field = field, GroupBy = true, Caption = caption };
        QueryColumn Agg(string alias, string field, QueryAggregate agg, string caption) => new() { Alias = alias, Field = field, Aggregate = agg, Caption = caption };
        QueryJoin LeftJoin() => new() { Alias = "m", TableId = mv.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Movement}.ItemID"].ForeignKeyFieldId!, Kind = JoinKind.Left };

        // per-item balance (derived: SUM of signed effects)
        var bal = new QueryDef
        {
            Name = "رصيد الصنف",
            TableId = items.Id,
            Joins = [LeftJoin()],
            Columns =
            [
                Grp("t", "Code", "رقم الصنف"),
                Grp("t", "Name", "اسم الصنف"),
                Grp("t", "ItemType", "نوع الصنف"),
                Grp("t", "Unit", "الوحدة"),
                Agg("m", "BalanceEffect", QueryAggregate.Sum, "الرصيد")
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(bal);

        // per-direction totals in ONE filtered query: total qty + movement count + last date.
        // (Alias filters land in WHERE, so a totals query lists only items that moved in that
        //  direction — the unfiltered «كشف المخزون» lists every item with its derived balance.)
        QueryDef Totals(string name, string type, string caption) => new()
        {
            Name = name,
            TableId = items.Id,
            Joins = [LeftJoin()],
            Columns =
            [
                Grp("t", "Code", "رقم الصنف"),
                Grp("t", "Name", "اسم الصنف"),
                Agg("m", "Quantity", QueryAggregate.Sum, caption),
                Agg("m", "Quantity", QueryAggregate.Count, "عدد الحركات"),
                Agg("m", "MovementDate", QueryAggregate.Max, "آخر حركة")
            ],
            Filters = new Dictionary<string, ConditionNode> { ["m"] = ConditionNode.Compare("Type", CompareOp.Equals, type) },
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(Totals("إجمالي الوارد للصنف", TypeIn, "إجمالي الوارد"));
        x.D.Queries.Add(Totals("إجمالي الصادر للصنف", TypeOut, "إجمالي الصادر"));
        x.D.Queries.Add(Totals("صافي تسويات الصنف", TypeAdj, "صافي التسويات"));

        OperationBinding StockInputs() => new()
        {
            OperationId = x.Ops["StockStatus"].OperationId,
            Inputs = { ["Balance"] = "m.BalanceEffect", ["MinStock"] = "t.MinStock", ["ReorderPoint"] = "t.ReorderPoint" }
        };
        // stock statement: every item, derived remaining qty (= وارد − صادر + تسويات) and status text
        var statement = new QueryDef
        {
            Name = "كشف المخزون",
            TableId = items.Id,
            Joins = [LeftJoin()],
            Columns =
            [
                Grp("t", "Code", "رقم الصنف"),
                Grp("t", "Name", "اسم الصنف"),
                Grp("t", "Barcode", "الباركود"),
                Grp("t", "ItemType", "نوع الصنف"),
                Grp("t", "Unit", "الوحدة"),
                Grp("t", "Location", "المخزن/الموقع"),
                Grp("t", "MinStock", "الحد الأدنى"),
                Grp("t", "ReorderPoint", "حد إعادة الطلب"),
                Agg("m", "BalanceEffect", QueryAggregate.Sum, "الكمية المتبقية"),
                Grp("t", "Notes", "ملاحظات"),
                new QueryColumn { Caption = "حالة المخزون", Operation = StockInputs() }
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(statement);
        x.Q[statement.Name] = statement;

        // alert lists for the dashboard: rows classified by a boolean operation
        void Alert(string name, string opKey)
        {
            var q = new QueryDef
            {
                Name = name,
                TableId = items.Id,
                FilterOperation = new OperationBinding
                {
                    OperationId = x.Ops[opKey].OperationId,
                    Inputs = { ["Balance"] = "m.BalanceEffect", ["MinStock"] = "t.MinStock", ["ReorderPoint"] = "t.ReorderPoint" }
                },
                Joins = [LeftJoin()],
                Columns =
                [
                    Grp("t", "Code", "رقم الصنف"),
                    Grp("t", "Name", "اسم الصنف"),
                    Grp("t", "ItemType", "نوع الصنف"),
                    Grp("t", "Unit", "الوحدة"),
                    Grp("t", "MinStock", "الحد الأدنى"),
                    Grp("t", "ReorderPoint", "حد إعادة الطلب"),
                    Agg("m", "BalanceEffect", QueryAggregate.Sum, "الكمية المتبقية")
                ],
                Sort = [new QuerySort { Alias = "t", Field = "Code" }],
                Limit = 5000
            };
            x.D.Queries.Add(q);
            x.Q[name] = q;
        }
        Alert("أصناف منخفضة المخزون", "IsLow");
        Alert("أصناف وصلت إلى حد إعادة الطلب", "IsReorder");
        Alert("أصناف ذات رصيد صفري", "IsZero");
        Alert("أصناف ذات رصيد سالب", "IsNegative");

        List<QueryColumn> LedgerColumns() =>
        [
            new() { Alias = "t", Field = "MovementNumber", Caption = "رقم الحركة" },
            new() { Alias = "t", Field = "MovementDate", Caption = "تاريخ الحركة" },
            new() { Alias = "t", Field = "CreatedAt", Caption = "تاريخ التسجيل" },
            new() { Alias = "t", Field = "Type", Caption = "نوع الحركة" },
            new() { Alias = "t", Field = "ItemNameSnapshot", Caption = "الصنف" },
            new() { Alias = "t", Field = "Quantity", Caption = "الكمية" },
            new() { Alias = "t", Field = "BalanceEffect", Caption = "الأثر على الرصيد" },
            new() { Alias = "t", Field = "Supplier", Caption = "المورد" },
            new() { Alias = "t", Field = "Recipient", Caption = "الجهة المستلمة" },
            new() { Alias = "t", Field = "AdjustmentReason", Caption = "سبب التسوية" },
            new() { Alias = "t", Field = "DocumentNumber", Caption = "رقم المستند" },
            new() { Alias = "t", Field = "Receiver", Caption = "المستلم" }
        ];
        List<QuerySort> histSort =
        [
            new() { Alias = "t", Field = "MovementDate" },
            new() { Alias = "t", Field = "MovementNumber" }
        ];
        // item ledger: all movements chronologically
        var hist = new QueryDef
        {
            Name = "سجل حركة الصنف",
            TableId = mv.Id,
            Columns = LedgerColumns(),
            Sort = histSort,
            Limit = 5000
        };
        x.D.Queries.Add(hist);

        // adjustments ledger only
        var adj = new QueryDef
        {
            Name = "سجل التسويات",
            TableId = mv.Id,
            Columns = LedgerColumns(),
            Filters = new Dictionary<string, ConditionNode> { ["t"] = ConditionNode.Compare("Type", CompareOp.Equals, TypeAdj) },
            Sort = histSort,
            Limit = 5000
        };
        x.D.Queries.Add(adj);

        // grouped operational queries over the movements log (main-table filter on "t")
        QueryDef Grouped(string name, string type, string groupField, string groupCaption, string sumCaption, string? secondGroupField = null, string? secondCaption = null, bool sortBySumDesc = false, int limit = 5000)
        {
            var cols = new List<QueryColumn> { Grp("t", groupField, groupCaption) };
            if (secondGroupField is not null) cols.Add(Grp("t", secondGroupField, secondCaption!));
            cols.Add(Agg("t", "Quantity", QueryAggregate.Sum, sumCaption));
            cols.Add(Agg("t", "MovementNumber", QueryAggregate.Count, "عدد الحركات"));
            return new QueryDef
            {
                Name = name,
                TableId = mv.Id,
                Columns = cols,
                Filters = new Dictionary<string, ConditionNode> { ["t"] = ConditionNode.Compare("Type", CompareOp.Equals, type) },
                Sort = [sortBySumDesc
                    ? new QuerySort { Alias = "t", Field = "Quantity", Descending = true }
                    : new QuerySort { Alias = "t", Field = groupField }],
                Limit = limit
            };
        }
        x.D.Queries.Add(Grouped("الوارد حسب المورد", TypeIn, "Supplier", "المورد", "إجمالي الوارد"));
        x.D.Queries.Add(Grouped("الصادر حسب الجهة المستلمة", TypeOut, "Recipient", "الجهة المستلمة", "إجمالي الصادر"));
        x.D.Queries.Add(Grouped("الأصناف الأكثر صرفًا", TypeOut, "ItemNameSnapshot", "الصنف", "إجمالي الصادر", sortBySumDesc: true, limit: 50));
        x.D.Queries.Add(Grouped("سندات الوارد", TypeIn, "DocumentNumber", "رقم المستند", "إجمالي كمية السند", "Supplier", "المورد"));
        x.D.Queries.Add(Grouped("سندات الصادر", TypeOut, "DocumentNumber", "رقم المستند", "إجمالي كمية السند", "Recipient", "الجهة المستلمة"));

        // daily movement totals
        var daily = new QueryDef
        {
            Name = "إجمالي الحركات اليومية",
            TableId = mv.Id,
            Columns =
            [
                Grp("t", "MovementDate", "التاريخ"),
                Agg("t", "Quantity", QueryAggregate.Sum, "مجموع الكميات"),
                Agg("t", "BalanceEffect", QueryAggregate.Sum, "صافي الأثر"),
                Agg("t", "MovementNumber", QueryAggregate.Count, "عدد الحركات")
            ],
            Sort = [new QuerySort { Alias = "t", Field = "MovementDate" }],
            Limit = 5000
        };
        x.D.Queries.Add(daily);

        // duplicate detection (smart hygiene): same item name or same barcode more than once
        var dupNames = new QueryDef
        {
            Name = "أصناف مكررة محتملة",
            TableId = items.Id,
            Columns =
            [
                Grp("t", "Name", "اسم الصنف"),
                Agg("t", "Code", QueryAggregate.Count, "عدد التكرارات")
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Name" }],
            Limit = 5000
        };
        x.D.Queries.Add(dupNames);
        var dupBarcodes = new QueryDef
        {
            Name = "باركودات مكررة",
            TableId = items.Id,
            Columns =
            [
                Grp("t", "Barcode", "الباركود"),
                Agg("t", "Code", QueryAggregate.Count, "عدد التكرارات")
            ],
            Filters = new Dictionary<string, ConditionNode> { ["t"] = ConditionNode.Compare("Barcode", CompareOp.IsNotEmpty, null) },
            Sort = [new QuerySort { Alias = "t", Field = "Barcode" }],
            Limit = 5000
        };
        x.D.Queries.Add(dupBarcodes);

        // suspected duplicate movements: same item snapshot + date + quantity + document recorded
        // more than once (legitimate repeats stay visible too — the count column flags them for review)
        var dupMovements = new QueryDef
        {
            Name = "حركات محتملة التكرار",
            TableId = mv.Id,
            Columns =
            [
                Grp("t", "ItemNameSnapshot", "الصنف"),
                Grp("t", "MovementDate", "تاريخ الحركة"),
                Grp("t", "Quantity", "الكمية"),
                Grp("t", "DocumentNumber", "رقم المستند"),
                Agg("t", "MovementNumber", QueryAggregate.Count, "عدد التكرارات")
            ],
            Sort =
            [
                new QuerySort { Alias = "t", Field = "ItemNameSnapshot" },
                new QuerySort { Alias = "t", Field = "MovementDate" }
            ],
            Limit = 5000
        };
        x.D.Queries.Add(dupMovements);

        // stagnant analysis: movement count per item (0 = never moved) — stock-movement analysis
        var stagnant = new QueryDef
        {
            Name = "أصناف لم تتحرك",
            TableId = items.Id,
            Joins = [LeftJoin()],
            Columns =
            [
                Grp("t", "Code", "رقم الصنف"),
                Grp("t", "Name", "اسم الصنف"),
                Grp("t", "ItemType", "نوع الصنف"),
                Grp("t", "Unit", "الوحدة"),
                Agg("m", "MovementNumber", QueryAggregate.Count, "عدد الحركات")
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(stagnant);
    }

    // ================================================================== reports
    private static void Reports(Ctx x)
    {
        void R(string name, string title, string table, string columns, ConditionNode? filter = null, string? sort = null, string? group = null, bool landscape = false, string? subtitle = null, params string[] totals)
        {
            var t = x[table];
            var r = new ReportDef
            {
                Name = name, Title = title, Subtitle = subtitle, TableId = t.Id, Filter = filter, GroupBy = group, Landscape = landscape,
                Signatures = ["أمين المخزن", "المراجع", "المعتمد"], RightToLeft = true
            };
            foreach (var c in columns.Split(','))
                r.Columns.Add(new ReportColumn { Path = c, Header = t.Field(c)?.DisplayName ?? c, Aggregate = totals.Contains(c) ? AggregateKind.Sum : AggregateKind.None });
            if (sort is not null) foreach (var p in sort.Split(',')) r.Sort.Add(new SortSpec { Path = p.TrimStart('-'), Descending = p.StartsWith('-') });
            x.D.Reports.Add(r);
        }
        R("RptCurrentStock", "المخزون الحالي", Movement, "ItemCodeSnapshot,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,BalanceEffect", sort: "ItemNameSnapshot", group: "ItemID", landscape: true, totals: "BalanceEffect");
        R("RptRemaining", "الكميات المتبقية", Movement, "ItemCodeSnapshot,ItemNameSnapshot,UnitSnapshot,BalanceEffect", sort: "ItemNameSnapshot", group: "ItemID", landscape: true,
            subtitle: "الكمية المتبقية لكل صنف = إجمالي الوارد − إجمالي الصادر + صافي التسويات، مشتقة من الحركات ولا تُخزّن كقيمة يدوية.", totals: "BalanceEffect");
        R("RptInboundTotal", "إجمالي الوارد", Movement, "ItemNameSnapshot,Quantity", ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), sort: "ItemNameSnapshot", group: "ItemID", landscape: true,
            subtitle: "إجمالي الكمية الواردة لكل صنف (تجميع حسب الصنف).", totals: "Quantity");
        R("RptOutboundTotal", "إجمالي الصادر", Movement, "ItemNameSnapshot,Quantity,Recipient", ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), sort: "ItemNameSnapshot", group: "ItemID", landscape: true,
            subtitle: "إجمالي الكمية المصروفة لكل صنف (تجميع حسب الصنف).", totals: "Quantity");
        R("RptInboundBySupplier", "الوارد حسب المورد", Movement, "Supplier,Quantity", ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), sort: "Supplier", group: "Supplier", landscape: true,
            subtitle: "إجمالي الوارد لكل مورد.", totals: "Quantity");
        R("RptOutboundByRecipient", "الصادر حسب الجهة المستلمة", Movement, "Recipient,Quantity", ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), sort: "Recipient", group: "Recipient", landscape: true,
            subtitle: "إجمالي الصادر لكل جهة مستلمة.", totals: "Quantity");
        R("RptPeriodInbound", "الوارد خلال فترة", Movement, "MovementNumber,MovementDate,ItemNameSnapshot,Quantity,Supplier,DocumentNumber,Receiver,Notes", ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), "MovementDate", landscape: true, totals: "Quantity");
        R("RptPeriodOutbound", "الصادر خلال فترة", Movement, "MovementNumber,MovementDate,ItemNameSnapshot,Quantity,Recipient,DocumentNumber,Receiver,Notes", ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), "MovementDate", landscape: true, totals: "Quantity");
        R("RptItemMovements", "حركة صنف محدد", Movement, "MovementDate,MovementNumber,Type,Quantity,BalanceEffect,AdjustmentReason,DocumentNumber", sort: "ItemID,MovementDate", group: "ItemID", landscape: true, totals: "Quantity,BalanceEffect");
        R("RptItemCard", "بطاقة حركة صنف تفصيلية", Movement, "MovementDate,MovementNumber,Type,ItemCodeSnapshot,ItemNameSnapshot,Quantity,BalanceEffect,Supplier,Recipient,AdjustmentReason,DocumentNumber,Receiver,CreatedAt,Notes", sort: "ItemID,MovementDate", group: "ItemID", landscape: true, totals: "Quantity,BalanceEffect");
        R("RptDailyMovements", "الحركة اليومية", Movement, "MovementDate,MovementNumber,Type,ItemNameSnapshot,Quantity,BalanceEffect", sort: "MovementDate", group: "MovementDate", landscape: true, totals: "Quantity,BalanceEffect");
        R("RptMonthlyMovements", "الحركة الشهرية", Movement, "MovementDate,MovementNumber,Type,ItemNameSnapshot,Quantity,BalanceEffect", sort: "MovementDate", group: "MovementDate", landscape: true,
            subtitle: "صفوف الحركات مرتبة زمنيًا ومجمّعة يوميًا؛ للحصول على مجموع الشهر صفِّ «تاريخ الحركة» ضمن الشهر المطلوب واقرأ الإجمالي.", totals: "Quantity,BalanceEffect");
        R("RptTopIssued", "الأصناف الأكثر صرفًا", Movement, "ItemNameSnapshot,Quantity", ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), sort: "-Quantity", group: "ItemID", landscape: true,
            subtitle: "إجمالي الصادر لكل صنف؛ قارن الإجماليات لمعرفة الأصناف الأكثر صرفًا.", totals: "Quantity");
        R("RptLowStock", "الأصناف منخفضة الرصيد", Items, "Code,Name,ItemType,Unit,MinStock,ReorderPoint", ConditionNode.Compare("MinStock", CompareOp.GreaterThan, "0"), "Code",
            subtitle: "الأصناف ذات حد أدنى معرّف. لمعرفة المنخفضة فعليًا قارن الرصيد بالحد الأدنى في استعلام «كشف المخزون» — التقرير وحده لا يحسب الرصيد.");
        R("RptAdjustments", "التسويات", Movement, "MovementNumber,MovementDate,ItemNameSnapshot,Quantity,BalanceEffect,AdjustmentReason,DocumentNumber,Receiver,Notes", ConditionNode.Compare("Type", CompareOp.Equals, TypeAdj), "MovementDate", landscape: true,
            subtitle: "كل تسويات المخزون المعتمدة (موجبة للزيادة وسالبة للتصحيح) — تدخل في الرصيد كصافي تسويات.", totals: "Quantity,BalanceEffect");
        R("RptReceiptVoucher", "سند استلام (وارد)", Movement, "MovementNumber,MovementDate,ItemCodeSnapshot,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,Quantity,Supplier,DocumentNumber,Receiver,CreatedAt,Notes", ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), sort: "DocumentNumber,MovementNumber", group: "DocumentNumber", landscape: true,
            subtitle: "سند استلام مجمّع برقم المستند: كل أصناف السند الواحد تظهر في قسم واحد قابل للطباعة والتوقيع.", totals: "Quantity");
        R("RptIssueVoucher", "سند صرف (صادر)", Movement, "MovementNumber,MovementDate,ItemCodeSnapshot,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,Quantity,Recipient,DocumentNumber,Receiver,CreatedAt,Notes", ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), sort: "DocumentNumber,MovementNumber", group: "DocumentNumber", landscape: true,
            subtitle: "سند صرف مجمّع برقم المستند: كل أصناف السند الواحد تظهر في قسم واحد قابل للطباعة والتوقيع.", totals: "Quantity");
        R("RptNoMovementItems", "الأصناف التي لم تتحرك", Items, "Code,Name,Barcode,ItemType,Unit,MinStock,ReorderPoint,Notes", sort: "Code",
            subtitle: "للكشف الفعلي بعدد الحركات (صفر = لم يتحرك أبدًا) راجع استعلام «أصناف لم تتحرك» — هذا التقرير يعرض بطاقات الأصناف نفسها.");
    }

    // ================================================================== workflows
    private static Dictionary<string, WorkflowDef> Workflows(Ctx x)
    {
        var res = new Dictionary<string, WorkflowDef>();

        var alertCheck = new WorkflowDef
        {
            Name = "فحص تنبيهات المخزون",
            Description = "سير عمل يدوي (Manual) يُشغَّل من زر لوحة التحكم: اعتماد من مدير المخزون يوقف التشغيل وينشئ مهمة مراجعة لدى أمين المخزن، ثم إشعار ختام. مثال على خطوة Approval المعتمِدة قبل الإجراء.",
            Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.Manual }
        };
        alertCheck.Steps.Add(new WorkflowStep
        {
            Name = "اعتماد مدير المخزون", Type = WorkflowStepType.Approval,
            Params = new Dictionary<string, string> { ["Roles"] = "مدير المخزون", ["Title"] = "اعتماد فحص تنبيهات المخزون", ["Description"] = "اعتمد فحص تنبيهات انخفاض المخزون لهذه الجولة." }
        });
        alertCheck.Steps.Add(new WorkflowStep
        {
            Name = "مهمة المراجعة", Type = WorkflowStepType.CreateTask,
            Params = new Dictionary<string, string> { ["Title"] = "مراجعة الأصناف منخفضة المخزون من كشف المخزون", ["RoleName"] = "أمين المخزن", ["Priority"] = "عالية", ["DueDays"] = "1" }
        });
        alertCheck.Steps.Add(new WorkflowStep
        {
            Name = "إشعار الختام", Type = WorkflowStepType.Notify,
            Params = new Dictionary<string, string> { ["Title"] = "تم اعتماد فحص التنبيهات", ["Body"] = "أُنشئت مهمة مراجعة الأصناف منخفضة المخزون لدى أمين المخزن." }
        });
        x.D.Workflows.Add(alertCheck); res["alertCheck"] = alertCheck;

        var adjReview = new WorkflowDef
        {
            Name = "مراجعة التسويات",
            Description = "يشتعل عند إنشاء حركة تسوية جديدة: يُنشئ مهمة مراجعة لدى أمين المخزن ثم إشعارًا — كل تسوية تمر بمراجعة بشرية موثّقة بدل أن تتسلل إلى الأرصدة بصمت.",
            Trigger = new WorkflowTrigger
            {
                Type = WorkflowTriggerType.RecordCreated, TableId = x[Movement].Id,
                Condition = ConditionNode.Compare("Type", CompareOp.Equals, TypeAdj)
            }
        };
        adjReview.Steps.Add(new WorkflowStep
        {
            Name = "مهمة مراجعة التسوية", Type = WorkflowStepType.CreateTask,
            Params = new Dictionary<string, string> { ["Title"] = "مراجعة تسوية مخزون: {ItemNameSnapshot} بمقدار {Quantity} ({AdjustmentReason})", ["RoleName"] = "أمين المخزن", ["Priority"] = "عالية", ["DueDays"] = "1" }
        });
        adjReview.Steps.Add(new WorkflowStep
        {
            Name = "إشعار التسوية", Type = WorkflowStepType.Notify,
            Params = new Dictionary<string, string> { ["Title"] = "تم تسجيل تسوية مخزون", ["Body"] = "سُجّلت تسوية للصنف {ItemNameSnapshot} بكمية {Quantity}. بانتظار المراجعة." }
        });
        x.D.Workflows.Add(adjReview); res["adjReview"] = adjReview;
        return res;
    }

    // ================================================================== block graphs
    private static Dictionary<string, BlockGraph> BlockGraphs(Ctx x)
    {
        var res = new Dictionary<string, BlockGraph>();

        // مخطط 1: بداية ← جلب الأصناف ذات حد أدنى ← لكل صنف (مهمة مراجعة + تدقيق) ← إشعار الختام
        var g1 = new BlockGraph
        {
            Name = "فحص حدود المخزون",
            Description = "مخطط كتل ذكي يُشغَّل من لوحة التحكم: يجلب كل الأصناف ذات حد أدنى معرّف، ولكل صنف يُنشئ مهمة مراجعة رصيده وحدّه لدى أمين المخزن ويسجل حدث تدقيق، ثم يرسل إشعار ختام. الحكم الرقمي الفعلي على الانخفاض يظهر لحظيًا في «كشف المخزون» وشبكات التنبيه باللوحة؛ هذا المخطط يحوّله إلى مهام متابعة قابلة للتتبع.",
            Nodes =
            [
                new BlockNode { Id = "s", BlockId = "auto.start", Title = "بداية الفحص", X = 40, Y = 200 },
                new BlockNode { Id = "q", BlockId = "data.query", Title = "أصناف ذات حد أدنى", X = 300, Y = 60,
                    Props = new Dictionary<string, string> { ["table"] = x[Items].Id, ["field"] = "MinStock", ["operator"] = "GreaterThan", ["value"] = "0", ["limit"] = "1000" } },
                new BlockNode { Id = "fe", BlockId = "auto.for_each", Title = "لكل صنف", X = 560, Y = 200 },
                new BlockNode { Id = "tk", BlockId = "wf.task", Title = "مهمة مراجعة الرصيد", X = 820, Y = 120,
                    Props = new Dictionary<string, string> { ["title"] = "مراجعة رصيد صنف وحدّه الأدنى", ["role"] = "أمين المخزن", ["dueDays"] = "2" } },
                new BlockNode { Id = "au", BlockId = "action.audit", Title = "تسجيل الفحص", X = 1080, Y = 120,
                    Props = new Dictionary<string, string> { ["operation"] = "فحص حدود المخزون (مخطط كتل)" } },
                new BlockNode { Id = "nt", BlockId = "notify.send", Title = "إشعار الختام", X = 820, Y = 360,
                    Props = new Dictionary<string, string> { ["title"] = "اكتمل فحص حدود المخزون", ["body"] = "تم فحص الأصناف ذات الحدود المعرّفة وإنشاء مهام المراجعة." } }
            ],
            Links =
            [
                new BlockLink { FromNodeId = "s", FromPort = "next", ToNodeId = "fe", ToPort = "in" },
                new BlockLink { FromNodeId = "q", FromPort = "list", ToNodeId = "fe", ToPort = "list" },
                new BlockLink { FromNodeId = "fe", FromPort = "body", ToNodeId = "tk", ToPort = "in" },
                new BlockLink { FromNodeId = "fe", FromPort = "item", ToNodeId = "tk", ToPort = "record" },
                new BlockLink { FromNodeId = "tk", FromPort = "next", ToNodeId = "au", ToPort = "in" },
                new BlockLink { FromNodeId = "fe", FromPort = "done", ToNodeId = "nt", ToPort = "in" }
            ]
        };
        x.D.BlockGraphs.Add(g1); res["alertScan"] = g1;

        // مخطط 2: بداية ← عدّ الأصناف النشطة ← تحويل إلى نص ← إشعار بالعدد
        var g2 = new BlockGraph
        {
            Name = "إشعار بعدد الأصناف",
            Description = "مخطط كتل مصغّر: يعدّ الأصناف النشطة (data.count) ويحوّل العدد إلى نص ثم يرسله إشعارًا. يُشغَّل من لوحة التحكم.",
            Nodes =
            [
                new BlockNode { Id = "s", BlockId = "auto.start", Title = "بداية", X = 40, Y = 200 },
                new BlockNode { Id = "cnt", BlockId = "data.count", Title = "عدّ الأصناف النشطة", X = 300, Y = 100,
                    Props = new Dictionary<string, string> { ["table"] = x[Items].Id, ["field"] = "IsActive", ["value"] = "true" } },
                new BlockNode { Id = "tt", BlockId = "calc.to_text", Title = "تحويل لرقم إلى نص", X = 560, Y = 100 },
                new BlockNode { Id = "nt", BlockId = "notify.send", Title = "إرسال العدد", X = 820, Y = 200,
                    Props = new Dictionary<string, string> { ["title"] = "عدد الأصناف النشطة" } }
            ],
            Links =
            [
                new BlockLink { FromNodeId = "s", FromPort = "next", ToNodeId = "nt", ToPort = "in" },
                new BlockLink { FromNodeId = "cnt", FromPort = "count", ToNodeId = "tt", ToPort = "value" },
                new BlockLink { FromNodeId = "tt", FromPort = "out", ToNodeId = "nt", ToPort = "text" }
            ]
        };
        x.D.BlockGraphs.Add(g2); res["itemCount"] = g2;
        return res;
    }

    // ================================================================== rules
    private static void Rules(Ctx x)
    {
        var mv = x[Movement];

        x.D.Rules.Add(new RuleDef
        {
            Name = "حساب الأثر على الرصيد", Description = "BeforeSave: الأثر = −الكمية للصادر، والكمية كما هي للوارد، وكمية التسوية بإشارتها (موجبة للزيادة وسالبة للتصحيح).",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "BalanceEffect").Id, Value = "=IF(Type=\"صادر\",-Quantity,Quantity)" }] }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "بيانات الصنف مطلوبة", Description = "BeforeSave: الحركة تحتاج صنفًا مسجلًا (علاقة) أو اسم صنف غير مسجل مكتوبًا في اللقطة.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 2,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.All(
                    ConditionNode.Compare("ItemID", CompareOp.IsEmpty, null),
                    ConditionNode.Compare("ItemNameSnapshot", CompareOp.IsEmpty, null)),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "اختر صنفًا مسجلًا أو اكتب اسم الصنف غير المسجل في حقل «اسم الصنف»." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "كمية الوارد والصادر موجبة", Description = "BeforeSave: كمية الوارد والصادر يجب أن تكون أكبر من صفر — الكميات الصفرية أو السالبة تُرفض بدل أن تلوّث الأرصدة.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 3,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("(Type=\"وارد\" OR Type=\"صادر\") AND Quantity<=0"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "كمية الوارد والصادر يجب أن تكون أكبر من صفر." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "كمية التسوية لا تساوي صفرًا", Description = "BeforeSave: التسوية الصفرية لا معنى لها؛ الزيادة موجبة والتصحيح سالب.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 4,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("Type=\"تسوية\" AND Quantity=0"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "كمية التسوية لا تساوي صفرًا: أدخل مقدار الزيادة (+) أو مقدار التصحيح (−)." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "سبب التسوية مطلوب", Description = "BeforeSave: كل تسوية بلا سبب مرفوضة — السبب يوثّق لماذا تغيّر الرصيد خارج الوارد والصادر.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 5,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.All(
                    ConditionNode.Compare("Type", CompareOp.Equals, TypeAdj),
                    ConditionNode.Compare("AdjustmentReason", CompareOp.IsEmpty, null)),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "سبب التسوية مطلوب: وثّق سبب تعديل الرصيد (جرد، تلف، خطأ إدخال…). " }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "ختم اسم المورد من العلاقة", Description = "BeforeSave: عند اختيار مورد مسجل في حركة وارد يُختم اسمه على حقل «المورد» تلقائيًا (LOOKUP) فيبقى التاريخ مقروءًا حتى لو تغيّرت بيانات المورد لاحقًا.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 6,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("Type=\"وارد\" AND ISEMPTY(Supplier) AND ISNOTEMPTY(SupplierID)"),
                Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "Supplier").Id, Value = "=LOOKUP(\"SupplierID\",\"Name\")" }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "ختم اسم الجهة من العلاقة", Description = "BeforeSave: عند اختيار جهة مسجلة في حركة صادر يُختم اسمها على حقل «الجهة المستلمة» تلقائيًا (LOOKUP).",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 7,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("Type=\"صادر\" AND ISEMPTY(Recipient) AND ISNOTEMPTY(RecipientID)"),
                Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "Recipient").Id, Value = "=LOOKUP(\"RecipientID\",\"Name\")" }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "تعبئة المورد الافتراضي", Description = "BeforeSave: عند ترك «المورد» فارغًا في حركة وارد لصنف له مورد افتراضي، يُعبّأ تلقائيًا من بطاقة الصنف (LOOKUP).",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 8,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("Type=\"وارد\" AND ISEMPTY(Supplier)"),
                Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "Supplier").Id, Value = "=LOOKUP(\"ItemID\",\"DefaultSupplier\")" }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "تحذير حد إعادة الطلب", Description = "BeforeSave (جدول الأصناف): رسالة تحذير غير مانعة عند ضبط حد إعادة الطلب أقل من الحد الأدنى — الترتيب المنطقي هو إعادة الطلب ≥ الأدنى.",
            TableId = x[Items].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("COALESCE(ReorderPoint,0)<COALESCE(MinStock,0)"),
                Effects = [new RuleEffect { Type = RuleEffectType.ShowMessage, Message = "تنبيه: حد إعادة الطلب أقل من الحد الأدنى للمخزون — راجِع ضبط الحدود من بطاقة الصنف." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "تأكيد تسجيل الحركة", Description = "AfterSave: إشعار تأكيد ببيانات الحركة المسجلة.",
            TableId = mv.Id, Triggers = [RuleTrigger.AfterSave], Priority = 9,
            Branches = [new RuleBranch
            {
                Condition = null,
                Effects = [new RuleEffect { Type = RuleEffectType.Notify, Message = "تم تسجيل حركة {Type} للصنف {ItemNameSnapshot} بكمية {Quantity}." }]
            }]
        });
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
    private static ComponentDef Hint(string name, double y, string text)
    {
        var l = C(ComponentType.Label, name, 20, y, 1160, 44, text);
        l.Props[PropKeys.FontSize] = "13";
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
    private static ComponentDef QueryGrid(string name, string title, QueryDef q, double x, double y, double w, double h)
    {
        var g = C(ComponentType.DataGrid, name, x, y, w, h, title);
        g.Props[PropKeys.QueryId] = q.Id;
        g.Props[PropKeys.PageSize] = "50";
        return g;
    }
    private static ComponentDef Kpi(string name, double kx, double ky, string text, TableDef t, AggregateKind agg, string? valueField, ConditionNode? filter, string icon)
    {
        var k = C(ComponentType.Kpi, name, kx, ky, 280, 110, text);
        k.Props[PropKeys.TableId] = t.Id; k.Props[PropKeys.Aggregate] = agg.ToString(); k.Props[PropKeys.Icon] = icon;
        if (valueField is not null) k.Props[PropKeys.ValueFieldId] = t.Field(valueField)!.Id;
        if (filter is not null) k.Props[PropKeys.Filter] = Json.Serialize(filter, false);
        k.Props[PropKeys.Format] = "#,0.###";
        return k;
    }
    private static ScreenDef Screen(Ctx x, string name, string title, string icon, ScreenKind kind = ScreenKind.Page)
    {
        var s = new ScreenDef { Name = name, Title = title, Icon = icon, Kind = kind };
        x.D.Screens.Add(s);
        return s;
    }
    private static void Z(ScreenDef s) { for (var i = 0; i < s.Components.Count; i++) s.Components[i].ZIndex = i; }

    // ================================================================== screens
    private static Dictionary<string, ScreenDef> Screens(Ctx x, FormSet forms, Dictionary<string, WorkflowDef> workflows, Dictionary<string, BlockGraph> graphs)
    {
        var sc = new Dictionary<string, ScreenDef>();
        sc["items"] = ItemsScreen(x, forms.Item);
        sc["in"] = MovementScreen(x, "InboundScreen", "الوارد", "📥", forms.Inbound, TypeIn,
            "اختر الصنف أو اكتب اسمه لغير المسجل، ثم الكمية الواردة والمورد ورقم المستند والمستلم. بنفس رقم المستند لعدة حركات تُبنى سندات وارد متعددة الأصناف (استعلام «سندات الوارد»). الحفظ يحدّث رصيد الصنف فورًا.",
            "MovementNumber,MovementDate,Type,ItemID,ItemNameSnapshot,Quantity,BalanceEffect,Supplier,DocumentNumber,Receiver,CreatedAt", showStatement: true);
        sc["out"] = MovementScreen(x, "OutboundScreen", "الصادر", "📤", forms.Outbound, TypeOut,
            "اختر الصنف والكمية المصروفة والجهة المستلمة ورقم المستند. الحفظ يرفض أي صرف يجعل رصيد الصنف سالبًا (ما لم يُسمح من الإعدادات) — راجع «الكمية المتبقية» في شاشة المخزون قبل الصرف الكبير.",
            "MovementNumber,MovementDate,Type,ItemID,ItemNameSnapshot,Quantity,BalanceEffect,Recipient,DocumentNumber,Receiver,CreatedAt", showStatement: true);
        sc["adj"] = MovementScreen(x, "AdjustmentScreen", "التسويات", "⚖", forms.Adjustment, TypeAdj,
            "التسوية تصحح الرصيد خارج الوارد والصادر: موجبة لزيادة الرصيد (جرد فعلي أكبر) وسالبة لتصحيحه (تلف/نقص). سبب التسوية إلزامي، وكل تسوية تُنشئ مهمة مراجعة لدى أمين المخزن (سير عمل «مراجعة التسويات»). صافي التسويات يدخل في الكمية المتبقية.",
            "MovementNumber,MovementDate,Type,ItemID,ItemNameSnapshot,Quantity,BalanceEffect,AdjustmentReason,DocumentNumber,Receiver,CreatedAt");
        sc["suppliers"] = PartiesScreen(x, forms.ByTable[Suppliers], Suppliers, "SuppliersScreen", "الموردون", "🚚",
            "Code,Name,ContactPerson,Phone,Email,Address,IsActive",
            "اختر موردًا مسجلًا من منتقي «المورد المسجل» داخل حركة الوارد، أو اكتب اسم مورد غير مسجل نصيًا. فتح المورد يعرض كل وارداته. المورد المرتبط بحركات لا يُحذف — عطّله بدلًا من حذفه.");
        sc["recipients"] = PartiesScreen(x, forms.ByTable[Recipients], Recipients, "RecipientsScreen", "الجهات المستلمة", "🏢",
            "Code,Name,RecipientType,ContactPerson,Phone,IsActive",
            "اختر جهة مسجلة من منتقي «الجهة المستلمة المسجلة» داخل حركة الصادر، أو اكتب الاسم نصيًا لجهة غير مسجلة. فتح الجهة يعرض كل صادراتها. الجهة المرتبطة بحركات لا تُحذف — عطّلها بدلًا من حذفها.");
        sc["stock"] = StockScreen(x, forms.Item);
        sc["search"] = SearchScreen(x, forms.Movement);
        sc["settings"] = SettingsScreen(x, forms.ByTable[Settings]);
        sc["dashboard"] = Dashboard(x, sc, workflows, graphs);
        return sc;
    }

    private static ScreenDef MovementScreen(Ctx x, string name, string title, string icon, FormDef form, string type, string hint, string cols, bool showStatement = false)
    {
        var t = x[Movement];
        var s = Screen(x, name, title, icon);
        var refresh = A(ActionType.Refresh, ("Target", "grid"));
        var search = C(ComponentType.SearchBox, "txtSearch", 460, 108, 360, 34);
        search.Props[PropKeys.TargetComponent] = "grid"; search.Props[PropKeys.Placeholder] = $"ابحث في {title}...";
        s.Components.AddRange([Title(title), search, Hint("lblHint", 152, hint)]);
        double bx = 20; const double by = 62;
        void Add(ComponentDef b) { b.X = bx; b.Y = by; bx += b.Width + 8; s.Components.Add(b); }
        Add(Btn("btnNew", 0, 0, 110, "＋ جديد", A(ActionType.Add, ("TableId", t.Id), ("FormId", form.Id)), refresh));
        Add(Btn("btnOpen", 0, 0, 90, "فتح", A(ActionType.OpenRecord, ("TableId", t.Id), ("FormId", form.Id)), refresh));
        Add(Btn("btnDelete", 0, 0, 110, "حذف", A(ActionType.Delete, ("TableId", t.Id)), refresh));
        Add(Btn("btnExport", 0, 0, 130, "تصدير Excel", A(ActionType.ExportXlsx, ("TableId", t.Id))));
        Add(Btn("btnHome", 0, 0, 130, "⌂ الرئيسية", A(ActionType.OpenScreen, ("ScreenId", x.D.HomeScreenId ?? ""))));
        var filter = ConditionNode.Compare("Type", CompareOp.Equals, type);
        if (showStatement)
        {
            // live balance reference under the movements grid: the remaining qty of every item is
            // visible on the same screen before/while recording (especially before issuing).
            s.Components.Add(Grid("grid", t, form, 20, 206, 1160, 400, filter, cols));
            s.Components.Add(QueryGrid("gridStatement", "كشف المخزون — الكمية المتبقية وحالة كل صنف", x.Q["كشف المخزون"], 20, 622, 1160, 240));
            s.Height = 900;
        }
        else
            s.Components.Add(Grid("grid", t, form, 20, 206, 1160, 560, filter, cols));
        Z(s);
        return s;
    }

    private static ScreenDef ItemsScreen(Ctx x, FormDef form)
    {
        var s = DesignOps.GenerateListScreen(x.D, x[Items], form);
        var t = x[Items];
        s.Components.Add(Btn("btnDeactivate", 880, 16, 150, "تعطيل الصنف",
            A(ActionType.SetField, ("TableId", t.Id), ("Field", "IsActive"), ("Value", "false")),
            A(ActionType.Refresh, ("Target", "grid"))));
        s.Components.Add(Btn("btnHome", 1040, 16, 140, "⌂ الرئيسية", A(ActionType.OpenScreen, ("ScreenId", x.D.HomeScreenId ?? ""))));
        if (s.FindComponent("grid") is { } g) { g.Height = 590; g.Props[PropKeys.Columns] = "Code,Name,Barcode,ItemType,Unit,Location,CostPrice,MinStock,ReorderPoint,IsActive,Notes"; }
        if (s.FindComponent("lblTitle") is { } l) l.Text = "إدارة الأصناف";
        s.Title = "إدارة الأصناف";
        s.Components.Add(Hint("lblHint", 720, "فتح الصنف يعرض بطاقته كاملة مع سجل حركاته (وارد/صادر/تسويات). قبل إضافة صنف جديد ابحث بالاسم أو الباركود — استعلاما «أصناف مكررة محتملة» و«باركودات مكررة» يكشفان التكرار بأثر رجعي. الحذف ممنوع للصنف المرتبط بحركات؛ عطّله بدلًا من حذفه للحفاظ على التاريخ."));
        s.Height = 800;
        Z(s);
        return s;
    }

    private static ScreenDef PartiesScreen(Ctx x, FormDef form, string table, string screenName, string title, string icon, string cols, string hint)
    {
        var s = DesignOps.GenerateListScreen(x.D, x[table], form);
        s.Name = screenName; s.Title = title; s.Icon = icon;
        s.Components.Add(Btn("btnHome", 1040, 16, 140, "⌂ الرئيسية", A(ActionType.OpenScreen, ("ScreenId", x.D.HomeScreenId ?? ""))));
        if (s.FindComponent("grid") is { } g) { g.Height = 520; g.Props[PropKeys.Columns] = cols; }
        if (s.FindComponent("lblTitle") is { } l) l.Text = title;
        s.Components.Add(Hint("lblHint", 660, hint));
        s.Height = 740;
        Z(s);
        return s;
    }

    private static ScreenDef StockScreen(Ctx x, FormDef itemForm)
    {
        var s = Screen(x, "StockScreen", "المخزون", "∑", ScreenKind.Dashboard);
        var items = x[Items]; var mv = x[Movement];
        s.Components.Add(Title("المخزون"));
        s.Components.Add(Hint("lblHint", 104,
            "الأرصدة تُحسب مباشرةً من الحركات (وارد − صادر + صافي التسويات) ولا تُخزَّن كقيمة قابلة للتعديل. «كشف المخزون» أسفله يعرض لكل صنف الكمية المتبقية وحالتها؛ ولتفصيل إجمالي الوارد والصادر وعدد الحركات وآخر تاريخ استخدم استعلامات «إجمالي الوارد للصنف» و«إجمالي الصادر للصنف» و«صافي تسويات الصنف». النقر المزدوج على صنف في جدول الأصناف يفتح بطاقته مع سجل حركاته."));
        ConditionNode Type(string v) => ConditionNode.Compare("Type", CompareOp.Equals, v);
        var kIn = Kpi("kpiIn", 20, 160, "إجمالي الوارد", mv, AggregateKind.Sum, "Quantity", Type(TypeIn), "📥");
        var kOut = Kpi("kpiOut", 310, 160, "إجمالي الصادر", mv, AggregateKind.Sum, "Quantity", Type(TypeOut), "📤");
        var kAdj = Kpi("kpiAdj", 600, 160, "صافي التسويات", mv, AggregateKind.Sum, "Quantity", Type(TypeAdj), "⚖");
        var kMov = Kpi("kpiMov", 890, 160, "إجمالي الحركات", mv, AggregateKind.Count, null, null, "↔");
        var kItems = Kpi("kpiItems", 20, 280, "إجمالي الأصناف", items, AggregateKind.Count, null, ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "📦");
        var kBal = Kpi("kpiBal", 310, 280, "صافي المخزون (وحدات)", mv, AggregateKind.Sum, "BalanceEffect", null, "∑");
        foreach (var k in new[] { kMov, kItems }) k.Props[PropKeys.Format] = "#,0";
        var byType = C(ComponentType.Chart, "chartType", 20, 410, 570, 300, "الكميات حسب نوع الحركة");
        byType.Props[PropKeys.TableId] = mv.Id; byType.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byType.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byType.Props[PropKeys.GroupFieldId] = mv.Field("Type")!.Id;
        byType.Props[PropKeys.ChartType] = "Bar";
        var byMonth = C(ComponentType.Chart, "chartMonth", 610, 410, 570, 300, "الكميات شهرياً");
        byMonth.Props[PropKeys.TableId] = mv.Id; byMonth.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byMonth.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byMonth.Props[PropKeys.GroupFieldId] = mv.Field("MovementDate")!.Id;
        byMonth.Props[PropKeys.ChartType] = "Line"; byMonth.Props[PropKeys.Period] = "month";
        s.Components.AddRange([kIn, kOut, kAdj, kMov, kItems, kBal, byType, byMonth]);
        s.Components.Add(QueryGrid("gridStockStatement", "كشف المخزون — الكمية المتبقية وحالة كل صنف", x.Q["كشف المخزون"], 20, 730, 1160, 300));
        s.Components.Add(Grid("gridItems", items, itemForm, 20, 1050, 1160, 300, columns: "Code,Name,Barcode,ItemType,Unit,Location,MinStock,ReorderPoint,Notes", readOnly: true));
        s.Height = 1380;
        Z(s);
        return s;
    }

    private static ScreenDef SearchScreen(Ctx x, FormDef movementForm)
    {
        var s = Screen(x, "SearchScreen", "البحث", "🔍");
        s.Components.Add(Title("البحث الموحّد"));
        s.Components.Add(Hint("lblHint", 104,
            "ابحث برقم الحركة أو الصنف أو التاريخ أو المورد أو الجهة المستلمة أو رقم المستند. البحث الفوري الجزئي فعّال أثناء الكتابة. للبحث في الأصناف بالاسم أو الباركود استخدم «البحث الموحّد» في التنقل."));
        var box = C(ComponentType.SearchBox, "txtSearch", 20, 62, 400, 36);
        box.Props[PropKeys.TargetComponent] = "grid"; box.Props[PropKeys.Placeholder] = "ابحث بالنص...";
        s.Components.Add(box);
        s.Components.Add(Grid("grid", x[Movement], movementForm, 20, 150, 1160, 560,
            columns: "MovementNumber,MovementDate,CreatedAt,Type,ItemID,ItemNameSnapshot,Quantity,BalanceEffect,Supplier,Recipient,DocumentNumber,Notes"));
        Z(s);
        return s;
    }

    private static ScreenDef SettingsScreen(Ctx x, FormDef form)
    {
        var s = DesignOps.GenerateListScreen(x.D, x[Settings], form);
        s.Title = "الإعدادات";
        if (s.FindComponent("lblTitle") is { } l) l.Text = "الإعدادات";
        s.Components.Add(Btn("btnBackup", 640, 16, 140, "نسخ احتياطي", A(ActionType.Backup)));
        s.Components.Add(Btn("btnRestore", 790, 16, 150, "استعادة نسخة", A(ActionType.Confirm, ("Message", "ستستعيد نسخة احتياطية وتحل محل البيانات الحالية بعد إنشاء نسخة أمان تلقائية. متابعة؟")), A(ActionType.RestoreBackup)));
        s.Components.Add(Btn("btnRefresh", 950, 16, 160, "⟳ تحديث البيانات", A(ActionType.Refresh, ("Target", "grid"))));
        s.Components.Add(Hint("lblHint", 730,
            "«السماح بالرصيد السالب» إعداد حقيقي: عند إيقافه (الافتراضي) يرفض المحرك أي حركة تجعل رصيد صنف سالبًا تاريخيًا. فحص سلامة النظام الكامل متاح من مدير الأنظمة (زر «فحص السلامة»). النسخ الاحتياطي التلقائي مضبوط كل 24 ساعة من إعدادات النظام."));
        if (s.FindComponent("grid") is { } g) g.Props[PropKeys.Columns] = "OrganizationName,WarehouseName,WarehouseManager,DefaultMinStock,DefaultUnit,AllowNegativeStock,PrintHeader,PrintFooter,Notes";
        s.Height = 790;
        Z(s);
        return s;
    }

    private static ScreenDef Dashboard(Ctx x, Dictionary<string, ScreenDef> sc, Dictionary<string, WorkflowDef> workflows, Dictionary<string, BlockGraph> graphs)
    {
        var s = Screen(x, "SmartInventoryHome", "الرئيسية", "📊", ScreenKind.Dashboard);
        var items = x[Items]; var mv = x[Movement];
        s.Components.Add(Title("لوحة التحكم"));
        s.Components.Add(Btn("btnPrint", 1010, 14, 170, "🖨 طباعة كشف المخزون",
            A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == "RptCurrentStock").Id))));
        ConditionNode Type(string v) => ConditionNode.Compare("Type", CompareOp.Equals, v);
        var kItems = Kpi("kpiItems", 20, 110, "إجمالي الأصناف", items, AggregateKind.Count, null, ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "📦");
        var kIn = Kpi("kpiIn", 310, 110, "إجمالي الوارد", mv, AggregateKind.Sum, "Quantity", Type(TypeIn), "📥");
        var kOut = Kpi("kpiOut", 600, 110, "إجمالي الصادر", mv, AggregateKind.Sum, "Quantity", Type(TypeOut), "📤");
        var kAdj = Kpi("kpiAdj", 890, 110, "صافي التسويات", mv, AggregateKind.Sum, "Quantity", Type(TypeAdj), "⚖");
        var kBal = Kpi("kpiBal", 20, 230, "صافي المخزون (وحدات)", mv, AggregateKind.Sum, "BalanceEffect", null, "∑");
        var kMov = Kpi("kpiMov", 310, 230, "إجمالي الحركات", mv, AggregateKind.Count, null, null, "↔");
        foreach (var k in new[] { kItems, kMov }) k.Props[PropKeys.Format] = "#,0";
        foreach (var (kpi, key) in new[] { (kIn, "in"), (kOut, "out"), (kAdj, "adj"), (kBal, "stock"), (kMov, "search"), (kItems, "items") })
            kpi.Events["Click"] = [A(ActionType.OpenScreen, ("ScreenId", sc[key].Id))];
        var byType = C(ComponentType.Chart, "chartType", 20, 360, 570, 300, "الكميات حسب نوع الحركة");
        byType.Props[PropKeys.TableId] = mv.Id; byType.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byType.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byType.Props[PropKeys.GroupFieldId] = mv.Field("Type")!.Id;
        byType.Props[PropKeys.ChartType] = "Bar";
        var byMonth = C(ComponentType.Chart, "chartMonth", 610, 360, 570, 300, "الكميات شهرياً");
        byMonth.Props[PropKeys.TableId] = mv.Id; byMonth.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byMonth.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byMonth.Props[PropKeys.GroupFieldId] = mv.Field("MovementDate")!.Id;
        byMonth.Props[PropKeys.ChartType] = "Line"; byMonth.Props[PropKeys.Period] = "month";
        s.Components.AddRange([kItems, kIn, kOut, kAdj, kBal, kMov, byType, byMonth]);
        // smart quick actions: block-graph scan, item count notice, approved alert-check workflow
        double sx = 20; const double sy = 676;
        void Smart(string name, string text, double w, ActionStep step)
        {
            var b = Btn(name, sx, sy, w, text, step);
            sx += w + 8; s.Components.Add(b);
        }
        Smart("btnGraphScan", "🔔 فحص حدود المخزون (مخطط كتل)", 280, A(ActionType.RunBlockGraph, ("GraphId", graphs["alertScan"].Id)));
        Smart("btnGraphCount", "📊 إشعار بعدد الأصناف (مخطط كتل)", 260, A(ActionType.RunBlockGraph, ("GraphId", graphs["itemCount"].Id)));
        Smart("btnWorkflowCheck", "✅ اعتماد فحص التنبيهات (سير عمل)", 270, A(ActionType.RunWorkflow, ("WorkflowId", workflows["alertCheck"].Name)));
        s.Components.Add(Hint("lblAlerts", 732,
            "تنبيهات المخزون — مصنّفة تلقائيًّا من الأرصدة الفعلية (وارد − صادر + تسويات) مقابل الحد الأدنى وحد إعادة الطلب لكل صنف:"));
        s.Components.Add(QueryGrid("gridLow", "أصناف منخفضة المخزون", x.Q["أصناف منخفضة المخزون"], 20, 788, 570, 170));
        s.Components.Add(QueryGrid("gridReorder", "أصناف وصلت إلى حد إعادة الطلب", x.Q["أصناف وصلت إلى حد إعادة الطلب"], 610, 788, 570, 170));
        s.Components.Add(QueryGrid("gridZero", "أصناف ذات رصيد صفري", x.Q["أصناف ذات رصيد صفري"], 20, 970, 570, 170));
        s.Components.Add(QueryGrid("gridNegative", "أصناف ذات رصيد سالب", x.Q["أصناف ذات رصيد سالب"], 610, 970, 570, 170));
        var recent = Grid("gridRecent", mv, null, 20, 1162, 1160, 190, columns: "MovementNumber,MovementDate,Type,ItemNameSnapshot,Quantity,BalanceEffect", readOnly: true);
        s.Components.Add(recent);
        double bx = 20; const double by = 1374;
        void Nav(string name, string text, string key, double w = 160)
        {
            var b = Btn(name, bx, by, w, text, A(ActionType.OpenScreen, ("ScreenId", sc[key].Id)));
            bx += w + 8; s.Components.Add(b);
        }
        Nav("btnGoItems", "📦 الأصناف", "items");
        Nav("btnGoIn", "📥 الوارد", "in");
        Nav("btnGoOut", "📤 الصادر", "out");
        Nav("btnGoAdj", "⚖ التسويات", "adj");
        Nav("btnGoStock", "∑ المخزون", "stock");
        Nav("btnGoSearch", "🔍 البحث", "search");
        Nav("btnGoSettings", "🛠 الإعدادات", "settings");
        s.Height = 1470;
        Z(s);
        return s;
    }

    // ================================================================== navigation
    private static void Navigation(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var d = x.D;
        d.HomeScreenId = sc["dashboard"].Id;
        // MovementScreen «الرئيسية» buttons were created before HomeScreenId existed; repoint them now.
        foreach (var s in sc.Values)
            foreach (var c in s.Components)
                if (c.Name == "btnHome" && c.Events.TryGetValue("Click", out var steps))
                    foreach (var step in steps) step.Params["ScreenId"] = sc["dashboard"].Id;
        DesignOps.AddNav(d, "الرئيسية", NavTargetType.Screen, sc["dashboard"].Id, "📊");
        DesignOps.AddNav(d, "إدارة الأصناف", NavTargetType.Screen, sc["items"].Id, "📦");
        var ops = DesignOps.AddNav(d, "الحركات", NavTargetType.Group, null, "↔");
        DesignOps.AddNav(d, "الوارد", NavTargetType.Screen, sc["in"].Id, "📥", ops);
        DesignOps.AddNav(d, "الصادر", NavTargetType.Screen, sc["out"].Id, "📤", ops);
        DesignOps.AddNav(d, "التسويات", NavTargetType.Screen, sc["adj"].Id, "⚖", ops);
        DesignOps.AddNav(d, "الموردون", NavTargetType.Screen, sc["suppliers"].Id, "🚚");
        DesignOps.AddNav(d, "الجهات المستلمة", NavTargetType.Screen, sc["recipients"].Id, "🏢");
        DesignOps.AddNav(d, "المخزون", NavTargetType.Screen, sc["stock"].Id, "∑");
        DesignOps.AddNav(d, "البحث", NavTargetType.Screen, sc["search"].Id, "🔍");
        DesignOps.AddNav(d, "الإعدادات", NavTargetType.Screen, sc["settings"].Id, "🛠");
        DesignOps.EnsureStandardNavigation(d); // «التقارير» group + tasks, unified search, notifications
        DesignOps.AddNav(d, "سجل التدقيق", NavTargetType.Audit, null, "🛡");
    }

    // ================================================================== roles
    private static List<RoleTemplate> Roles(Ctx x)
    {
        Dictionary<string, TablePermission> All(TablePermission p) => x.T.Keys.ToDictionary(k => k, _ => p);
        var opKeys = x.Ops.Values.Select(o => "operation:" + o.OperationId).ToArray();
        RoleTemplate Role(string name, string description, SystemPermission sys, Dictionary<string, TablePermission> tables, params string[] keys) =>
            new() { Name = name, Description = description, System = sys, TablesByName = tables, Actions = keys.Concat(opKeys).ToDictionary(k => k, _ => true) };
        void Set(Dictionary<string, TablePermission> t, TablePermission p, params string[] names) { foreach (var n in names) t[n] = p; }

        var admin = All(Full);
        var keeper = All(RO);
        Set(keeper, RWD, Items, Movement);
        Set(keeper, RW, Settings, OperationLog);
        var inbound = All(RO);
        Set(inbound, RWD, Movement);
        Set(inbound, RW, Items);
        var outbound = All(RO);
        Set(outbound, RWD, Movement);
        Set(outbound, RW, Items);
        var reader = All(RO);

        return
        [
            Role("مدير المخزون", "إدارة كل بيانات وإعدادات المخزون والنسخ الاحتياطي واعتماد فحوصات التنبيه داخل هذا النظام فقط؛ ليس مديراً للمنصة.",
                SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup | SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks | SystemPermission.DesignReports | SystemPermission.ManageReports,
                admin, "smart:doc.in", "smart:doc.out", "smart:doc.adj", "smart:itemcard", "smart:graph.alertscan", "smart:graph.count", "smart:workflow.alertcheck"),
            Role("أمين المخزن", "إدارة الأصناف وتسجيل وتعديل وحذف كل حركات الوارد والصادر والتسويات والإعدادات، واستلام مهام مراجعة التسويات والتنبيهات.",
                SystemPermission.Run | SystemPermission.ManageTasks, keeper, "smart:doc.in", "smart:doc.out", "smart:doc.adj", "smart:itemcard", "smart:graph.alertscan", "smart:graph.count"),
            Role("مسؤول الوارد", "تسجيل حركات الوارد والأصناف. ملاحظة: الوارد والصادر والتسويات في سجل واحد، فلا يفصل المحرك صلاحيات الحذف حسب النوع.",
                SystemPermission.Run, inbound, "smart:doc.in", "smart:itemcard", "smart:graph.count"),
            Role("مسؤول الصادر", "تسجيل حركات الصادر والأصناف. ملاحظة: الوارد والصادر والتسويات في سجل واحد، فلا يفصل المحرك صلاحيات الحذف حسب النوع.",
                SystemPermission.Run, outbound, "smart:doc.out", "smart:itemcard", "smart:graph.count"),
            Role("مراجع المخزون", "مراجعة الأصناف والحركات والتسويات والتنبيهات وتشغيل فحوصاتها دون تعديل البيانات التشغيلية.",
                SystemPermission.Run | SystemPermission.ManageTasks, reader, "smart:itemcard", "smart:graph.alertscan", "smart:graph.count"),
            Role("قراءة فقط", "عرض وطباعة وتصدير التقارير والاستعلامات دون أي تعديل.",
                SystemPermission.Run, reader, "smart:itemcard"),
        ];
    }
}
