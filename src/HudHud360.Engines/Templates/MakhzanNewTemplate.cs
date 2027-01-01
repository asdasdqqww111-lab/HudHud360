using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Importable template «مخزن نيو» (Product ID: MakhzanNew) — an administrative single-warehouse
/// inventory system for HudHud360 with ONE unified movement card (وارد/صادر adapt in place),
/// direct ledger movements protected by the platform's derived-stock guard, per-item identity
/// by internal id + unique auto code (ITM-####) fully independent of identical names (exact
/// name+type+unit duplicates blocked at the database, similar names merely warned about),
/// opening balances and stocktake adjustments as classified movements, a six-column stock
/// statement (item label carries its code), and safe correction by cancel + linked copy.
/// Structure only — no demo or operational data is inserted.
/// </summary>
public static class MakhzanNewTemplate
{
    public const string Id = "MakhzanNew";
    public const string Name = "مخزن نيو";
    public const string SystemName = "مخزن نيو";

    private const string Items = "Items", Suppliers = "Suppliers", Entities = "ReceivingEntities",
        Movement = "StockMovements", Stocktakes = "StocktakeDocuments", StocktakeLines = "StocktakeDetails",
        Settings = "InventorySettings";

    private const string TypeIn = "وارد", TypeOut = "صادر";
    private const string StatusActive = "نشطة", StatusCancelled = "ملغاة";
    private const string ClassNormal = "عادية", ClassOpening = "رصيد افتتاحي", ClassAdjIn = "تسوية زيادة", ClassAdjOut = "تسوية نقص";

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
            Name = "مخزن نيو", IsDark = true, Primary = "#1D4ED8", Accent = "#0F766E",
            Background = "#0B0F14", Surface = "#151B22", Text = "#F5F5F5", MutedText = "#A7A9AD",
            Border = "#454A55", InputBackground = "#1C242E", InputBorder = "#454A55"
        };
        d.Settings.RightToLeft = true;
        d.Settings.Language = "ar";
        d.Settings.RequireDeleteReason = true;
        d.Settings.DateFormat = "yyyy/MM/dd";
        d.Settings.AutoBackupHours = 24;
        d.Settings.BackupRetention = 5;
        d.Tasks = new TaskSettings
        {
            Statuses = ["جديدة", "قيد المتابعة", "منجزة", "ملغاة"],
            Priorities = ["منخفضة", "متوسطة", "عالية", "عاجلة"],
            CompletedStatus = "منجزة"
        };
        // الرصيد المشتق: الحارس يقرأ EffectiveQuantity (صفر للملغاة) فيستبعد الملغاة من كل حساب،
        // ويمنع أي كتابة (بطاقة/شبكة/استيراد) تجعل الرصيد سالبًا تاريخيًا عند تعطيل السماح.
        d.DerivedStock = new DerivedStockDef { Enabled = true, QuantityField = "EffectiveQuantity" };
        Tables(x);
        Relations(x);
        Tune(x);
        var forms = Forms(x);
        StockOperations(x);   // تصنيف الحالة + التقاط/اعتماد الجرد + نسخ تصحيحي
        Queries(x);
        Reports(x);
        var screens = Screens(x, forms);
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
        Table(x, Items, "الأصناف", "📦",
            "Code|رقم الصنف|auto(ITM-)!;Name|اسم الصنف|text*;Category|نوع الصنف|choice(منتج/مادة خام/قطع غيار/مستهلكات/أخرى)*;" +
            "Unit|الوحدة|choice(قطعة/علبة/كرتون/كيلوغرام/لتر/متر/حزمة/طرد)*;Barcode|الباركود|text!;MinStock|الحد الأدنى للمخزون|dec;" +
            "StoragePlace|مكان التخزين|text;IsActive|نشط|bool;Description|وصف الصنف|long;" +
            "Notes|ملاحظات|long;CreatedAt|تاريخ الإنشاء|datetime;UpdatedAt|تاريخ آخر تعديل|datetime",
            "سجل مركزي للأصناف: يُعرَّف كل صنف مرة واحدة بمعرّف داخلي ثابت ورقم صنف تلقائي فريد (ITM-0001…) لا يتغير أبدًا — حتى إن تشابهت الأسماء تمامًا (الاسم وحده ليس معرّفًا). التطابق الكامل (الاسم+النوع+الوحدة) ممنوع بفهرس فريد على مستوى قاعدة البيانات؛ أما تشابه الاسم مع اختلاف النوع أو الوحدة فمسموح مع وجوب التمييز بالرقم. «اسم الصنف مع رقمه» حقل عرض محسوب آليًا يُستخدم في كشف المخزون. الرصيد لا يُخزَّن هنا: يُشتق دائمًا من الحركات النشطة. حذف صنف له حركات ممنوع — عطّله بدلًا من حذفه؛ والتعطيل يمنع حركات جديدة ويبقي التاريخ ظاهرًا. لا تُغيّر وحدة صنف له حركات مؤثرة (أنشئ صنفًا مستقلًا بالوحدة الجديدة).");

        Table(x, Suppliers, "الموردون", "🚚",
            "Code|كود المورد|auto(SUP-)!;Name|اسم المورد|text*;Phone|الهاتف|phone;Address|العنوان|text;" +
            "ContactPerson|مسؤول التواصل|text;IsActive|نشط|bool;Notes|ملاحظات|long",
            "سجل الموردين المعتمدين: الاختيار في حركات الوارد من هذا السجل فقط (المورد إلزامي للوارد العادي). يُمنع حذف مورد مرتبط بحركات — عطّله بدلًا من حذفه.");

        Table(x, Entities, "الجهات المستلمة", "🏢",
            "Code|كود الجهة|auto(ENT-)!;Name|اسم الجهة|text*;EntityType|نوع الجهة|choice(إدارة/قسم/موظف/جهة أخرى)*;" +
            "ContactPerson|المسؤول|text;Phone|الهاتف|phone;IsActive|نشط|bool;Notes|ملاحظات|long",
            "سجل الجهات المستلمة: الاختيار في حركات الصادر من هذا السجل فقط (الجهة إلزامية للصادر العادي). يُمنع حذف جهة مرتبطة بحركات — عطّلها بدلًا من حذفها.");

        Table(x, Movement, "حركات المخزون", "↔",
            "MovementNumber|رقم الحركة|auto(MOV-)!;Type|نوع الحركة|choice(وارد/صادر)*;MovementClass|تصنيف الحركة|choice(عادية/رصيد افتتاحي/تسوية زيادة/تسوية نقص);" +
            "Status|حالة الحركة|choice(نشطة/ملغاة);MovementDate|تاريخ الحركة|date*;ItemCodeSnapshot|رقم الصنف|text;ItemNameSnapshot|اسم الصنف|text;" +
            "ItemTypeSnapshot|نوع الصنف|text;UnitSnapshot|الوحدة|text;QuantityIn|الكمية الواردة|dec;QuantityOut|الكمية الصادرة|dec;" +
            "Quantity|الكمية|dec;EffectiveQuantity|الكمية المؤثرة|dec;BalanceEffect|الأثر في الرصيد|dec;InEffect|الوارد المؤثر|dec;OutEffect|الصادر المؤثر|dec;" +
            "SupplierNameSnapshot|المورد|text;RecipientNameSnapshot|الجهة المستلمة|text;DocumentNumber|رقم السند|text;Receiver|المستلم|text;" +
            "Reason|السبب|text;CancelReason|سبب الإلغاء|text;CorrectsMovementId|الحركة الأصلية المصححة|int;StocktakeId|محضر الجرد المرتبط|int;" +
            "Notes|ملاحظة|long;CreatedAt|تاريخ الإنشاء|datetime;UpdatedAt|تاريخ آخر تعديل|datetime",
            "بطاقة حركة موحدة واحدة للوارد والصادر يتكيف محتواها مع نوع الحركة: الوارد يُظهر المورد والكمية الواردة، والصادر يُظهر الجهة المستلمة والكمية الصادرة، مع تنقية القيم غير المناسبة عند التبديل. الصنف إلزامي من سجل الأصناف بمعرّفه الداخلي وبياناته تُختم تلقائيًا. التصنيفات: عادية، رصيد افتتاحي (وارد)، تسوية زيادة (وارد)، تسوية نقص (صادر) — معادلة المخزون موحدة: إجمالي الوارد يشمل الافتتاحي وتسويات الزيادة، وإجمالي الصادر يشمل تسويات النقص. الحقول المؤثرة محسوبة بالقواعد وصفرٌ للملغاة؛ الإلغاء بحالة «ملغاة» وسبب فيبقى السجل ويخرج من الحسابات. التصحيح الموثق: إلغاء الحركة القديمة ثم نسخها كحركة تصحيحية مرتبطة بها (زر «نسخ كحركة تصحيحية»). الكمية موجبة حتى ثلاث منازل عشرية.");

        Table(x, Stocktakes, "محاضر الجرد", "🔎",
            "DocNo|رقم المحضر|auto(STK-)!;DocDate|تاريخ الجرد|date*;State|حالة المحضر|choice(مسودة/قيد الجرد/معتمد/ملغى);" +
            "CountedBy|القائم بالجرد|text;CreatedBy|أنشأه|text;CreatedAt|تاريخ الإنشاء|datetime;CapturedBy|التقط الدفتري|text;" +
            "CapturedAt|وقت الالتقاط|datetime;ApprovedBy|اعتمد التسوية|text;ApprovedAt|وقت الاعتماد|datetime;" +
            "CancelReason|سبب الإلغاء|text;Notes|ملاحظات|long;UpdatedAt|تاريخ آخر تعديل|datetime",
            "محاضر الجرد: إنشاء المحضر ثم «التقاط الدفتري» (لقطة الأرصدة بوقتها) ثم إدخال الفعلي في التفاصيل (الفارغ = لم يُجرد وليس صفرًا) ثم «اعتماد التسوية» الذي يتحقق من ثبات الأرصدة منذ الالتقاط وينشئ حركات التسوية (زيادة وارد/نقص صادر) بتصنيفها وأسبابها. الحفظ وحده لا يمس المخزون أبدًا.");

        Table(x, StocktakeLines, "تفاصيل الجرد", "🔎",
            "ItemCode|رقم الصنف|text;ItemName|اسم الصنف|text;ItemType|نوع الصنف|text;Unit|الوحدة|text;" +
            "BookQty|الرصيد الدفتري وقت الالتقاط|dec;ActualQty|الكمية الفعلية|dec;DiffQty|الفرق (فعلي − دفتري)|dec;" +
            "Reason|سبب الفرق|text;Notes|ملاحظات|long",
            "تفاصيل الجرد لكل صنف بمعرّفه الداخلي ولقطات بياناته: دفتري ملتقط بوقت الالتقاط، فعلي يُدخله الجارِد (فارغ = لم يُجرد)، وفرق محسوب آليًا. سبب الفرق إلزامي عند اعتماد التسوية.");

        Table(x, Settings, "إعدادات المخزن", "🛠",
            "SystemName|اسم النظام|text;WarehouseName|اسم المخزن|text;WarehouseManager|مسؤول المخزن|text;" +
            "DefaultMinStock|الحد الافتراضي للأدنى|dec;DefaultUnit|الوحدة الافتراضية|choice(قطعة/علبة/كرتون/كيلوغرام/لتر/متر/حزمة/طرد);" +
            "AllowNegativeStock|السماح بالرصيد السالب|bool;PrintHeader|ترويسة الطباعة|text;PrintFooter|تذييل الطباعة|text;Notes|ملاحظات|long",
            "سجل إعدادات واحد نشط. «السماح بالرصيد السالب» مفعّل/معطّل فعليًا في محرك المنصة بشكل موحد على كل مسارات الكتابة: عند التعطيل (الافتراضي) تُرفض أي حركة تجعل رصيد صنف سالبًا في أي نقطة زمنية، وعند التفعيل تظهر الأرصدة السالبة كما هي في المخزون والتقارير. النسخ الاحتياطي التلقائي كل 24 ساعة من إعدادات النظام، واليدوي من أزرار شاشة الإعدادات.");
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
        Rel(x, Items, Movement, "ItemID", "الصنف", required: true);
        Rel(x, Items, StocktakeLines, "ItemID", "الصنف", required: true);
        Rel(x, Suppliers, Movement, "SupplierID", "المورد");
        Rel(x, Entities, Movement, "RecipientID", "الجهة المستلمة");
        Rel(x, Stocktakes, StocktakeLines, "StocktakeId", "المحضر", required: true);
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
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Decimal)) f.Settings.Decimals = 3;
        foreach (var t in x.T.Values)
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Boolean && f.Name is "IsActive")) f.DefaultValue = "true";

        x.F(Items, "Code").Settings.AutoNumberPadding = 4;
        x.F(Suppliers, "Code").Settings.AutoNumberPadding = 4;
        x.F(Entities, "Code").Settings.AutoNumberPadding = 4;
        x.F(Movement, "MovementNumber").Settings.AutoNumberPadding = 6;
        x.F(Stocktakes, "DocNo").Settings.AutoNumberPadding = 4;
        x.F(Items, "MinStock").Settings.Min = 0;
        x.F(Movement, "QuantityIn").Settings.Min = 0;
        x.F(Movement, "QuantityOut").Settings.Min = 0;
        x.F(Movement, "MovementDate").DefaultValue = "=TODAY()";
        x.F(Movement, "Status").DefaultValue = StatusActive;
        x.F(Movement, "MovementClass").DefaultValue = ClassNormal;
        x.F(Movement, "CreatedAt").DefaultValue = "=NOW()";
        x.F(Movement, "UpdatedAt").DefaultValue = "=NOW()";
        x.F(Items, "CreatedAt").DefaultValue = "=NOW()";
        x.F(Items, "UpdatedAt").DefaultValue = "=NOW()";
        x.F(Settings, "DefaultMinStock").Settings.Min = 0;
        x.F(Settings, "AllowNegativeStock").DefaultValue = "false"; // الافتراضي: منع الرصيد السالب
        x.F(Stocktakes, "State").DefaultValue = "مسودة";
        x.F(Stocktakes, "DocDate").DefaultValue = "=TODAY()";
        x.F(Stocktakes, "CreatedAt").DefaultValue = "=NOW()";
        x.F(Stocktakes, "UpdatedAt").DefaultValue = "=NOW()";

        ReadOnly(x[Movement], "MovementNumber", "ItemCodeSnapshot", "ItemNameSnapshot", "ItemTypeSnapshot", "UnitSnapshot",
            "Quantity", "EffectiveQuantity", "BalanceEffect", "InEffect", "OutEffect", "SupplierNameSnapshot", "RecipientNameSnapshot",
            "CreatedAt", "UpdatedAt");
        ReadOnly(x[Items], "Code", "CreatedAt", "UpdatedAt");
        ReadOnly(x[Suppliers], "Code");
        ReadOnly(x[Entities], "Code");
        ReadOnly(x[Stocktakes], "DocNo", "CreatedAt", "UpdatedAt");
        ReadOnly(x[StocktakeLines], "ItemCode", "ItemName", "ItemType", "Unit", "DiffQty");

        Order(x[Items], "Code", "Name", "Category", "Unit", "Barcode", "MinStock", "StoragePlace", "IsActive", "Description", "CreatedAt", "UpdatedAt", "Notes");
        Order(x[Suppliers], "Code", "Name", "Phone", "ContactPerson", "Address", "IsActive", "Notes");
        Order(x[Entities], "Code", "Name", "EntityType", "ContactPerson", "Phone", "IsActive", "Notes");
        Order(x[Movement], "MovementNumber", "Type", "MovementClass", "Status", "MovementDate", "ItemID",
            "ItemCodeSnapshot", "ItemNameSnapshot", "ItemTypeSnapshot", "UnitSnapshot", "QuantityIn", "QuantityOut",
            "Quantity", "EffectiveQuantity", "BalanceEffect", "SupplierID", "RecipientID", "SupplierNameSnapshot", "RecipientNameSnapshot",
            "DocumentNumber", "Receiver", "Reason", "CancelReason", "CorrectsMovementId", "StocktakeId", "Notes", "CreatedAt", "UpdatedAt");
        Order(x[Stocktakes], "DocNo", "DocDate", "State", "CountedBy", "CreatedBy", "CreatedAt", "CapturedBy", "CapturedAt", "ApprovedBy", "ApprovedAt", "CancelReason", "Notes", "UpdatedAt");
        Order(x[StocktakeLines], "StocktakeId", "ItemID", "ItemCode", "ItemName", "ItemType", "Unit", "BookQty", "ActualQty", "DiffQty", "Reason", "Notes");
        Order(x[Settings], "SystemName", "WarehouseName", "WarehouseManager", "DefaultMinStock", "DefaultUnit", "AllowNegativeStock", "PrintHeader", "PrintFooter", "Notes");

        x[Items].DisplayFieldId = x.F(Items, "Name").Id;
        x[Suppliers].DisplayFieldId = x.F(Suppliers, "Name").Id;
        x[Entities].DisplayFieldId = x.F(Entities, "Name").Id;
        x[Movement].DisplayFieldId = x.F(Movement, "MovementNumber").Id;
        x[Stocktakes].DisplayFieldId = x.F(Stocktakes, "DocNo").Id;

        IndexDef Ix(string table, bool unique, params string[] fields) => new() { Name = string.Join("_", fields), Unique = unique, FieldIds = fields.Select(f => x.F(table, f).Id).ToList() };
        // منع التطابق الكامل: الاسم + النوع + الوحدة فريد على مستوى قاعدة البيانات (التشابه وحده مسموح)
        x[Items].Indexes.Add(Ix(Items, true, "Name", "Category", "Unit"));
        x[Items].Indexes.Add(Ix(Items, false, "Code"));
        x[Movement].Indexes.Add(Ix(Movement, false, "ItemID", "MovementDate"));
        x[Movement].Indexes.Add(Ix(Movement, false, "Type", "Status", "MovementDate"));
        x[Movement].Indexes.Add(Ix(Movement, false, "DocumentNumber", "MovementDate"));
        x[StocktakeLines].Indexes.Add(Ix(StocktakeLines, false, "StocktakeId", "ItemID"));
        x[Movement].Field("MovementDate")!.Indexed = true;
        x[Movement].Field("MovementNumber")!.Indexed = true;
        x[Items].Field("Code")!.Indexed = true;
    }

    // ================================================================== forms
    private static FormFieldDef FF(Ctx x, string table, string field, string? label = null, bool ro = false, bool hidden = false, string? def = null, int span = 1, bool? required = null) =>
        new() { FieldId = x.F(table, field).Id, Label = label, ReadOnly = ro || x.F(table, field).ReadOnly, Hidden = hidden, DefaultValue = def, ColumnSpan = span, Required = required };

    private static FormDef MovementForm(Ctx x)
    {
        var f = new FormDef { Name = "MovementForm", Title = "بطاقة حركة مخزون", TableId = x[Movement].Id, Width = 720, AllowDrafts = false };
        var sec = new FormSection { Title = "بطاقة حركة مخزون موحدة (وارد / صادر)", Columns = 2 };
        sec.Fields.Add(FF(x, Movement, "MovementNumber", "رقم الحركة", ro: true));
        sec.Fields.Add(FF(x, Movement, "Type", "نوع الحركة", required: true));        // أول حقل رئيسي بعد الرقم
        sec.Fields.Add(FF(x, Movement, "Status", "حالة الحركة"));
        sec.Fields.Add(FF(x, Movement, "MovementDate", "تاريخ الحركة", required: true));
        sec.Fields.Add(FF(x, Movement, "ItemID", "الصنف", required: true));
        sec.Fields.Add(FF(x, Movement, "ItemCodeSnapshot", "رقم الصنف", ro: true));
        sec.Fields.Add(FF(x, Movement, "ItemNameSnapshot", "اسم الصنف", ro: true));
        sec.Fields.Add(FF(x, Movement, "ItemTypeSnapshot", "نوع الصنف", ro: true));
        sec.Fields.Add(FF(x, Movement, "UnitSnapshot", "الوحدة", ro: true));
        sec.Fields.Add(FF(x, Movement, "QuantityIn", "الكمية الواردة"));
        sec.Fields.Add(FF(x, Movement, "QuantityOut", "الكمية الصادرة"));
        sec.Fields.Add(FF(x, Movement, "Quantity", "الكمية", ro: true));
        sec.Fields.Add(FF(x, Movement, "BalanceEffect", "الأثر في الرصيد", ro: true));
        sec.Fields.Add(FF(x, Movement, "SupplierID", "المورد"));
        sec.Fields.Add(FF(x, Movement, "RecipientID", "الجهة المستلمة"));
        sec.Fields.Add(FF(x, Movement, "DocumentNumber", "رقم السند"));
        sec.Fields.Add(FF(x, Movement, "Receiver", "المستلم"));
        sec.Fields.Add(FF(x, Movement, "MovementClass", "تصنيف الحركة"));
        sec.Fields.Add(FF(x, Movement, "Reason", "السبب"));
        sec.Fields.Add(FF(x, Movement, "CancelReason", "سبب الإلغاء"));
        sec.Fields.Add(FF(x, Movement, "CorrectsMovementId", "الحركة الأصلية المصححة (رقمها)"));
        sec.Fields.Add(FF(x, Movement, "StocktakeId", "محضر الجرد المرتبط", ro: true));
        sec.Fields.Add(FF(x, Movement, "Notes", "ملاحظة", span: 2));
        sec.Fields.Add(FF(x, Movement, "CreatedAt", "تاريخ الإنشاء", ro: true));
        sec.Fields.Add(FF(x, Movement, "UpdatedAt", "تاريخ آخر تعديل", ro: true));
        f.Sections.Add(sec);
        x.D.Forms.Add(f);
        return f;
    }

    private sealed record FormSet(FormDef Item, FormDef Movement, FormDef Stocktake, Dictionary<string, FormDef> ByTable);

    private static FormSet Forms(Ctx x)
    {
        var byTable = new Dictionary<string, FormDef>();
        foreach (var name in new[] { Suppliers, Entities, Settings, StocktakeLines })
            byTable[name] = DesignOps.GenerateForm(x.D, x[name]);
        byTable[Settings].AllowDrafts = false;

        var itemForm = DesignOps.GenerateForm(x.D, x[Items]);
        itemForm.Width = 800;
        itemForm.ChildRelationIds = [x.Rel[$"{Movement}.ItemID"].Id, x.Rel[$"{StocktakeLines}.ItemID"].Id];
        byTable[Items] = itemForm;

        var stocktakeForm = StocktakeForm(x);
        return new FormSet(itemForm, MovementForm(x), stocktakeForm, byTable);
    }

    private static FormDef StocktakeForm(Ctx x)
    {
        var f = new FormDef { Name = "StocktakeForm", Title = "محضر جرد", TableId = x[Stocktakes].Id, Width = 860, AllowDrafts = true };
        var s1 = new FormSection { Title = "بيانات المحضر", Columns = 2 };
        s1.Fields.Add(FF(x, Stocktakes, "DocNo", "رقم المحضر", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "DocDate", "تاريخ الجرد", required: true));
        s1.Fields.Add(FF(x, Stocktakes, "State", "حالة المحضر", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "CountedBy", "القائم بالجرد"));
        s1.Fields.Add(FF(x, Stocktakes, "CreatedBy", "أنشأه", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "CreatedAt", "تاريخ الإنشاء", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "CapturedBy", "التقط الدفتري", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "CapturedAt", "وقت الالتقاط", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "ApprovedBy", "اعتمد التسوية", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "ApprovedAt", "وقت الاعتماد", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "CancelReason", "سبب الإلغاء"));
        s1.Fields.Add(FF(x, Stocktakes, "Notes", "ملاحظات", span: 2));
        s1.Fields.Add(FF(x, Stocktakes, "UpdatedAt", "تاريخ آخر تعديل", ro: true));
        f.Sections.Add(s1);
        f.ChildRelationIds = [x.Rel[$"{StocktakeLines}.StocktakeId"].Id];
        x.D.Forms.Add(f);
        return f;
    }

    // ================================================================== operations
    private sealed class Ob
    {
        public readonly List<OperationNode> Nodes = [];
        public OperationNode N(K kind, string name, string expr = "", string target = "", string reference = "", Dictionary<string, string>? bindings = null)
        {
            var n = new OperationNode { Kind = kind, Name = name, Expression = expr, Target = target, Reference = reference, Bindings = bindings ?? [] };
            Nodes.Add(n); return n;
        }
        public OperationNode Start() => N(K.Start, "البداية");
        public OperationNode Ret(string expr) => N(K.Return, "إرجاع النتيجة", expr, "Result");
        public static void L(OperationNode from, OperationNode to) => from.Next = to.Id;
        public static void A(OperationNode from, OperationNode to) => from.Alternate = to.Id;
    }

    private static OperationVariable IV(string name, T type) => new() { Name = name, Type = type, Scope = S.Input };
    private static OperationVariable LV(string name, T type) => new() { Name = name, Type = type, Scope = S.Local };

    private static ComplexOperation NewOp(Ctx x, string key, string name, string english, string description, List<OperationVariable> variables, List<OperationNode> nodes, string? idem = null)
    {
        var op = new ComplexOperation
        {
            Name = name, EnglishName = english, Description = description, Category = "المخزون",
            Status = OperationStatus.Published, MaxRows = 10000, MaxSteps = 100000, TimeoutMs = 60000,
            Variables = variables, Nodes = nodes, IdempotencyKey = idem ?? ""
        };
        x.D.ComplexOperations.Add(op);
        x.Ops[key] = op;
        return op;
    }

    /// <summary>حلقة تجميع رصيد صنف من أثر الحركات (BalanceEffect): Set Bal=0 ثم حلقة مجمعة.</summary>
    private static OperationNode BalanceLoop(Ob b, string itemExpr)
    {
        var set0 = b.N(K.Set, "تصفير مجمّع الرصيد", "0", "Bal");
        var loop = b.N(K.ForEach, "تجميع حركات الصنف", "[AllMovements]", "Mov2");
        var iff = b.N(K.If, "حركة لهذا الصنف؟", $"[Mov2.ItemID] = {itemExpr}");
        var acc = b.N(K.Set, "إضافة الأثر", "[Bal] + [Mov2.BalanceEffect]", "Bal");
        Ob.L(set0, loop); Ob.L(loop, iff); Ob.L(iff, acc); Ob.L(acc, loop); Ob.A(iff, loop);
        return loop;
    }
    private static OperationNode BalHead(Ob b) => b.Nodes.Find(nd => nd.Target == "Bal" && nd.Kind == K.Set)!;

    /// <summary>Projection op for the stock statement's first column: «الكود – الاسم», always current
    /// (computed per row after SQL, so it never depends on the auto-code stamping order).</summary>
    private static void LabelOp(Ctx x)
    {
        var b = new Ob();
        var start = b.Start();
        var ret = b.Ret("CONCAT(COALESCE([Code],\"\"),\" – \",COALESCE([Name],\"\"))");
        Ob.L(start, ret);
        var codeVar = IV("Code", T.String); codeVar.Nullable = true;
        var nameVar = IV("Name", T.String); nameVar.Nullable = true;
        NewOp(x, "ItemLabel", "ملصق الصنف (الرقم – الاسم)", "ItemLabel",
            "عملية إسقاط عرض داخلية لكشف المخزون: تجمع رقم الصنف واسمه في ملصق واحد «ITM-0001 – مسامير» لتمييز الأصناف المتشابهة الاسم. لا تكتب بيانات.",
            [codeVar, nameVar], b.Nodes);
    }

    private static void StockOperations(Ctx x)
    {
        LabelOp(x);
        ClassifyOps(x);
        CaptureOp(x);
        AdoptOp(x);
        CopyCorrectionOp(x);
    }

    // ---------- classification helpers ----------
    private static void ClassifyOps(Ctx x)
    {
        void Make(string key, string name, string english, string description, string returnExpression, string returnName)
        {
            var b = new Ob();
            var start = b.Start();
            var ret = b.Ret(returnExpression); ret.Name = returnName;
            Ob.L(start, ret);
            NewOp(x, key, name, english, description,
            [
                // Nullable: aggregate inputs are NULL for items that never moved (LEFT JOIN sums)
                new() { Name = "Balance", Type = T.Decimal, Scope = S.Input, Nullable = true },
                new() { Name = "MinStock", Type = T.Decimal, Scope = S.Input, Nullable = true }
            ], b.Nodes);
        }

        Make("StockStatus", "حالة المخزون", "StockStatus",
            "تصنيف حالة مخزون صنف من رصيده وحدّه الأدنى: سالب ← صفري ← منخفض ← متوفر.",
            "IF(COALESCE([Balance],0)<0,\"رصيد سالب\",IF(COALESCE([Balance],0)=0,\"رصيد صفري\",IF(AND(COALESCE([MinStock],0)>0,COALESCE([Balance],0)<=COALESCE([MinStock],0)),\"منخفض\",\"متوفر\")))",
            "الحالة");
        Make("IsLow", "صنف منخفض الرصيد؟", "IsLowStock",
            "مرشح تنبيه اللوحة: رصيد موجب لا يتجاوز الحد الأدنى للمخزون.",
            "AND(COALESCE([Balance],0)>0,COALESCE([MinStock],0)>0,COALESCE([Balance],0)<=COALESCE([MinStock],0))", "النتيجة");
        Make("IsZero", "صنف ذو رصيد صفري؟", "IsZeroBalance",
            "مرشح تنبيه اللوحة: الرصيد صفر تمامًا.",
            "COALESCE([Balance],0)=0", "النتيجة");
        Make("IsNegative", "صنف ذو رصيد سالب؟", "IsNegativeBalance",
            "مرشح الرصيد السالب (يظهر عند السماح بالسالب من الإعدادات).",
            "COALESCE([Balance],0)<0", "النتيجة");
    }

    // ---------- التقاط جرد ----------
    private static void CaptureOp(Ctx x)
    {
        var b = new Ob();
        var vars = new List<OperationVariable>
        {
            IV("StocktakeId", T.Integer),
            LV("Stk", T.Dictionary), LV("ItRow", T.Dictionary), LV("Mov2", T.Dictionary),
            LV("Existing", T.List), LV("AllItems", T.List), LV("AllMovements", T.List), LV("AllDetsTmp", T.List),
            LV("Bal", T.Decimal)
        };

        var start = b.Start();
        var readStk = b.N(K.Read, "قراءة محضر الجرد", "[StocktakeId]", "Stk", x[Stocktakes].Id);
        var vState = b.N(K.Validate, "المحضر مسودة؟", "[Stk.State] = \"مسودة\"");
        var readDets = b.N(K.Read, "قراءة كل تفاصيل الجرد", "", "AllDetsTmp", x[StocktakeLines].Id);
        var filt = b.N(K.Filter, "تفاصيل هذا المحضر", "[Item.StocktakeId] = [StocktakeId]", "Existing", "AllDetsTmp");
        var vEmpty = b.N(K.Validate, "لم يُلتقط بعد؟", "COUNT([Existing]) = 0");
        var readItems = b.N(K.Read, "قراءة كل الأصناف", "", "AllItems", x[Items].Id);
        var readMovs = b.N(K.Read, "قراءة كل الحركات", "", "AllMovements", x[Movement].Id);
        Ob.L(start, readStk); Ob.L(readStk, vState); Ob.L(vState, readDets); Ob.L(readDets, filt); Ob.L(filt, vEmpty); Ob.L(vEmpty, readItems); Ob.L(readItems, readMovs);

        var loopItems = b.N(K.ForEach, "التقاط دفتري لكل صنف نشط", "[AllItems]", "ItRow");
        Ob.L(readMovs, loopItems);
        var ifActive = b.N(K.If, "صنف نشط؟", "[ItRow.IsActive]");
        Ob.L(loopItems, ifActive); Ob.A(ifActive, loopItems);
        var balLoop = BalanceLoop(b, "[ItRow.id]");
        Ob.L(ifActive, BalHead(b));
        var createDet = b.N(K.Create, "إنشاء سطر الجرد بالدفتري", "", "", x[StocktakeLines].Id, new Dictionary<string, string>
        {
            ["StocktakeId"] = "[StocktakeId]", ["ItemID"] = "[ItRow.id]", ["ItemCode"] = "[ItRow.Code]",
            ["ItemName"] = "[ItRow.Name]", ["ItemType"] = "[ItRow.Category]", ["Unit"] = "[ItRow.Unit]", ["BookQty"] = "[Bal]"
        });
        Ob.A(balLoop, createDet); Ob.L(createDet, loopItems);

        var updStk = b.N(K.Update, "نقل المحضر لقيد الجرد", "[StocktakeId]", "", x[Stocktakes].Id, new Dictionary<string, string>
        {
            ["State"] = "\"قيد الجرد\"", ["CapturedBy"] = "USER()", ["CapturedAt"] = "NOW()"
        });
        var ret = b.Ret("\"تم التقاط الأرصدة الدفترية\"");
        Ob.A(loopItems, updStk); Ob.L(updStk, ret);

        NewOp(x, "Capture", "التقاط جرد", "CaptureStocktake",
            "التقاط الأرصدة الدفترية لمحضر جرد مسودة: ينشئ سطرًا لكل صنف نشط برصيد مساوٍ لمجموع آثار حركاته النشطة الآن، ويوثّق وقت الالتقاط وملتقطه. لا يمس أي رصيد. المدخل StocktakeId معرّف المحضر.",
            vars, b.Nodes, idem: "[StocktakeId]");
    }

    // ---------- اعتماد تسوية جرد (حركات تسوية) ----------
    private static void AdoptOp(Ctx x)
    {
        var b = new Ob();
        var vars = new List<OperationVariable>
        {
            IV("StocktakeId", T.Integer),
            LV("Stk", T.Dictionary), LV("D", T.Dictionary), LV("D2", T.Dictionary), LV("Mov2", T.Dictionary),
            LV("Dets", T.List), LV("AllMovements", T.List), LV("AllDetsTmp", T.List),
            LV("Bal", T.Decimal), LV("Diff", T.Decimal), LV("MType", T.String), LV("MClass", T.String), LV("QtyAbs", T.Decimal)
        };

        var start = b.Start();
        var readStk = b.N(K.Read, "قراءة محضر الجرد", "[StocktakeId]", "Stk", x[Stocktakes].Id);
        var vState = b.N(K.Validate, "المحضر قيد الجرد؟", "[Stk.State] = \"قيد الجرد\"");
        var readDets = b.N(K.Read, "قراءة كل تفاصيل الجرد", "", "AllDetsTmp", x[StocktakeLines].Id);
        var filt = b.N(K.Filter, "تفاصيل هذا المحضر", "[Item.StocktakeId] = [StocktakeId]", "Dets", "AllDetsTmp");
        var vAny = b.N(K.Validate, "توجد تفاصيل ملتقطة؟", "COUNT([Dets]) >= 1");
        var readMovs = b.N(K.Read, "قراءة كل الحركات", "", "AllMovements", x[Movement].Id);
        Ob.L(start, readStk); Ob.L(readStk, vState); Ob.L(vState, readDets); Ob.L(readDets, filt); Ob.L(filt, vAny); Ob.L(vAny, readMovs);

        // تحقق الحداثة وسبب الفرق لكل سطر مُدخل فعليًا
        var loopD = b.N(K.ForEach, "التحقق من حداثة كل سطر مُجرد", "[Dets]", "D");
        Ob.L(readMovs, loopD);
        var ifCounted = b.N(K.If, "سطر مُدخل فعليًا؟", "NOT(ISEMPTY([D.ActualQty]))");
        Ob.L(loopD, ifCounted); Ob.A(ifCounted, loopD);
        var balLoop = BalanceLoop(b, "[D.ItemID]");
        Ob.L(ifCounted, BalHead(b));
        var vFresh = b.N(K.Validate, "لا حركة بعد الالتقاط لهذا الصنف", "[Bal] = [D.BookQty]");
        var vReasonRow = b.N(K.Validate, "سبب الفرق مطلوب", "OR([D.ActualQty]=[D.BookQty],LEN([D.Reason])>0)");
        Ob.A(balLoop, vFresh); Ob.L(vFresh, vReasonRow); Ob.L(vReasonRow, loopD);

        // إنشاء حركات التسوية للفروق غير الصفرية
        var loopD2 = b.N(K.ForEach, "إنشاء حركات التسوية", "[Dets]", "D2");
        Ob.A(loopD, loopD2);
        var ifDiff = b.N(K.If, "سطر بفرق غير صفري؟", "AND(NOT(ISEMPTY([D2.ActualQty])),[D2.ActualQty]-[D2.BookQty]!=0)");
        var setDiff = b.N(K.Set, "حساب الفرق", "[D2.ActualQty]-[D2.BookQty]", "Diff");
        var setType = b.N(K.Set, "نوع حركة التسوية وتصنيفها", "IF([Diff]>0,\"وارد\",\"صادر\")", "MType");
        var setClass = b.N(K.Set, "تصنيف التسوية", "IF([Diff]>0,\"تسوية زيادة\",\"تسوية نقص\")", "MClass");
        var setQty = b.N(K.Set, "الكمية المطلقة", "ABS([Diff])", "QtyAbs");
        var createMov = b.N(K.Create, "إنشاء حركة التسوية", "", "", x[Movement].Id, new Dictionary<string, string>
        {
            ["Type"] = "[MType]", ["MovementClass"] = "[MClass]", ["Status"] = "\"نشطة\"",
            ["MovementDate"] = "[Stk.DocDate]", ["ItemID"] = "[D2.ItemID]",
            ["QuantityIn"] = "IF([Diff]>0,[QtyAbs],0)", ["QuantityOut"] = "IF([Diff]<0,[QtyAbs],0)",
            ["DocumentNumber"] = "CONCAT(\"تسوية جرد \",[Stk.DocNo])", ["Reason"] = "[D2.Reason]",
            ["StocktakeId"] = "[StocktakeId]", ["Notes"] = "\"تسوية من محضر الجرد\""
        });
        Ob.L(loopD2, ifDiff); Ob.L(ifDiff, setDiff); Ob.L(setDiff, setType); Ob.L(setType, setClass); Ob.L(setClass, setQty); Ob.L(setQty, createMov);
        Ob.L(createMov, loopD2); Ob.A(ifDiff, loopD2);

        var updStk = b.N(K.Update, "اعتماد محضر الجرد", "[StocktakeId]", "", x[Stocktakes].Id, new Dictionary<string, string>
        {
            ["State"] = "\"معتمد\"", ["ApprovedBy"] = "USER()", ["ApprovedAt"] = "NOW()"
        });
        var ret = b.Ret("\"تم اعتماد تسوية الجرد\"");
        Ob.A(loopD2, updStk); Ob.L(updStk, ret);

        NewOp(x, "Adopt", "اعتماد تسوية الجرد", "AdoptStocktake",
            "اعتماد تسوية محضر جرد قيد التنفيذ في معاملة ذرية واحدة: يتحقق أولًا من أن رصيد كل صنف مُدخل فعليًا لم يتغير منذ الالتقاط وأن لكل فرق سببًا، ثم ينشئ حركة تسوية لكل فرق (وارد/تسوية زيادة أو صادر/تسوية نقص) بتاريخ المحضر وسببه، وأخيرًا يوسم المحضر «معتمد». المدخل StocktakeId معرّف المحضر.",
            vars, b.Nodes, idem: "[StocktakeId]");
    }

    // ---------- نسخ حركة ملغاة كتصحيحية ----------
    private static void CopyCorrectionOp(Ctx x)
    {
        var b = new Ob();
        var vars = new List<OperationVariable>
        {
            IV("MovementId", T.Integer),
            LV("Mov", T.Dictionary), LV("NewRow", T.Dictionary), LV("NewId", T.Integer)
        };

        var start = b.Start();
        var read = b.N(K.Read, "قراءة الحركة الأصلية", "[MovementId]", "Mov", x[Movement].Id);
        var vState = b.N(K.Validate, "الحركة الأصلية ملغاة؟", "[Mov.Status] = \"ملغاة\"");
        var create = b.N(K.Create, "إنشاء الحركة التصحيحية", "", "NewId", x[Movement].Id, new Dictionary<string, string>
        {
            ["Type"] = "[Mov.Type]", ["MovementClass"] = "[Mov.MovementClass]", ["Status"] = "\"نشطة\"",
            ["MovementDate"] = "[Mov.MovementDate]", ["ItemID"] = "[Mov.ItemID]",
            ["QuantityIn"] = "[Mov.QuantityIn]", ["QuantityOut"] = "[Mov.QuantityOut]",
            ["SupplierID"] = "[Mov.SupplierID]", ["RecipientID"] = "[Mov.RecipientID]",
            ["DocumentNumber"] = "[Mov.DocumentNumber]", ["Receiver"] = "[Mov.Receiver]",
            ["Reason"] = "[Mov.Reason]", ["CorrectsMovementId"] = "[Mov.id]", ["Notes"] = "[Mov.Notes]"
        });
        var readNew = b.N(K.Read, "قراءة الحركة التصحيحية الجديدة", "[NewId]", "NewRow", x[Movement].Id);
        var ret = b.Ret("[NewRow.MovementNumber]");
        Ob.L(start, read); Ob.L(read, vState); Ob.L(vState, create); Ob.L(create, readNew); Ob.L(readNew, ret);

        NewOp(x, "CopyCorrection", "نسخ كحركة تصحيحية", "CopyAsCorrection",
            "نسخ حركة ملغاة كحركة تصحيحية نشطة جديدة مرتبطة بها (CorrectsMovementId) بنفس البيانات، في معاملة واحدة. سير التصحيح الموثق: ألغِ الحركة القديمة بسببها، ثم انسخها هنا كتصحيحية وعدّل قيمها عند الحاجة. المدخل MovementId معرّف الحركة الملغاة.",
            vars, b.Nodes, idem: "[MovementId]");
    }

    // ================================================================== queries
    private static void Queries(Ctx x)
    {
        var items = x[Items]; var mv = x[Movement]; var stkD = x[StocktakeLines];
        QueryColumn Grp(string alias, string field, string caption) => new() { Alias = alias, Field = field, GroupBy = true, Caption = caption };
        QueryColumn Agg(string alias, string field, QueryAggregate agg, string caption) => new() { Alias = alias, Field = field, Aggregate = agg, Caption = caption };
        QueryColumn Col(string alias, string field, string caption) => new() { Alias = alias, Field = field, Caption = caption };
        QueryJoin LeftJoin() => new() { Alias = "m", TableId = mv.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Movement}.ItemID"].ForeignKeyFieldId!, Kind = JoinKind.Left };
        var active = ConditionNode.Compare("Status", CompareOp.Equals, StatusActive);

        // كشف المخزون: الأعمدة الستة المطلوبة أولًا وبالترتيب — الأول ملصق «الرقم – الاسم» محسوب عند العرض (ItemLabel).
        // يليها عمودا «رقم الصنف» و«الاسم منفصلًا» تقنيًا في الآخر: المنصة لا تتيح لعمود العملية إلا قراءة الأعمدة
        // المختارة المُخرَجة من الاستعلام، فلا بد من إخراج الرقم والاسم كعمودين حتى يُبنى الملصق (انحراف موثق عن «ستة أعمدة حرفيًا»).
        var statement = new QueryDef
        {
            Name = "المخزون الحالي",
            TableId = items.Id,
            Joins = [LeftJoin()],
            Columns =
            [
                new QueryColumn { Caption = "اسم الصنف", Operation = new OperationBinding { OperationId = x.Ops["ItemLabel"].OperationId, Inputs = { ["Code"] = "t.Code", ["Name"] = "t.Name" } } },
                Grp("t", "Category", "نوع الصنف"),
                Grp("t", "Unit", "الوحدة"),
                Agg("m", "InEffect", QueryAggregate.Sum, "إجمالي الوارد"),
                Agg("m", "OutEffect", QueryAggregate.Sum, "إجمالي الصادر"),
                Agg("m", "BalanceEffect", QueryAggregate.Sum, "الكمية المتبقية"),
                Grp("t", "Code", "رقم الصنف"),
                Grp("t", "Name", "الاسم منفصلًا")
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(statement); x.Q[statement.Name] = statement;

        void Alert(string name, string opKey)
        {
            var q = new QueryDef
            {
                Name = name,
                TableId = items.Id,
                FilterOperation = new OperationBinding
                {
                    OperationId = x.Ops[opKey].OperationId,
                    Inputs = { ["Balance"] = "m.BalanceEffect", ["MinStock"] = "t.MinStock" }
                },
                Joins = [LeftJoin()],
                Columns =
                [
                    Grp("t", "Code", "رقم الصنف"),
                    Grp("t", "Name", "اسم الصنف"),
                    Grp("t", "Category", "نوع الصنف"),
                    Grp("t", "Unit", "الوحدة"),
                    Grp("t", "MinStock", "الحد الأدنى"),
                    Agg("m", "BalanceEffect", QueryAggregate.Sum, "الرصيد")
                ],
                Sort = [new QuerySort { Alias = "t", Field = "Code" }],
                Limit = 5000
            };
            x.D.Queries.Add(q); x.Q[name] = q;
        }
        Alert("أصناف منخفضة الرصيد", "IsLow");
        Alert("أصناف ذات رصيد صفري", "IsZero");
        Alert("أصناف ذات رصيد سالب", "IsNegative");

        var ledgerCols = new List<QueryColumn>
        {
            Col("t", "MovementNumber", "رقم الحركة"),
            Col("t", "Type", "نوع الحركة"),
            Col("t", "MovementClass", "التصنيف"),
            Col("t", "MovementDate", "تاريخ الحركة"),
            Col("t", "ItemNameSnapshot", "اسم الصنف"),
            Col("t", "ItemCodeSnapshot", "رقم الصنف"),
            Col("t", "ItemTypeSnapshot", "نوع الصنف"),
            Col("t", "UnitSnapshot", "الوحدة"),
            Col("t", "Quantity", "الكمية"),
            Col("t", "BalanceEffect", "الأثر في الرصيد"),
            Col("t", "SupplierNameSnapshot", "المورد"),
            Col("t", "RecipientNameSnapshot", "الجهة المستلمة"),
            Col("t", "Receiver", "المستلم"),
            Col("t", "DocumentNumber", "رقم السند"),
            Col("t", "Status", "حالة الحركة"),
            Col("t", "Reason", "السبب"),
            Col("t", "Notes", "ملاحظة")
        };
        var ledgerSort = new List<QuerySort>
        {
            new() { Alias = "t", Field = "MovementDate" },
            new() { Alias = "t", Field = "MovementNumber" }
        };
        var ledger = new QueryDef { Name = "سجل الحركات", TableId = mv.Id, Columns = ledgerCols, Sort = ledgerSort, Limit = 5000 };
        x.D.Queries.Add(ledger); x.Q[ledger.Name] = ledger;

        QueryDef Grouped(string name, string type, string groupField, string groupCaption, string sumCaption)
        {
            var q = new QueryDef
            {
                Name = name,
                TableId = mv.Id,
                Columns =
                [
                    Grp("t", groupField, groupCaption),
                    Grp("t", "UnitSnapshot", "الوحدة"),
                    Agg("t", "Quantity", QueryAggregate.Sum, sumCaption),
                    Agg("t", "MovementNumber", QueryAggregate.Count, "عدد الحركات")
                ],
                Filters = new Dictionary<string, ConditionNode>
                {
                    ["t"] = ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, type), active)
                },
                Sort = [new QuerySort { Alias = "t", Field = groupField }],
                Limit = 5000
            };
            x.D.Queries.Add(q); x.Q[name] = q;
            return q;
        }
        Grouped("الوارد حسب المورد", TypeIn, "SupplierNameSnapshot", "المورد", "إجمالي الوارد");
        Grouped("الصادر حسب الجهة المستلمة", TypeOut, "RecipientNameSnapshot", "الجهة المستلمة", "إجمالي الصادر");

        // الأكثر حركة: بالكود (صنفان متشابها الاسم لا يُدمجان)، فرز بالكود لثبات الترتيب
        var topMoved = new QueryDef
        {
            Name = "الأصناف الأكثر حركة",
            TableId = mv.Id,
            Columns =
            [
                Grp("t", "ItemCodeSnapshot", "رقم الصنف"),
                Grp("t", "ItemNameSnapshot", "اسم الصنف"),
                Agg("t", "MovementNumber", QueryAggregate.Count, "عدد الحركات"),
                Agg("t", "InEffect", QueryAggregate.Sum, "إجمالي الوارد"),
                Agg("t", "OutEffect", QueryAggregate.Sum, "إجمالي الصادر")
            ],
            Filters = new Dictionary<string, ConditionNode> { ["t"] = active },
            Sort = [new QuerySort { Alias = "t", Field = "ItemCodeSnapshot" }],
            Limit = 50
        };
        x.D.Queries.Add(topMoved); x.Q[topMoved.Name] = topMoved;

        var cancelled = new QueryDef
        {
            Name = "الحركات الملغاة",
            TableId = mv.Id,
            Columns = ledgerCols,
            Filters = new Dictionary<string, ConditionNode> { ["t"] = ConditionNode.Compare("Status", CompareOp.Equals, StatusCancelled) },
            Sort = ledgerSort,
            Limit = 5000
        };
        x.D.Queries.Add(cancelled); x.Q[cancelled.Name] = cancelled;

        var adjustments = new QueryDef
        {
            Name = "تسويات الجرد",
            TableId = mv.Id,
            Columns = ledgerCols,
            Filters = new Dictionary<string, ConditionNode>
            {
                ["t"] = ConditionNode.Compare("MovementClass", CompareOp.In, "تسوية زيادة|تسوية نقص")
            },
            Sort = ledgerSort,
            Limit = 5000
        };
        x.D.Queries.Add(adjustments); x.Q[adjustments.Name] = adjustments;

        // فروقات الجرد: تفاصيل المحاضر المرتبطة برؤوسها
        var diffs = new QueryDef
        {
            Name = "فروقات الجرد",
            TableId = stkD.Id,
            Joins =
            [
                new QueryJoin { Alias = "s", TableId = x[Stocktakes].Id, FromAlias = "t", RelationFieldId = x.Rel[$"{StocktakeLines}.StocktakeId"].ForeignKeyFieldId!, Kind = JoinKind.Inner }
            ],
            Columns =
            [
                Col("s", "DocNo", "رقم المحضر"), Col("s", "DocDate", "تاريخ الجرد"), Col("s", "State", "حالة المحضر"),
                Col("t", "ItemCode", "رقم الصنف"), Col("t", "ItemName", "اسم الصنف"), Col("t", "ItemType", "نوع الصنف"), Col("t", "Unit", "الوحدة"),
                Col("t", "BookQty", "الدفتري وقت الالتقاط"), Col("t", "ActualQty", "الفعلي المعدود"), Col("t", "DiffQty", "الفرق"),
                Col("t", "Reason", "سبب الفرق")
            ],
            Filters = new Dictionary<string, ConditionNode> { ["t"] = ConditionNode.Compare("ActualQty", CompareOp.IsNotEmpty, "") },
            Sort =
            [
                new QuerySort { Alias = "s", Field = "DocNo" },
                new QuerySort { Alias = "t", Field = "ItemCode" }
            ],
            Limit = 5000
        };
        x.D.Queries.Add(diffs); x.Q[diffs.Name] = diffs;
    }

    // ================================================================== reports
    private static void Reports(Ctx x)
    {
        void R(string name, string title, string table, string columns, ConditionNode? filter = null, string? sort = null, string? group = null, bool landscape = false, string? subtitle = null, string[]? signatures = null, string? header = null, string? footer = null)
        {
            var t = x[table];
            var r = new ReportDef
            {
                Name = name, Title = title, Subtitle = subtitle, TableId = t.Id, Filter = filter, GroupBy = group, Landscape = landscape,
                Signatures = signatures is null ? new List<string> { "أمين المخزن", "المراجع", "المعتمد" } : [.. signatures], RightToLeft = true,
                ShowGrandTotals = false, // لا تُجمع كميات وحدات مختلفة في إجمالي عام مضلل
                HeaderText = header, FooterText = footer
            };
            foreach (var c in columns.Split(','))
            {
                var path = c.Trim();
                r.Columns.Add(new ReportColumn { Path = path, Header = t.Field(path)?.DisplayName ?? path });
            }
            if (sort is not null) foreach (var p in sort.Split(',')) r.Sort.Add(new SortSpec { Path = p.TrimStart('-'), Descending = p.StartsWith('-') });
            x.D.Reports.Add(r);
        }
        ConditionNode Active() => ConditionNode.Compare("Status", CompareOp.Equals, StatusActive);

        R("RptCurrentStock", "المخزون الحالي", Movement, "ItemCodeSnapshot,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,InEffect,OutEffect,BalanceEffect",
            sort: "ItemCodeSnapshot", group: "ItemID", landscape: true,
            subtitle: "الكمية المتبقية = إجمالي الوارد − إجمالي الصادر من الحركات النشطة فقط؛ الوارد يشمل الافتتاحي وتسويات الزيادة والصادر يشمل تسويات النقص. لا إجمالي عام عبر وحدات مختلفة.");

        R("RptInbound", "الوارد", Movement, "MovementNumber,MovementDate,MovementClass,ItemCodeSnapshot,ItemNameSnapshot,UnitSnapshot,Quantity,SupplierNameSnapshot,DocumentNumber,Receiver,Notes",
            ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), Active()), "MovementDate", landscape: true);

        R("RptOutbound", "الصادر", Movement, "MovementNumber,MovementDate,MovementClass,ItemCodeSnapshot,ItemNameSnapshot,UnitSnapshot,Quantity,RecipientNameSnapshot,DocumentNumber,Receiver,Notes",
            ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), Active()), "MovementDate", landscape: true);

        R("RptLedger", "سجل الحركات", Movement, "MovementNumber,Type,MovementClass,Status,MovementDate,ItemCodeSnapshot,ItemNameSnapshot,UnitSnapshot,Quantity,BalanceEffect,SupplierNameSnapshot,RecipientNameSnapshot,DocumentNumber,Receiver,CancelReason,CorrectsMovementId,Notes",
            sort: "MovementDate,MovementNumber", landscape: true,
            subtitle: "كل الحركات بما فيها الملغاة (تظهر بحالتها ولا تدخل في الأرصدة) والتصحيحية المرتبطة بأصولها.");

        R("RptItemMovements", "حركة صنف محدد", Movement, "MovementDate,MovementNumber,Type,MovementClass,Status,Quantity,BalanceEffect,DocumentNumber,SupplierNameSnapshot,RecipientNameSnapshot",
            sort: "ItemID,MovementDate", group: "ItemID", landscape: true);

        R("RptPeriod", "الوارد والصادر خلال فترة", Movement, "MovementDate,Type,MovementClass,ItemCodeSnapshot,ItemNameSnapshot,Quantity,BalanceEffect,Status",
            sort: "MovementDate", group: "Type", landscape: true,
            subtitle: "صفِّ «تاريخ الحركة» ضمن الفترة المطلوب (من/إلى) عند تشغيل التقرير؛ الملغاة تظهر بحالتها ولا تدخل في الأرصدة.");

        R("RptBySupplier", "الوارد حسب المورد", Movement, "MovementDate,MovementNumber,ItemCodeSnapshot,ItemNameSnapshot,UnitSnapshot,Quantity,DocumentNumber,SupplierNameSnapshot",
            ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), Active()), "SupplierNameSnapshot,MovementDate", group: "SupplierID", landscape: true);

        R("RptByRecipient", "الصادر حسب الجهة المستلمة", Movement, "MovementDate,MovementNumber,ItemCodeSnapshot,ItemNameSnapshot,UnitSnapshot,Quantity,DocumentNumber,RecipientNameSnapshot",
            ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), Active()), "RecipientNameSnapshot,MovementDate", group: "RecipientID", landscape: true);

        R("RptCancelled", "الحركات الملغاة", Movement, "MovementNumber,Type,MovementDate,ItemCodeSnapshot,ItemNameSnapshot,UnitSnapshot,Quantity,DocumentNumber,CancelReason",
            ConditionNode.Compare("Status", CompareOp.Equals, StatusCancelled), "MovementDate", landscape: true,
            subtitle: "الحركات الملغاة بأسبابها — مستبعدة من كل الأرصدة والإجماليات وباقية في السجل التاريخي.");

        R("RptStocktakeDiffs", "فروقات الجرد والتسويات", StocktakeLines, "ItemCode,ItemName,ItemType,Unit,BookQty,ActualQty,DiffQty,Reason",
            ConditionNode.Compare("ActualQty", CompareOp.IsNotEmpty, ""), "ItemCode", landscape: true,
            subtitle: "الفرق = الفعلي − الدفتري وقت الالتقاط للأسطر المُدخلة فعليًا فقط (الفارغ لم يُجرد)؛ التسويات المنفذة تظهر في «تسويات الجرد» بسجل الحركات.");

        // سند صرف مخزني مرتبط بحركة الصادر المحفوظة: صيغة عرض رسمية لا تنشئ أي حركة إضافية
        R("RptIssueVoucher", "سند صرف مخزني", Movement,
            "MovementNumber,MovementDate,DocumentNumber,ItemCodeSnapshot,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,Quantity,RecipientNameSnapshot,Receiver,Notes",
            ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), Active()),
            "MovementNumber", group: "MovementNumber", landscape: false,
            subtitle: "سند صرف — كل مجموعة بحركة صرفها وبياناتها المختومة وقت التسجيل؛ إعادة الطباعة لا تغيّر المخزون.",
            signatures: ["إعداد", "أمين المخزن", "المستلم", "اعتماد المسؤول"],
            header: "مخزن نيو — سند صرف مخزني",
            footer: "نشهد بصحة صرف المواد الموضحة أعلاه إلى الجهة المستلمة، وأن الكميات مطابقة للمستندات.");

        R("RptIssueVoucherCancelled", "سند صرف مخزني — ملغى", Movement,
            "MovementNumber,MovementDate,DocumentNumber,ItemCodeSnapshot,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,Quantity,RecipientNameSnapshot,Receiver,CancelReason",
            ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), ConditionNode.Compare("Status", CompareOp.Equals, StatusCancelled)),
            "MovementNumber", group: "MovementNumber", landscape: false,
            subtitle: "ملغى — هذه الحركة ملغاة ولا يُعتمد بها؛ مُستبعدة من الرصيد وباقية في السجل بحالتها وسبب إلغائها.",
            signatures: ["إعداد", "أمين المخزن", "المستلم", "اعتماد المسؤول"],
            header: "مخزن نيو — سند صرف مخزني (ملغى)",
            footer: "نشهد بصحة صرف المواد الموضحة أعلاه إلى الجهة المستلمة، وأن الكميات مطابقة للمستندات.");
    }

    // ================================================================== rules
    private static void Rules(Ctx x)
    {
        var mv = x[Movement];

        x.D.Rules.Add(new RuleDef
        {
            Name = "حساب الكميات المؤثرة", Description = "BeforeSave: الكمية من حقل النوع (واردة/صادرة)، والمؤثرة والأثر وإجماليا الوارد والصادر صفرٌ للحركة الملغاة، وإلا حسب النوع (الوارد يشمل الافتتاحي وتسوية الزيادة).",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch
            {
                Condition = null,
                Effects =
                [
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "Quantity").Id, Value = "=IF(Type=\"صادر\",COALESCE(QuantityOut,0),COALESCE(QuantityIn,0))" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "EffectiveQuantity").Id, Value = "=IF(Status=\"ملغاة\",0,Quantity)" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "BalanceEffect").Id, Value = "=IF(Status=\"ملغاة\",0,IF(Type=\"صادر\",-Quantity,Quantity))" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "InEffect").Id, Value = "=IF(AND(Status<>\"ملغاة\",Type=\"وارد\"),Quantity,0)" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "OutEffect").Id, Value = "=IF(AND(Status<>\"ملغاة\",Type=\"صادر\"),Quantity,0)" }
                ]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "البيانات الأساسية والكمية حسب النوع", Description = "BeforeSave: النوع والصنف والتاريخ مطلوبة؛ وكمية النوع المختار موجبة (الواردة للوارد والصادرة للصادر).",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 2,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("ISEMPTY(Type) OR ISEMPTY(ItemID) OR ISEMPTY(MovementDate)"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الحركة ناقصة: نوع الحركة والصنف وتاريخ الحركة كلها مطلوبة." }]
            },
            new RuleBranch
            {
                Condition = ConditionNode.Expr("Type=\"وارد\" AND (ISEMPTY(QuantityIn) OR QuantityIn<=0)"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الكمية الواردة يجب أن تكون أكبر من صفر." }]
            },
            new RuleBranch
            {
                Condition = ConditionNode.Expr("Type=\"صادر\" AND (ISEMPTY(QuantityOut) OR QuantityOut<=0)"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الكمية الصادرة يجب أن تكون أكبر من صفر." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "الطرف الإلزامي حسب النوع والتصنيف", Description = "BeforeSave: الوارد العادي يحتاج موردًا والصادر العادي يحتاج جهة مستلمة؛ الافتتاحي والتسويات بلا طرف إلزامي.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 3,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("Type=\"وارد\" AND COALESCE(MovementClass,\"عادية\")=\"عادية\" AND ISEMPTY(SupplierID)"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الوارد العادي يحتاج موردًا من سجل الموردين." }]
            },
            new RuleBranch
            {
                Condition = ConditionNode.Expr("Type=\"صادر\" AND COALESCE(MovementClass,\"عادية\")=\"عادية\" AND ISEMPTY(RecipientID)"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الصادر العادي يحتاج جهة مستلمة من سجل الجهات." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "اتساق تصنيف الحركة", Description = "BeforeSave: الافتتاحي وتسوية الزيادة واردٌ فقط، وتسوية النقص صادرٌ فقط، والتسوية تحتاج سببًا.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 4,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("(MovementClass=\"رصيد افتتاحي\" OR MovementClass=\"تسوية زيادة\") AND Type<>\"وارد\""),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الرصيد الافتتاحي وتسوية الزيادة تُسجّلان دائمًا كوارد." }]
            },
            new RuleBranch
            {
                Condition = ConditionNode.Expr("MovementClass=\"تسوية نقص\" AND Type<>\"صادر\""),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "تسوية النقص تُسجّل دائمًا كصادر." }]
            },
            new RuleBranch
            {
                Condition = ConditionNode.Expr("(MovementClass=\"تسوية زيادة\" OR MovementClass=\"تسوية نقص\") AND ISEMPTY(Reason)"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "التسوية تحتاج سببًا واضحًا في حقل «السبب»." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "سبب الإلغاء إلزامي", Description = "BeforeSave: لا حالة «ملغاة» بلا سبب إلغاء.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 5,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("Status=\"ملغاة\" AND ISEMPTY(CancelReason)"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "إلغاء الحركة يحتاج سببًا واضحًا في حقل «سبب الإلغاء»." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "الصنف النشط فقط للحركات الجديدة", Description = "BeforeSave: لا تُسجَّل حركة نشطة جديدة على صنف معطّل (يُسمح بإلغاء حركة قديمة لصنف عُطّل لاحقًا).",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 6,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("ISNOTEMPTY(ItemID) AND Status<>\"ملغاة\" AND NOT(BOOLEAN(LOOKUP(\"ItemID\",\"IsActive\")))"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "هذا الصنف معطّل ولا يمكن تسجيل حركات جديدة عليه. فعّل الصنف أولًا من بطاقته أو اختر صنفًا نشطًا." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "ختم لقطات الصنف والأطراف", Description = "BeforeSave: تُختم لقطات رقم/اسم/نوع/وحدة الصنف واسمي المورد والجهة من سجلاتهم الحالية فتبقى السجلات والطباعة صحيحة تاريخيًا.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 7,
            Branches = [new RuleBranch
            {
                Condition = null,
                Effects =
                [
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "ItemCodeSnapshot").Id, Value = "=LOOKUP(\"ItemID\",\"Code\")" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "ItemNameSnapshot").Id, Value = "=LOOKUP(\"ItemID\",\"Name\")" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "ItemTypeSnapshot").Id, Value = "=LOOKUP(\"ItemID\",\"Category\")" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "UnitSnapshot").Id, Value = "=LOOKUP(\"ItemID\",\"Unit\")" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "SupplierNameSnapshot").Id, Value = "=LOOKUP(\"SupplierID\",\"Name\")" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "RecipientNameSnapshot").Id, Value = "=LOOKUP(\"RecipientID\",\"Name\")" }
                ]
            }]
        });

        // بطاقة موحدة تتكيف مع النوع: إظهار/إخفاء حقلَي الطرف وحقلَي الكمية (الكمية الواردة/الصادرة)
        x.D.Rules.Add(new RuleDef
        {
            Name = "حقول الطرف والكمية حسب نوع الحركة", Description = "FormLoad/FieldChange: الوارد يُظهر «المورد» و«الكمية الواردة» ويخفي «الجهة المستلمة» و«الكمية الصادرة»، والصادر العكس — دون إعادة تحميل البطاقة.",
            TableId = mv.Id, Triggers = [RuleTrigger.FormLoad, RuleTrigger.FieldChange], Priority = 8,
            Branches =
            [
                new RuleBranch
                {
                    Condition = ConditionNode.Compare("Type", CompareOp.Equals, TypeOut),
                    Effects =
                    [
                        new RuleEffect { Type = RuleEffectType.Hide, Target = x.F(Movement, "SupplierID").Id },
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "RecipientID").Id },
                        new RuleEffect { Type = RuleEffectType.Hide, Target = x.F(Movement, "QuantityIn").Id },
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "QuantityOut").Id }
                    ]
                },
                new RuleBranch
                {
                    Condition = ConditionNode.Compare("Type", CompareOp.Equals, TypeIn),
                    Effects =
                    [
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "SupplierID").Id },
                        new RuleEffect { Type = RuleEffectType.Hide, Target = x.F(Movement, "RecipientID").Id },
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "QuantityIn").Id },
                        new RuleEffect { Type = RuleEffectType.Hide, Target = x.F(Movement, "QuantityOut").Id }
                    ]
                },
                new RuleBranch
                {
                    Condition = null,
                    Effects =
                    [
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "SupplierID").Id },
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "RecipientID").Id },
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "QuantityIn").Id },
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "QuantityOut").Id }
                    ]
                }
            ]
        });

        // عند تبديل النوع تُمسح بيانات الطرف والكمية غير المناسبة فلا تُحفظ حركة متناقضة
        x.D.Rules.Add(new RuleDef
        {
            Name = "تنقية حقول النوع الآخر عند التبديل", Description = "FieldChange + BeforeSave: التبديل إلى صادر يمسح «المورد» و«الكمية الواردة»، والتبديل إلى وارد يمسح «الجهة المستلمة» و«الكمية الصادرة» — حيًا في البطاقة وعند الحفظ معًا.",
            TableId = mv.Id, Triggers = [RuleTrigger.FieldChange, RuleTrigger.BeforeSave], Priority = 9,
            Branches =
            [
                new RuleBranch
                {
                    Condition = ConditionNode.Compare("Type", CompareOp.Equals, TypeOut),
                    Effects =
                    [
                        new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "SupplierID").Id, Value = "" },
                        new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "QuantityIn").Id, Value = "" }
                    ]
                },
                new RuleBranch
                {
                    Condition = ConditionNode.Compare("Type", CompareOp.Equals, TypeIn),
                    Effects =
                    [
                        new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "RecipientID").Id, Value = "" },
                        new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "QuantityOut").Id, Value = "" }
                    ]
                }
            ]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "ختم تاريخ آخر تعديل (حركة)", Description = "BeforeSave: يُختم «تاريخ آخر تعديل» عند كل حفظ للحركة.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 10,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "UpdatedAt").Id, Value = "=NOW()" }] }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "ختم آخر تعديل للصنف", Description = "BeforeSave: ختم «آخر تعديل» للصنف عند كل حفظ. (ملصق «الرقم – الاسم» يُحسب عند العرض في كشف المخزون بعملية إسقاط ItemLabel لأن الكود التلقائي يُختم بعد القواعد).",
            TableId = x[Items].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch
            {
                Condition = null,
                Effects =
                [
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Items, "UpdatedAt").Id, Value = "=NOW()" }
                ]
            }]
        });

        var stkLines = x[StocktakeLines];
        x.D.Rules.Add(new RuleDef
        {
            Name = "حساب فرق الجرد ومنع الفعلي السالب", Description = "BeforeSave: الفرق = الفعلي − الدفتري عند إدخال الفعلي (وفارغ/صفر قبله)؛ والكمية الفعلية لا تكون سالبة.",
            TableId = stkLines.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("ISNOTEMPTY(ActualQty) AND ActualQty<0"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الكمية الفعلية لا يمكن أن تكون سالبة." }]
            },
            new RuleBranch
            {
                Condition = null,
                Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(StocktakeLines, "DiffQty").Id, Value = "=IF(ISNOTEMPTY(ActualQty),ActualQty-BookQty,0)" }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "ختم لقطات الصنف على سطر الجرد", Description = "BeforeSave: تُختم لقطات رقم/اسم/نوع/وحدة الصنف من بطاقته عند الحفظ.",
            TableId = stkLines.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 2,
            Branches = [new RuleBranch
            {
                Condition = null,
                Effects =
                [
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(StocktakeLines, "ItemCode").Id, Value = "=LOOKUP(\"ItemID\",\"Code\")" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(StocktakeLines, "ItemName").Id, Value = "=LOOKUP(\"ItemID\",\"Name\")" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(StocktakeLines, "ItemType").Id, Value = "=LOOKUP(\"ItemID\",\"Category\")" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(StocktakeLines, "Unit").Id, Value = "=LOOKUP(\"ItemID\",\"Unit\")" }
                ]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "ختم آخر تعديل (محضر)", Description = "BeforeSave: يُختم «تاريخ آخر تعديل» عند كل حفظ للمحضر.",
            TableId = x[Stocktakes].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Stocktakes, "UpdatedAt").Id, Value = "=NOW()" }] }]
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
    // شريط إدخال بيانات شبكة: شريط الشبكة المضغوط (compact) لا يعرض الإضافة/الفتح/الحذف/البحث بنفسه —
    // الشاشة تزوّدها (نمط منصّة GenerateListScreen). بلا هذه الأزرار والخانات لا وسيلة إدخال من الواجهة.
    private static void EntryBar(ScreenDef s, TableDef t, FormDef form, string grid, double x, double y, string addText, string prefix,
        string? presetField = null, string? presetValue = null, double addW = 170)
    {
        var bx = x;
        void AddBtn(string name, string text, double w, params ActionStep[] steps)
        {
            s.Components.Add(Btn(name, bx, y, w, text, steps));
            bx += w + 8;
        }
        var addParams = new List<(string K, string V)> { ("TableId", t.Id), ("FormId", form.Id) };
        if (presetField is not null)
            addParams.Add(("Values", Json.Serialize(new Dictionary<string, string> { [presetField] = presetValue ?? "" }, false)));
        AddBtn("btnAdd" + prefix, "➕ " + addText, addW,
            A(ActionType.Add, addParams.ToArray()), A(ActionType.Refresh, ("Target", grid)));
        AddBtn("btnOpen" + prefix, "✎ فتح", 120,
            A(ActionType.OpenRecord, ("TableId", t.Id), ("FormId", form.Id)), A(ActionType.Refresh, ("Target", grid)));
        AddBtn("btnDel" + prefix, "🗑 حذف", 110,
            A(ActionType.Delete, ("TableId", t.Id)), A(ActionType.Refresh, ("Target", grid)));
    }

    private static ComponentDef SearchBox(string name, string grid, double x, double y, double w, string placeholder)
    {
        var b = C(ComponentType.SearchBox, name, x, y, w, 36);
        b.Props[PropKeys.TargetComponent] = grid;
        b.Props[PropKeys.Placeholder] = placeholder;
        return b;
    }

    private static ComponentDef SectionLabel(string name, double x, double y, double w, string text)
    {
        var l = C(ComponentType.Label, name, x, y, w, 30, text);
        l.Props[PropKeys.FontSize] = "15"; l.Props[PropKeys.FontWeight] = "Bold";
        return l;
    }

    private static ComponentDef Title(string text)
    {
        var l = C(ComponentType.Label, "lblTitle", 20, 12, 1160, 40, text);
        l.Props[PropKeys.FontSize] = "22"; l.Props[PropKeys.FontWeight] = "Bold";
        return l;
    }
    private static ComponentDef Hint(string name, double y, string text)
    {
        var l = C(ComponentType.Label, name, 20, y, 1160, 48, text);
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
    private static Dictionary<string, ScreenDef> Screens(Ctx x, FormSet forms)
    {
        var sc = new Dictionary<string, ScreenDef>();
        sc["dashboard"] = DashboardScreen(x, forms);
        sc["items"] = ItemsScreen(x, forms);
        sc["movements"] = MovementsScreen(x, forms);
        sc["stock"] = StockScreen(x, forms);
        sc["ledger"] = LedgerScreen(x, forms);
        sc["reports"] = ReportsScreen(x);
        sc["settings"] = SettingsScreen(x, forms.ByTable[Settings]);
        return sc;
    }

    private static ScreenDef DashboardScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "DashboardScreen", "الرئيسية", "📊");
        s.Components.Add(Title("لوحة مخزن نيو — مؤشرات حقيقية من الحركات"));
        double kx = 20;
        s.Components.Add(Kpi("kpiItems", kx, 60, "إجمالي الأصناف", x[Items], AggregateKind.Count, null, null, "📦")); kx += 292;
        s.Components.Add(Kpi("kpiActive", kx, 60, "الأصناف النشطة", x[Items], AggregateKind.Count, null,
            ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "✅")); kx += 292;
        s.Components.Add(Kpi("kpiIn", kx, 60, "حركات الوارد", x[Movement], AggregateKind.Count, null,
            ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), "📥")); kx += 292;
        s.Components.Add(Kpi("kpiOut", kx, 60, "حركات الصادر", x[Movement], AggregateKind.Count, null,
            ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), "📤"));
        // إدخال سريع من اللوحة: بطاقات إجراءات تفتح بطاقة الحركة/الصنف مباشرة (النوع مهيأ للوارد/الصادر)
        s.Components.Add(Btn("btnQuickIn", 20, 184, 280, "📥 حركة وارد جديدة",
            A(ActionType.Add, ("TableId", x[Movement].Id), ("FormId", forms.Movement.Id),
                ("Values", Json.Serialize(new Dictionary<string, string> { ["Type"] = TypeIn }, false)))));
        s.Components.Add(Btn("btnQuickOut", 308, 184, 280, "📤 حركة صادر جديدة",
            A(ActionType.Add, ("TableId", x[Movement].Id), ("FormId", forms.Movement.Id),
                ("Values", Json.Serialize(new Dictionary<string, string> { ["Type"] = TypeOut }, false)))));
        s.Components.Add(Btn("btnQuickItem", 596, 184, 280, "📦 صنف جديد",
            A(ActionType.Add, ("TableId", x[Items].Id), ("FormId", forms.Item.Id))));
        s.Components.Add(Btn("btnQuickParty", 884, 184, 296, "🏢 الموردون والجهات",
            A(ActionType.OpenScreen, ("ScreenId", "__items"))));
        s.Components.Add(QueryGrid("gridLow", "أصناف منخفضة الرصيد", x.Q["أصناف منخفضة الرصيد"], 20, 234, 570, 180));
        s.Components.Add(QueryGrid("gridNeg", "أصناف ذات رصيد سالب", x.Q["أصناف ذات رصيد سالب"], 610, 234, 570, 180));
        s.Components.Add(QueryGrid("gridRecent", "أحدث الحركات", x.Q["سجل الحركات"], 20, 428, 570, 180));
        s.Components.Add(QueryGrid("gridTop", "الأصناف الأكثر حركة", x.Q["الأصناف الأكثر حركة"], 610, 428, 570, 180));
        double bx = 20; const double by = 624;
        void Nav(string name, string text, string key, double w = 186)
        {
            s.Components.Add(Btn(name, bx, by, w, text, A(ActionType.OpenScreen, ("ScreenId", "__" + key))));
            bx += w + 8;
        }
        Nav("btnGoItems", "📦 إدارة الأصناف", "items");
        Nav("btnGoMoves", "↔ إدارة الحركات", "movements");
        Nav("btnGoStock", "∑ المخزون الحالي", "stock");
        Nav("btnGoLedger", "📜 السجل والجرد", "ledger");
        Nav("btnGoReports", "📊 التقارير والبحث", "reports");
        Nav("btnGoSettings", "🛠 الإعدادات", "settings");
        s.Height = 706;
        Z(s);
        return s;
    }

    private static ScreenDef ItemsScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "ItemsScreen", "إدارة الأصناف", "📦");
        s.Components.Add(Title("إدارة الأصناف — ميّز المتشابهات برقم الصنف دائمًا"));
        EntryBar(s, x[Items], forms.Item, "gridItems", 20, 58, "صنف جديد", "Item");
        s.Components.Add(SearchBox("txtSearchItem", "gridItems", 660, 58, 520, "🔍 ابحث برقم الصنف أو الاسم أو النوع أو الوحدة أو الباركود..."));
        s.Components.Add(Grid("gridItems", x[Items], forms.Item, 20, 104, 1160, 240,
            columns: "Code,Name,Category,Unit,Barcode,MinStock,StoragePlace,IsActive"));
        s.Components.Add(Hint("lblSimilar", 352,
            "تنبيه الأسماء المتشابهة: يجوز تكرار الاسم مع اختلاف النوع أو الوحدة أو المواصفات — كل صنف مميز برقمه الفريد (ITM-####) ومعرّفه الداخلي، ولا تُدمج أرصدة المتشابهات أبدًا. التطابق الكامل (الاسم+النوع+الوحدة) ممنوع آليًا. للإدخال والتحرير: أزرار «صنف جديد / فتح / حذف» أعلى كل شبكة (أو النقر المزدوج على الصف لفتح بطاقته). بطاقة الصنف تحمل سجل حركاته كاملًا."));
        s.Components.Add(SectionLabel("lblSup", 20, 408, 570, "الموردون"));
        EntryBar(s, x[Suppliers], forms.ByTable[Suppliers], "gridSup", 20, 440, "مورد جديد", "Sup", addW: 150);
        s.Components.Add(SearchBox("txtSearchSup", "gridSup", 424, 440, 146, "🔍 بحث في الموردين..."));
        s.Components.Add(SectionLabel("lblEnt", 610, 408, 570, "الجهات المستلمة"));
        EntryBar(s, x[Entities], forms.ByTable[Entities], "gridEnt", 610, 440, "جهة جديدة", "Ent", addW: 150);
        s.Components.Add(SearchBox("txtSearchEnt", "gridEnt", 1014, 440, 146, "🔍 بحث في الجهات..."));
        s.Components.Add(Grid("gridSup", x[Suppliers], forms.ByTable[Suppliers], 20, 484, 570, 170,
            columns: "Code,Name,Phone,ContactPerson,IsActive"));
        s.Components.Add(Grid("gridEnt", x[Entities], forms.ByTable[Entities], 610, 484, 570, 170,
            columns: "Code,Name,EntityType,ContactPerson,Phone,IsActive"));
        s.Height = 690;
        Z(s);
        return s;
    }

    private static ScreenDef MovementsScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "MovementsScreen", "إدارة حركات المخزون", "↔");
        s.Components.Add(Title("إدارة حركات المخزون — بطاقة موحدة للوارد والصادر"));
        // إدخال مباشر: «وارد جديد/صادر جديد» يفتحان البطاقة الموحدة بالنوع مهيأً لإدخال فوري
        s.Components.Add(Btn("btnAddIn", 20, 58, 170, "📥 وارد جديد",
            A(ActionType.Add, ("TableId", x[Movement].Id), ("FormId", forms.Movement.Id),
                ("Values", Json.Serialize(new Dictionary<string, string> { ["Type"] = TypeIn }, false))),
            A(ActionType.Refresh, ("Target", "gridMoves"))));
        s.Components.Add(Btn("btnAddOut", 198, 58, 170, "📤 صادر جديد",
            A(ActionType.Add, ("TableId", x[Movement].Id), ("FormId", forms.Movement.Id),
                ("Values", Json.Serialize(new Dictionary<string, string> { ["Type"] = TypeOut }, false))),
            A(ActionType.Refresh, ("Target", "gridMoves"))));
        s.Components.Add(Btn("btnOpenMove", 376, 58, 130, "✎ فتح الحركة",
            A(ActionType.OpenRecord, ("TableId", x[Movement].Id), ("FormId", forms.Movement.Id)),
            A(ActionType.Refresh, ("Target", "gridMoves"))));
        s.Components.Add(Btn("btnDelMove", 514, 58, 130, "🗑 حذف الحركة",
            A(ActionType.Delete, ("TableId", x[Movement].Id)), A(ActionType.Refresh, ("Target", "gridMoves"))));
        s.Components.Add(Btn("btnCorrect", 652, 58, 290, "♻ نسخ الحركة المحددة كتصحيحية",
            A(ActionType.RunComplexOperation, ("OperationId", x.Ops["CopyCorrection"].OperationId),
                ("Args", "MovementId=$recordId"), ("Refresh", "true"), ("ShowResult", "true"))));
        s.Components.Add(Btn("btnPrintVoucher", 950, 58, 230, "🖨 طباعة سندات الصرف",
            A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == "RptIssueVoucher").Id))));
        s.Components.Add(SearchBox("txtSearchMoves", "gridMoves", 20, 102, 520, "🔍 ابحث برقم الحركة أو السند أو الصنف أو الطرف..."));
        s.Components.Add(Hint("lblMoves", 146,
            "بطاقة واحدة تتكيف مع النوع: الوارد يُظهر المورد و«الكمية الواردة»، والصادر يُظهر الجهة المستلمة و«الكمية الصادرة». التصحيح الموثق للحركات المؤثرة: غيّر الحالة إلى «ملغاة» مع «سبب الإلغاء» واحفظ، ثم حدّدها واضغط «نسخ الحركة المحددة كتصحيحية» فتُنشأ حركة نشطة جديدة مرتبطة بالأصلية — لا تُحذف حركة أبدًا. رصيد البداية: حركة وارد بتصنيف «رصيد افتتاحي» من هذه البطاقة."));
        s.Components.Add(Grid("gridMoves", x[Movement], forms.Movement, 20, 198, 1160, 290,
            columns: "MovementNumber,Type,MovementClass,Status,MovementDate,ItemCodeSnapshot,ItemNameSnapshot,UnitSnapshot,Quantity,DocumentNumber"));
        s.Height = 520;
        Z(s);
        return s;
    }

    private static ScreenDef StockScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "StockScreen", "المخزون الحالي", "∑");
        s.Components.Add(Title("المخزون الحالي — الكمية المتبقية = إجمالي الوارد − إجمالي الصادر"));
        s.Components.Add(QueryGrid("gridStock", "المخزون الحالي", x.Q["المخزون الحالي"], 20, 60, 1160, 320));
        s.Components.Add(Hint("lblStock", 392,
            "الأعمدة المطلوبة بالترتيب: اسم الصنف (مقترنًا برقمه الفريد لتمييز المتشابهات)، نوع الصنف، الوحدة، إجمالي الوارد (يشمل الافتتاحي وتسويات الزيادة)، إجمالي الصادر (يشمل تسويات النقص)، الكمية المتبقية. يليها في آخر الكشف عمودا «رقم الصنف» و«الاسم منفصلًا» لسبب تقني موثق: ملصق العمود الأول يُحسب عند العرض ولا يقرأ إلا أعمدة مختارة في الاستعلام نفسه. تُحتسب النسخ النشطة فقط؛ الملغاة مستبعدة وباقية في السجل. الأصناف بلا حركات تظهر برصيد صفر. الرصيد لا يُعدَّل يدويًا أبدًا."));
        s.Components.Add(QueryGrid("gridLow", "أصناف منخفضة الرصيد", x.Q["أصناف منخفضة الرصيد"], 20, 452, 570, 180));
        s.Components.Add(QueryGrid("gridZero", "أصناف ذات رصيد صفري", x.Q["أصناف ذات رصيد صفري"], 610, 452, 570, 180));
        s.Height = 660;
        Z(s);
        return s;
    }

    private static ScreenDef LedgerScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "LedgerScreen", "سجل الحركات والجرد", "📜");
        s.Components.Add(Title("سجل الحركات والجرد"));

        double bx = 20; const double by = 58;
        void ActBtn(string name, string text, double w, params ActionStep[] steps)
        {
            s.Components.Add(Btn(name, bx, by, w, text, steps));
            bx += w + 8;
        }
        ActBtn("btnCapture", "📷 التقاط الدفتري للمحضر المحدد", 280,
            A(ActionType.RunComplexOperation, ("OperationId", x.Ops["Capture"].OperationId),
                ("Args", "StocktakeId=$recordId"), ("Refresh", "true"), ("ShowResult", "true")));
        ActBtn("btnAdopt", "✅ اعتماد تسوية المحضر المحدد", 280,
            A(ActionType.RunComplexOperation, ("OperationId", x.Ops["Adopt"].OperationId),
                ("Args", "StocktakeId=$recordId"), ("Refresh", "true"), ("ShowResult", "true")));
        s.Components.Add(Hint("lblLedger", 104,
            "دفتر الحركات للمراجعة والبحث (بالرقم أو السند أو الصنف أو الطرف). الجرد: أنشئ محضرًا بزر «محضر جرد جديد» أسفل، حدّده واضغط «التقاط الدفتري»، حرّر «الكمية الفعلية» في تفاصيل المحضر داخل بطاقته (الفارغ = لم يُجرد) مع سبب كل فرق، ثم «اعتماد تسوية المحضر المحدد» — أي حركة للصنف بعد الالتقاط توقف الاعتماد حتى إعادة المراجعة."));
        s.Components.Add(QueryGrid("gridLedger", "سجل الحركات", x.Q["سجل الحركات"], 20, 160, 1160, 230));
        s.Components.Add(SectionLabel("lblStk", 20, 402, 570, "محاضر الجرد"));
        EntryBar(s, x[Stocktakes], forms.Stocktake, "gridStk", 20, 434, "محضر جرد جديد", "Stk", addW: 190);
        s.Components.Add(SearchBox("txtSearchStk", "gridStk", 20, 478, 570, "🔍 ابحث في محاضر الجرد..."));
        s.Components.Add(SectionLabel("lblDiffs", 610, 402, 570, "فروقات الجرد (بعد الالتقاط)"));
        s.Components.Add(Grid("gridStk", x[Stocktakes], forms.Stocktake, 20, 522, 570, 170,
            columns: "DocNo,DocDate,State,CountedBy,CapturedAt,ApprovedAt"));
        s.Components.Add(QueryGrid("gridDiffs", "فروقات الجرد", x.Q["فروقات الجرد"], 610, 522, 570, 170));
        s.Height = 730;
        Z(s);
        return s;
    }

    private static ScreenDef ReportsScreen(Ctx x)
    {
        var s = Screen(x, "ReportsScreen", "التقارير والبحث", "📊");
        s.Components.Add(Title("التقارير والبحث — من بيانات حقيقية، بفصل الوحدات ووضوح الملغاة"));
        s.Components.Add(QueryGrid("gridLedger", "سجل الحركات (بحث برقم الحركة/السند/الصنف/المورد/الجهة)", x.Q["سجل الحركات"], 20, 60, 1160, 220));
        s.Components.Add(QueryGrid("gridInSup", "الوارد حسب المورد", x.Q["الوارد حسب المورد"], 20, 294, 570, 175));
        s.Components.Add(QueryGrid("gridOutEnt", "الصادر حسب الجهة المستلمة", x.Q["الصادر حسب الجهة المستلمة"], 610, 294, 570, 175));
        s.Components.Add(QueryGrid("gridAdj", "تسويات الجرد", x.Q["تسويات الجرد"], 20, 483, 570, 175));
        s.Components.Add(QueryGrid("gridCancelled", "الحركات الملغاة", x.Q["الحركات الملغاة"], 610, 483, 570, 175));
        double bx = 20; const double by = 672;
        void Prn(string name, string text, string report, double w)
        {
            s.Components.Add(Btn(name, bx, by, w, text, A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == report).Id))));
            bx += w + 8;
        }
        Prn("btnPrnVoucher", "🖨 سند الصرف", "RptIssueVoucher", 190);
        Prn("btnPrnVoucherX", "🖨 سند صرف ملغى", "RptIssueVoucherCancelled", 210);
        Prn("btnPrnStock", "🖨 المخزون الحالي", "RptCurrentStock", 200);
        Prn("btnPrnLedger", "🖨 سجل الحركات", "RptLedger", 200);
        Prn("btnPrnAdj", "🖨 فروقات الجرد", "RptStocktakeDiffs", 190);
        s.Height = 730;
        Z(s);
        return s;
    }

    private static ScreenDef SettingsScreen(Ctx x, FormDef form)
    {
        var s = Screen(x, "SettingsScreen", "الإعدادات", "🛠");
        s.Name = "SettingsScreen"; s.Title = "الإعدادات";
        s.Components.Add(Title("إعدادات مخزن نيو"));
        s.Components.Add(Btn("btnBackup", 640, 16, 140, "نسخ احتياطي", A(ActionType.Backup)));
        s.Components.Add(Btn("btnRestore", 790, 16, 150, "استعادة نسخة",
            A(ActionType.Confirm, ("Message", "ستستعيد نسخة احتياطية وتحل محل البيانات الحالية بعد إنشاء نسخة أمان تلقائية. متابعة؟")), A(ActionType.RestoreBackup)));
        EntryBar(s, x[Settings], form, "gridSettings", 20, 58, "إعدادات جديدة", "Settings");
        s.Components.Add(SearchBox("txtSearchSettings", "gridSettings", 560, 58, 620, "🔍 ابحث في الإعدادات..."));
        var g = Grid("gridSettings", x[Settings], form, 20, 104, 1160, 210,
            columns: "SystemName,WarehouseName,WarehouseManager,DefaultMinStock,DefaultUnit,AllowNegativeStock,PrintHeader,PrintFooter");
        s.Components.Add(g);
        s.Components.Add(Hint("lblSettings", 322,
            "«السماح بالرصيد السالب» سياسة تنفيذية يفرضها محرك المنصة على كل مسارات الكتابة (الافتراضي: منع — تُرفض الحركة التي تجعل أي رصيد سالبًا تاريخيًا). بلا صف إعدادات تُعامَل السياسة كمنع. النسخ الاحتياطي التلقائي كل 24 ساعة من إعدادات النظام؛ الاستعادة تنشئ نسخة أمان قبل الاستبدال وقد تفقد ما حُفظ بعد النسخة المستعادة — يُسجَّل ذلك في سجل التدقيق."));
        s.Height = 420;
        Z(s);
        return s;
    }

    // ================================================================== workflows (notification only)
    private static void Workflows(Ctx x)
    {
        TemplateEnrichment.AddStatusWorkflow(x.D, x[Movement], "Status", StatusCancelled,
            "إشعار إلغاء حركة", "أُلغيت الحركة {MovementNumber} للصنف {ItemNameSnapshot}", "سبب الإلغاء: {CancelReason}");
        TemplateEnrichment.AddStatusWorkflow(x.D, x[Movement], "Type", TypeOut,
            "إشعار صادر جديد", "سُجل صادر {MovementNumber} للصنف {ItemNameSnapshot} بكمية {QuantityOut}");
        TemplateEnrichment.AddStatusWorkflow(x.D, x[Stocktakes], "State", "معتمد",
            "إشعار اعتماد محضر جرد", "اعتُمد محضر الجرد {DocNo}");
    }

    // ================================================================== navigation
    private static void Navigation(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var d = x.D;
        d.HomeScreenId = sc["dashboard"].Id;
        foreach (var s in sc.Values)
            foreach (var comp in s.Components)
                if (comp.Events.TryGetValue("Click", out var steps))
                    foreach (var step in steps)
                        if (step.Params.TryGetValue("ScreenId", out var v) && v.StartsWith("__"))
                            step.Params["ScreenId"] = sc[v[2..]].Id;
        DesignOps.AddNav(d, "الرئيسية", NavTargetType.Screen, sc["dashboard"].Id, "📊");
        DesignOps.AddNav(d, "إدارة الأصناف", NavTargetType.Screen, sc["items"].Id, "📦");
        DesignOps.AddNav(d, "إدارة حركات المخزون", NavTargetType.Screen, sc["movements"].Id, "↔");
        DesignOps.AddNav(d, "المخزون الحالي", NavTargetType.Screen, sc["stock"].Id, "∑");
        DesignOps.AddNav(d, "سجل الحركات والجرد", NavTargetType.Screen, sc["ledger"].Id, "📜");
        DesignOps.AddNav(d, "التقارير والبحث", NavTargetType.Screen, sc["reports"].Id, "📊");
        DesignOps.AddNav(d, "الإعدادات", NavTargetType.Screen, sc["settings"].Id, "🛠");
        DesignOps.EnsureStandardNavigation(d); // «التقارير» group + tasks, unified search, notifications
        DesignOps.AddNav(d, "سجل التدقيق", NavTargetType.Audit, null, "🛡");
    }

    // ================================================================== roles
    private static List<RoleTemplate> Roles(Ctx x)
    {
        Dictionary<string, TablePermission> All(TablePermission p) => x.T.Keys.ToDictionary(k => k, _ => p);
        var opActions = x.Ops.Values.Select(o => "operation:" + o.OperationId).ToArray();

        RoleTemplate Role(string name, string description, SystemPermission sys, Dictionary<string, TablePermission> tables, bool withOps) =>
            new()
            {
                Name = name, Description = description, System = sys, TablesByName = tables,
                Actions = (withOps ? opActions : []).ToDictionary(k => k, _ => true)
            };
        void Set(Dictionary<string, TablePermission> t, TablePermission p, params string[] names) { foreach (var n in names) t[n] = p; }

        var manager = All(Full);
        var keeper = All(RO);
        Set(keeper, RWD, Items, Suppliers, Entities, Stocktakes, StocktakeLines);
        Set(keeper, RW, Movement, Settings);
        var reporter = All(RO);
        var reader = All(RO);

        return
        [
            Role("مدير النظام", "إدارة كل بيانات وإعدادات المخزن (بما فيها السماح بالرصيد السالب) والنسخ الاحتياطي داخل هذا النظام فقط؛ ليس مديراً للمنصة.",
                SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup | SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks | SystemPermission.DesignReports | SystemPermission.ManageReports,
                manager, true),
            Role("أمين المخزن", "إدارة الأصناف والأطراف والحركات والجرد داخل المخزن، واعتماد تسويات الجرد والنسخ التصحيحية عبر العمليات المنشورة.",
                SystemPermission.Run | SystemPermission.ManageTasks, keeper, true),
            Role("مسؤول التقارير", "عرض وبحث وتقارير وطباعة وتصدير دون أي تعديل أو اعتماد.",
                SystemPermission.Run | SystemPermission.ManageTasks, reporter, false),
            Role("قارئ", "عرض المصرَّح له فقط دون تعديل.",
                SystemPermission.Run, reader, false),
        ];
    }
}
