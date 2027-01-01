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
/// Importable template «نظام حسين الجديد» (Product ID: HusseinNew) — an administrative single-warehouse
/// inventory system for HudHud360 built on the platform's REAL document architecture:
/// stock document headers + detail lines, an approval/cancellation engine implemented as published
/// complex operations (Read/Create/Update inside one platform transaction), an immutable signed
/// movement ledger, stocktake capture/adoption, numbered documents (IN/OUT/OPEN/ADJ-YYYY-NNNN),
/// per-item identity by internal id + unique auto code (ITM-####) with snapshot stamping, and
/// ledger-derived balances (SUM of SignedQty) everywhere — never typed by hand.
/// Structure only — no demo or operational data is inserted.
/// </summary>
public static class HusseinNewTemplate
{
    public const string Id = "HusseinNew";
    public const string Name = "نظام حسين الجديد";
    public const string SystemName = "نظام حسين الجديد";

    private const string Items = "Items", Suppliers = "Suppliers", Entities = "ReceivingEntities",
        Docs = "StockDocuments", DocLines = "StockDocumentDetails", Movements = "StockMovements",
        Stocktakes = "StocktakeDocuments", StocktakeLines = "StocktakeDetails", Settings = "InventorySettings";

    private const string DocIn = "وارد", DocOut = "صادر", DocOpen = "رصيد افتتاحي", DocAdj = "تسوية جرد";
    private const string StDraft = "مسودة", StApproved = "معتمد", StCancelled = "ملغى", StCounting = "قيد الجرد";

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
            Name = "نظام حسين الجديد", IsDark = true, Primary = "#0F766E", Accent = "#B45309",
            Background = "#0D100E", Surface = "#171B18", Text = "#F5F5F5", MutedText = "#A7A9AD",
            Border = "#454A55", InputBackground = "#1E2420", InputBorder = "#454A55"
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
        Tables(x);
        Relations(x);
        Tune(x);
        var forms = Forms(x);
        Operations(x);       // classify helpers + approve/cancel/capture/adopt engine operations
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
            "Code|كود الصنف|auto(ITM-)!;Name|اسم الصنف|text*;Category|نوع الصنف|choice(قطع غيار/مواد استهلاكية/أدوات/معدات/أخرى)*;" +
            "Unit|الوحدة|choice(قطعة/علبة/كرتون/كيلوغرام/لتر/متر/حزمة/طرد)*;Barcode|الباركود|text!;MinQty|الحد الأدنى للكمية|dec;" +
            "BalanceCache|الرصيد (ذاكرة محسوبة من الدفتر)|dec;StoragePlace|مكان التخزين|text;IsActive|نشط|bool;" +
            "Description|الوصف والمواصفات|long;Notes|ملاحظات|long;CreatedAt|تاريخ الإنشاء|datetime;UpdatedAt|تاريخ آخر تعديل|datetime",
            "سجل الأصناف: كل صنف بسجل مستقل ومعرّف داخلي ثابت وكود فريد تلقائي (ITM-0001…) لا يتغير أبدًا — حتى إن تشابهت الأسماء تمامًا. الاسم ليس معرّفًا: يجوز تكراره لكن الأرصدة والحركات والجرد مرتبطة بالمعرّف الداخلي والكود لا بالاسم، ولا تُدمج أرصدة أصناف متشابهة الاسم أبدًا. الباركود فريد عند إدخاله. «الرصيد» حقل ذاكرة محسوب من دفتر الحركات داخل معاملة الاعتماد نفسها (للقراءة فقط في البطاقة) — الحقيقة دائمًا لمجموع آثار الحركات. يُمنع حذف صنف مرتبط بمستندات أو حركات أو جرد — عطّله بدلًا من حذفه. تعطيل الصنف يمنعه من أي مستند جديد.");

        Table(x, Suppliers, "الموردون", "🚚",
            "Code|كود المورد|auto(SUP-)!;Name|اسم المورد|text*;Phone|الهاتف|phone;Address|العنوان|text;" +
            "ContactPerson|مسؤول التواصل|text;IsActive|نشط|bool;Notes|ملاحظات|long",
            "سجل الموردين المعتمدين: الاختيار في مستندات الوارد من هذا السجل فقط (لا كتابة حرة). يُمنع حذف مورد مرتبط بمستندات وارد معتمدة — عطّله بدلًا من حذفه.");

        Table(x, Entities, "الجهات المستلمة", "🏢",
            "Code|كود الجهة|auto(ENT-)!;Name|اسم الجهة|text*;EntityType|نوع الجهة|choice(إدارة/قسم/موظف/جهة أخرى)*;" +
            "ContactPerson|المسؤول|text;Phone|الهاتف|phone;IsActive|نشط|bool;Notes|ملاحظات|long",
            "سجل الجهات المستلمة (إدارة/قسم/موظف/جهة أخرى): الاختيار في مستندات الصادر من هذا السجل فقط. يُمنع حذف جهة مرتبطة بمستندات صادرة — عطّلها بدلًا من حذفها.");

        Table(x, Docs, "مستندات المخزون", "🧾",
            "DocNo|رقم المستند|text;DocType|نوع المستند|choice(وارد/صادر/رصيد افتتاحي/تسوية جرد)*;DocDate|التاريخ|date*;" +
            "State|الحالة|choice(مسودة/معتمد/ملغى);PartyName|اسم الطرف (لقطة)|text;Department|القسم|text;ReceiverEmployee|الموظف المستلم|text;" +
            "StoreKeeper|أمين المخزن|text;Reason|السبب|text;ReferenceType|نوع المرجع|choice(أمر توريد/سند توريد/طلب إداري/محضر جرد/أخرى);" +
            "ReferenceNo|رقم المرجع|text;SourceNote|مصدر الرصيد الافتتاحي|text;StocktakeId|محضر الجرد المرتبط|int;" +
            "CreatedBy|أنشأه|text;CreatedAt|تاريخ الإنشاء|datetime;ApprovedBy|اعتمده|text;ApprovedAt|وقت الاعتماد|datetime;" +
            "CancelledBy|ألغاه|text;CancelledAt|وقت الإلغاء|datetime;CancelReason|سبب الإلغاء|text;Notes|ملاحظات|long;UpdatedAt|آخر تعديل|datetime",
            "رؤوس المستندات بأنواعها الأربعة (وارد/صادر/رصيد افتتاحي/تسوية جرد) في جدول واحد بقواعد خاصة لكل نوع. الحالات: مسودة (لا أثر لها)، معتمد (أثره داخل حركات الدفتر)، ملغى (يبقى بسجله وسببه وحركاته العكسية). الرقم الرسمي (IN/OUT/OPEN/ADJ-YYYY-NNNN) يُمنح عند الاعتماد ولا يُعاد استخدام رقم ملغى. الاعتماد والإلغاء حصرًا عبر عمليتي «اعتماد مستند» و«إلغاء مستند» المنشورتين. التفاصيل في جدول مستقل مرتبط رؤوسًا بتفاصيل.");

        Table(x, DocLines, "تفاصيل المستندات", "🧾",
            "Quantity|الكمية|dec;AdjustmentQty|كمية التسوية (موقعة)|dec;ItemCode|كود الصنف|text;ItemName|اسم الصنف|text;" +
            "ItemType|نوع الصنف|text;Unit|الوحدة|text;Notes|ملاحظات|long",
            "سطور المستندات: كل سطر مرتبط بصنف محدد بمعرّفه الداخلي (لا بالاسم)، مع لقطات كود/اسم/نوع/وحدة الصنف وقت الاعتماد. الكمية موجبة للوارد والصادر والافتتاحي؛ كمية التسوية موقعة (+ زيادة/− نقص). تُحرَّر السطور كشبكة فرعية داخل بطاقة المستند الموحدة قبل الاعتماد، ويُمنع تكرار الصنف نفسه في المستند الواحد عند الاعتماد.");

        Table(x, Movements, "دفتر حركات المخزون", "📜",
            "MovementNumber|رقم الحركة|auto(MOV-)!;MovementType|نوع الحركة|choice(افتتاحي/وارد/صادر/تسوية/عكس إلغاء)*;" +
            "MovementDate|تاريخ الحركة|date*;ItemCode|كود الصنف|text;ItemName|اسم الصنف|text;ItemType|نوع الصنف|text;Unit|الوحدة|text;" +
            "Quantity|الكمية|dec*;SignedQty|الأثر في الرصيد (موقع)|dec;DocumentNo|رقم المستند|text;LineId|رقم سطر المستند|int;" +
            "PartyName|الطرف|text;IsReversal|حركة عكسية|bool;OriginalMovementId|الحركة الأصلية|int;RecordedBy|سجلها|text;" +
            "RecordedAt|وقت التسجيل|datetime;Notes|ملاحظات|long;CreatedAt|تاريخ الإنشاء|datetime;UpdatedAt|تاريخ آخر تعديل|datetime",
            "دفتر الحركات: السجل الوحيد المؤثر؛ الرصيد = مجموع الأثر الموقع لكل الحركات. الأصلية والعكسية تُحتسبان معًا (صافي المستند الملغى صفر) ولا تُستبعد إحداهما. الحركات تُنشأ حصريًا بعمليات الاعتماد/الإلغاء/الجرد داخل معاملات ذرية، ولا تُحرَّر ولا تُحذف من الواجهة. لقطات الصنف والطرف مختومة وقت الاعتماد فتبقى الطباعة صحيحة حتى بعد تعديل البطاقات.");

        Table(x, Stocktakes, "محاضر الجرد", "🔎",
            "DocNo|رقم المحضر|auto(STK-)!;DocDate|تاريخ الجرد|date*;State|الحالة|choice(مسودة/قيد الجرد/معتمد/ملغى);" +
            "Scope|النطاق|choice(شامل/جزئي)*;CountedBy|القائم بالجرد|text;CreatedBy|أنشأه|text;CreatedAt|تاريخ الإنشاء|datetime;" +
            "CapturedBy|التقط الدفتري|text;CapturedAt|وقت الالتقاط|datetime;ApprovedBy|اعتمد التسوية|text;ApprovedAt|وقت الاعتماد|datetime;" +
            "AdjustmentDocId|مستند التسوية|int;CancelReason|سبب الإلغاء|text;Notes|ملاحظات|long;UpdatedAt|آخر تعديل|datetime",
            "محاضر الجرد: إنشاء المحضر وتحديد نطاقه، ثم «التقاط الدفتري» (لقطة الأرصدة الدفترية بوقتها)، ثم إدخال الفعلي في التفاصيل (الفارغ = لم يُجرد وليس صفرًا)، ثم «اعتماد التسوية» الذي يتحقق من عدم تغير أي رصيد منذ الالتقاط وينشئ مستند التسوية وحركاته ذرّيًا. الحفظ وحده لا يمس الرصيد أبدًا.");

        Table(x, StocktakeLines, "تفاصيل الجرد", "🔎",
            "ItemCode|كود الصنف|text;ItemName|اسم الصنف|text;ItemType|نوع الصنف|text;Unit|الوحدة|text;" +
            "BookQty|الكميات الدفترية وقت الالتقاط|dec;ActualQty|الكمية الفعلية المعدودة|dec;DiffQty|الفرق (فعلي − دفتري)|dec;" +
            "Reason|سبب الفرق|text;Notes|ملاحظات|long",
            "تفاصيل الجرد لكل صنف: دفتري ملتقط بوقت الالتقاط، فعلي يُدخله الجارِد، وفرق محسوب آليًا. الفرق بلا سبب يُرفض عند اعتماد التسوية. فارغ الفعلي يعني «لم يُجرد» ولا يُعامل كصفر.");

        Table(x, Settings, "إعدادات النظام", "🛠",
            "SystemName|اسم النظام|text;OrganizationName|اسم المؤسسة|text;WarehouseName|اسم المخزن|text;" +
            "DefaultMinQty|الحد الأدنى الافتراضي للأصناف الجديدة|dec;AllowNegativeStock|السماح بالرصيد السالب|bool;" +
            "PrintDeclaration|نص إقرار سند الصرف|long;Notes|ملاحظات|long",
            "سجل إعدادات واحد: «السماح بالرصيد السالب» سياسة تنفيذية تطبقها عمليات الاعتماد والإلغاء والتسويات فعليًا (عند المنع يُفحص الرصيد داخل المعاملة؛ وعند السماح يُطلب سبب للصرف ويُسجل). بقية الحقول بيانات تعريف تُستخدم في الترويسات ونصوص الطباعة.");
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
        Rel(x, Items, DocLines, "Item", "الصنف", required: true);
        Rel(x, Items, Movements, "Item", "الصنف", required: true);
        Rel(x, Items, StocktakeLines, "Item", "الصنف", required: true);
        Rel(x, Docs, DocLines, "DocumentId", "المستند", required: true);
        Rel(x, Docs, Movements, "DocumentId", "المستند");
        Rel(x, Suppliers, Docs, "SupplierId", "المورد");
        Rel(x, Entities, Docs, "EntityId", "الجهة المستلمة");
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
        x.F(Movements, "MovementNumber").Settings.AutoNumberPadding = 6;
        x.F(Stocktakes, "DocNo").Settings.AutoNumberPadding = 4;
        x.F(Items, "MinQty").Settings.Min = 0;
        x.F(Settings, "DefaultMinQty").Settings.Min = 0;
        x.F(Items, "BalanceCache").DefaultValue = "0";
        x.F(Items, "CreatedAt").DefaultValue = "=NOW()";
        x.F(Items, "UpdatedAt").DefaultValue = "=NOW()";
        x.F(Docs, "State").DefaultValue = StDraft;
        x.F(Docs, "DocDate").DefaultValue = "=TODAY()";
        x.F(Docs, "CreatedAt").DefaultValue = "=NOW()";
        x.F(Docs, "UpdatedAt").DefaultValue = "=NOW()";
        x.F(Movements, "MovementDate").DefaultValue = "=TODAY()";
        x.F(Movements, "CreatedAt").DefaultValue = "=NOW()";
        x.F(Movements, "UpdatedAt").DefaultValue = "=NOW()";
        x.F(Stocktakes, "State").DefaultValue = StDraft;
        x.F(Stocktakes, "DocDate").DefaultValue = "=TODAY()";
        x.F(Stocktakes, "CreatedAt").DefaultValue = "=NOW()";
        x.F(Stocktakes, "UpdatedAt").DefaultValue = "=NOW()";
        x.F(Settings, "SystemName").DefaultValue = "نظام حسين الجديد";
        x.F(Settings, "AllowNegativeStock").DefaultValue = "false"; // الافتراضي: منع الرصيد السالب

        ReadOnly(x[Items], "Code", "CreatedAt", "UpdatedAt"); // BalanceCache يُقفل في النموذج فقط (العمليات تكتب فيه)
        ReadOnly(x[Suppliers], "Code");
        ReadOnly(x[Entities], "Code");
        ReadOnly(x[Movements], "MovementNumber", "CreatedAt", "UpdatedAt");
        ReadOnly(x[Stocktakes], "DocNo", "CreatedAt", "UpdatedAt");

        Order(x[Items], "Code", "Name", "Category", "Unit", "Barcode", "BalanceCache", "MinQty", "StoragePlace", "IsActive", "Description", "CreatedAt", "UpdatedAt", "Notes");
        Order(x[Suppliers], "Code", "Name", "Phone", "ContactPerson", "Address", "IsActive", "Notes");
        Order(x[Entities], "Code", "Name", "EntityType", "ContactPerson", "Phone", "IsActive", "Notes");
        Order(x[Docs], "DocNo", "DocType", "DocDate", "State", "SupplierId", "EntityId", "PartyName", "Department", "ReceiverEmployee",
            "StoreKeeper", "Reason", "ReferenceType", "ReferenceNo", "SourceNote", "StocktakeId", "CreatedBy", "CreatedAt",
            "ApprovedBy", "ApprovedAt", "CancelledBy", "CancelledAt", "CancelReason", "Notes", "UpdatedAt");
        Order(x[DocLines], "DocumentId", "Item", "ItemCode", "ItemName", "ItemType", "Unit", "Quantity", "AdjustmentQty", "Notes");
        Order(x[Movements], "MovementNumber", "MovementType", "MovementDate", "Item", "ItemCode", "ItemName", "ItemType", "Unit",
            "Quantity", "SignedQty", "DocumentId", "DocumentNo", "LineId", "PartyName", "IsReversal", "OriginalMovementId",
            "RecordedBy", "RecordedAt", "Notes", "CreatedAt", "UpdatedAt");
        Order(x[Stocktakes], "DocNo", "DocDate", "State", "Scope", "CountedBy", "CreatedBy", "CreatedAt", "CapturedBy",
            "CapturedAt", "ApprovedBy", "ApprovedAt", "AdjustmentDocId", "CancelReason", "Notes", "UpdatedAt");
        Order(x[StocktakeLines], "StocktakeId", "Item", "ItemCode", "ItemName", "ItemType", "Unit", "BookQty", "ActualQty", "DiffQty", "Reason", "Notes");
        Order(x[Settings], "SystemName", "OrganizationName", "WarehouseName", "DefaultMinQty", "AllowNegativeStock", "PrintDeclaration", "Notes");

        x[Items].DisplayFieldId = x.F(Items, "Name").Id;
        x[Suppliers].DisplayFieldId = x.F(Suppliers, "Name").Id;
        x[Entities].DisplayFieldId = x.F(Entities, "Name").Id;
        x[Docs].DisplayFieldId = x.F(Docs, "DocNo").Id;
        x[Movements].DisplayFieldId = x.F(Movements, "MovementNumber").Id;
        x[Stocktakes].DisplayFieldId = x.F(Stocktakes, "DocNo").Id;

        IndexDef Ix(string table, bool unique, params string[] fields) => new() { Name = string.Join("_", fields), Unique = unique, FieldIds = fields.Select(f => x.F(table, f).Id).ToList() };
        x[Items].Indexes.Add(Ix(Items, false, "Code"));
        x[Items].Indexes.Add(Ix(Items, false, "Name"));
        // رقم المستند فريد على مستوى قاعدة البيانات لكل نوع (الفراغات NULL في المسودات مميزة في SQLite)
        x[Docs].Indexes.Add(Ix(Docs, true, "DocType", "DocNo"));
        x[Docs].Indexes.Add(Ix(Docs, false, "State", "DocDate"));
        x[DocLines].Indexes.Add(Ix(DocLines, false, "DocumentId", "Item"));
        x[Movements].Indexes.Add(Ix(Movements, false, "Item", "MovementDate"));
        x[Movements].Indexes.Add(Ix(Movements, false, "DocumentId"));
        x[Movements].Indexes.Add(Ix(Movements, false, "MovementType", "MovementDate"));
        x[StocktakeLines].Indexes.Add(Ix(StocktakeLines, false, "StocktakeId", "Item"));
        x[Items].Field("Code")!.Indexed = true;
        x[Docs].Field("DocDate")!.Indexed = true;
    }

    // ================================================================== forms
    private static FormFieldDef FF(Ctx x, string table, string field, string? label = null, bool ro = false, bool hidden = false, string? def = null, int span = 1, bool? required = null) =>
        new() { FieldId = x.F(table, field).Id, Label = label, ReadOnly = ro || x.F(table, field).ReadOnly, Hidden = hidden, DefaultValue = def, ColumnSpan = span, Required = required };

    private sealed record FormSet(FormDef Item, FormDef Doc, FormDef Stocktake, Dictionary<string, FormDef> ByTable);

    private static FormSet Forms(Ctx x)
    {
        var byTable = new Dictionary<string, FormDef>();
        foreach (var name in new[] { Suppliers, Entities, DocLines, Movements, StocktakeLines, Settings })
            byTable[name] = DesignOps.GenerateForm(x.D, x[name]);
        byTable[Settings].AllowDrafts = false;
        byTable[Movements].AllowDrafts = false;
        // دفتر الحركات للقراءة: كل حقول نموذجه مقفلة التحرير (الإنشاء حصريًا عبر عمليات الاعتماد)
        foreach (var sec in byTable[Movements].Sections)
            foreach (var f in sec.Fields) f.ReadOnly = true;

        var itemForm = DesignOps.GenerateForm(x.D, x[Items]);
        itemForm.Width = 800;
        // الرصيد الذاكري للقراءة في البطاقة (يُكتب حصريًا بعمليات الاعتماد/الإلغاء)
        foreach (var sec in itemForm.Sections)
            foreach (var f in sec.Fields)
                if (f.FieldId == x.F(Items, "BalanceCache").Id) f.ReadOnly = true;
        itemForm.ChildRelationIds = [x.Rel[$"{Movements}.Item"].Id, x.Rel[$"{StocktakeLines}.Item"].Id];
        byTable[Items] = itemForm;

        var docForm = DocForm(x);
        var stocktakeForm = StocktakeForm(x);
        return new FormSet(itemForm, docForm, stocktakeForm, byTable);
    }

    /// <summary>بطاقة مستند موحدة: كل الأنواع في نموذج واحد يتكيف بالحقول الظاهرة مع نوع المستند، مع شبكة تفاصيل فرعية قابلة للتحرير.</summary>
    private static FormDef DocForm(Ctx x)
    {
        var f = new FormDef { Name = "DocumentForm", Title = "مستند مخزون", TableId = x[Docs].Id, Width = 940, AllowDrafts = true };
        var s1 = new FormSection { Title = "بيانات المستند", Columns = 2 };
        s1.Fields.Add(FF(x, Docs, "DocNo", "رقم المستند", ro: true));
        s1.Fields.Add(FF(x, Docs, "DocType", "نوع المستند", required: true));
        s1.Fields.Add(FF(x, Docs, "DocDate", "التاريخ", required: true));
        s1.Fields.Add(FF(x, Docs, "State", "الحالة", ro: true));
        s1.Fields.Add(FF(x, Docs, "SupplierId", "المورد"));
        s1.Fields.Add(FF(x, Docs, "EntityId", "الجهة المستلمة"));
        s1.Fields.Add(FF(x, Docs, "PartyName", "اسم الطرف (يُختم عند الاعتماد)", ro: true));
        s1.Fields.Add(FF(x, Docs, "Department", "القسم"));
        s1.Fields.Add(FF(x, Docs, "ReceiverEmployee", "الموظف المستلم"));
        s1.Fields.Add(FF(x, Docs, "StoreKeeper", "أمين المخزن"));
        s1.Fields.Add(FF(x, Docs, "Reason", "السبب"));
        s1.Fields.Add(FF(x, Docs, "ReferenceType", "نوع المرجع"));
        s1.Fields.Add(FF(x, Docs, "ReferenceNo", "رقم المرجع"));
        s1.Fields.Add(FF(x, Docs, "SourceNote", "مصدر الرصيد الافتتاحي"));
        s1.Fields.Add(FF(x, Docs, "Notes", "ملاحظات", span: 2));
        f.Sections.Add(s1);
        var s2 = new FormSection { Title = "التدقيق والإلغاء", Columns = 2 };
        s2.Fields.Add(FF(x, Docs, "CreatedBy", "أنشأه", ro: true));
        s2.Fields.Add(FF(x, Docs, "CreatedAt", "تاريخ الإنشاء", ro: true));
        s2.Fields.Add(FF(x, Docs, "ApprovedBy", "اعتمده", ro: true));
        s2.Fields.Add(FF(x, Docs, "ApprovedAt", "وقت الاعتماد", ro: true));
        s2.Fields.Add(FF(x, Docs, "CancelledBy", "ألغاه", ro: true));
        s2.Fields.Add(FF(x, Docs, "CancelledAt", "وقت الإلغاء", ro: true));
        s2.Fields.Add(FF(x, Docs, "CancelReason", "سبب الإلغاء (يُكتب هنا قبل الضغط على «إلغاء المستند»)", span: 2));
        s2.Fields.Add(FF(x, Docs, "StocktakeId", "محضر الجرد المرتبط", ro: true));
        s2.Fields.Add(FF(x, Docs, "UpdatedAt", "آخر تعديل", ro: true));
        f.Sections.Add(s2);
        f.ChildRelationIds = [x.Rel[$"{DocLines}.DocumentId"].Id];
        x.D.Forms.Add(f);
        return f;
    }

    private static FormDef StocktakeForm(Ctx x)
    {
        var f = new FormDef { Name = "StocktakeForm", Title = "محضر جرد", TableId = x[Stocktakes].Id, Width = 860, AllowDrafts = true };
        var s1 = new FormSection { Title = "بيانات المحضر", Columns = 2 };
        s1.Fields.Add(FF(x, Stocktakes, "DocNo", "رقم المحضر", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "DocDate", "تاريخ الجرد", required: true));
        s1.Fields.Add(FF(x, Stocktakes, "State", "الحالة", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "Scope", "النطاق", required: true));
        s1.Fields.Add(FF(x, Stocktakes, "CountedBy", "القائم بالجرد"));
        s1.Fields.Add(FF(x, Stocktakes, "CreatedBy", "أنشأه", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "CreatedAt", "تاريخ الإنشاء", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "CapturedBy", "التقط الدفتري", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "CapturedAt", "وقت الالتقاط", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "ApprovedBy", "اعتمد التسوية", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "ApprovedAt", "وقت الاعتماد", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "AdjustmentDocId", "مستند التسوية الناتج", ro: true));
        s1.Fields.Add(FF(x, Stocktakes, "CancelReason", "سبب الإلغاء"));
        s1.Fields.Add(FF(x, Stocktakes, "Notes", "ملاحظات", span: 2));
        s1.Fields.Add(FF(x, Stocktakes, "UpdatedAt", "آخر تعديل", ro: true));
        f.Sections.Add(s1);
        f.ChildRelationIds = [x.Rel[$"{StocktakeLines}.StocktakeId"].Id];
        x.D.Forms.Add(f);
        return f;
    }

    // ================================================================== operations (engine)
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
    private static OperationVariable IVN(string name, T type) => new() { Name = name, Type = type, Scope = S.Input, Nullable = true };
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

    /// <summary>قراءة سياسة السالب من صف الإعدادات: يُرجع عقدة الحلقة (يضبط المستدعي Alternate لما بعدها).</summary>
    private static OperationNode SettingsBlock(Ob b, Ctx x)
    {
        var read = b.N(K.Read, "قراءة الإعدادات", "", "SettingsList", x[Settings].Id);
        var set0 = b.N(K.Set, "الافتراضي: منع السالب", "0", "AllowNeg");
        var loop = b.N(K.ForEach, "فحص صف الإعدادات", "[SettingsList]", "SRow");
        var setVal = b.N(K.Set, "قراءة السماح بالسالب", "IF([SRow.AllowNegativeStock],1,0)", "AllowNeg");
        Ob.L(read, set0); Ob.L(set0, loop); Ob.L(loop, setVal); Ob.L(setVal, loop);
        return loop;
    }

    private static OperationNode SettingsHead(Ob b, Ctx x, OperationNode prev)
    {
        var loop = SettingsBlock(b, x);
        var read = b.Nodes.Find(nd => nd.Target == "SettingsList")!;
        Ob.L(prev, read);
        return loop;
    }

    /// <summary>حلقة تجميع رصيد صنف من قائمة الحركات الكاملة: Set Bal=0 ثم حلقة مجمعة. يُرجع عقدة الحلقة الداخلية.</summary>
    private static OperationNode BalanceLoop(Ob b, string itemExpr)
    {
        var set0 = b.N(K.Set, "تصفير مجمّع الرصيد", "0", "Bal");
        var loop = b.N(K.ForEach, "تجميع حركات الصنف", "[AllMovements]", "Mov2");
        var iff = b.N(K.If, "حركة لهذا الصنف؟", $"[Mov2.Item] = {itemExpr}");
        var acc = b.N(K.Set, "إضافة الأثر", "[Bal] + [Mov2.SignedQty]", "Bal");
        Ob.L(set0, loop); Ob.L(loop, iff); Ob.L(iff, acc); Ob.L(acc, loop); Ob.A(iff, loop);
        return loop;
    }

    private static void Operations(Ctx x)
    {
        ClassifyOps(x);
        ApproveOp(x);
        CancelOp(x);
        CaptureOp(x);
        AdoptOp(x);
    }

    // ---------- classification helpers (projection/filter operations over query aggregates) ----------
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
                new() { Name = "MinQty", Type = T.Decimal, Scope = S.Input, Nullable = true }
            ], b.Nodes);
        }

        Make("StockStatus", "حالة المخزون", "StockStatus",
            "تصنيف حالة صنف من رصيده الدفتري وحدّه الأدنى: سالب ← نافد ← منخفض ← متاح (الحد صفر لا يجعل الموجب منخفضًا).",
            "IF(COALESCE([Balance],0)<0,\"رصيد سالب\",IF(COALESCE([Balance],0)=0,\"رصيد صفري\",IF(AND(COALESCE([MinQty],0)>0,COALESCE([Balance],0)<=COALESCE([MinQty],0)),\"منخفض\",\"متوفر\")))",
            "الحالة");
        Make("IsLow", "صنف منخفض الرصيد؟", "IsLowStock",
            "مرشح تنبيه اللوحة: رصيد موجب لا يتجاوز الحد الأدنى (والحد أكبر من صفر).",
            "AND(COALESCE([Balance],0)>0,COALESCE([MinQty],0)>0,COALESCE([Balance],0)<=COALESCE([MinQty],0))", "النتيجة");
        Make("IsZero", "صنف ذو رصيد صفري؟", "IsZeroBalance",
            "مرشح تنبيه اللوحة: الرصيد صفر تمامًا.",
            "COALESCE([Balance],0)=0", "النتيجة");
        Make("IsNegative", "صنف ذو رصيد سالب؟", "IsNegativeBalance",
            "تصنيف الرصيد السالب (يظهر عند السماح بالسالب من الإعدادات).",
            "COALESCE([Balance],0)<0", "النتيجة");
    }

    // ---------- اعتماد مستند ----------
    private static void ApproveOp(Ctx x)
    {
        var b = new Ob();
        var vars = new List<OperationVariable>
        {
            IV("DocId", T.Integer),
            LV("Doc", T.Dictionary), LV("It", T.Dictionary), LV("Line", T.Dictionary), LV("LineA", T.Dictionary), LV("LineB", T.Dictionary),
            LV("Mov", T.Dictionary), LV("Mov2", T.Dictionary), LV("ADoc", T.Dictionary), LV("PartyRow", T.Dictionary),
            LV("DocLines", T.List), LV("AllMovements", T.List), LV("AllDocs", T.List), LV("SettingsList", T.List), LV("SRow", T.Dictionary),
            LV("AllowNeg", T.Integer), LV("Bal", T.Decimal), LV("Found", T.Integer), LV("Found2", T.Integer),
            LV("Cnt", T.Integer), LV("SeqNo", T.Integer), LV("YearNo", T.Integer),
            LV("Eff", T.Decimal), LV("DocNoNew", T.String), LV("Prefix", T.String), LV("MType", T.String), LV("PartyNameVal", T.String)
        };

        var start = b.Start();
        var settingsLoop = SettingsHead(b, x, start);

        var readDoc = b.N(K.Read, "قراءة رأس المستند", "[DocId]", "Doc", x[Docs].Id);
        Ob.A(settingsLoop, readDoc);
        var vState = b.N(K.Validate, "المستند مسودة؟", "[Doc.State] = \"مسودة\"");
        var vType = b.N(K.Validate, "نوع مستند معروف؟", "IN([Doc.DocType],\"وارد\",\"صادر\",\"رصيد افتتاحي\",\"تسوية جرد\")");
        var readDetails = b.N(K.Read, "قراءة كل التفاصيل", "", "AllDetailsTmp", x[DocLines].Id);
        var filt = b.N(K.Filter, "تفاصيل هذا المستند", "[Item.DocumentId] = [DocId]", "DocLines", "AllDetailsTmp");
        var vLines = b.N(K.Validate, "توجد سطور؟", "COUNT([DocLines]) >= 1");
        var readMovs = b.N(K.Read, "قراءة كل الحركات", "", "AllMovements", x[Movements].Id);
        Ob.L(readDoc, vState); Ob.L(vState, vType); Ob.L(vType, readDetails); Ob.L(readDetails, filt); Ob.L(filt, vLines); Ob.L(vLines, readMovs);

        // فحص الطرف الإلزامي حسب النوع
        var vSupplier = b.N(K.Validate, "الوارد له مورد؟", "OR([Doc.DocType]<>\"وارد\",COALESCE([Doc.SupplierId],0)>0)");
        var vEntity = b.N(K.Validate, "الصادر له جهة مستلمة؟", "OR([Doc.DocType]<>\"صادر\",COALESCE([Doc.EntityId],0)>0)");
        Ob.L(readMovs, vSupplier); Ob.L(vSupplier, vEntity);

        // منع تكرار الصنف داخل المستند (حلقتان متداخلتان)
        var loopA = b.N(K.ForEach, "فحص تكرار الأصناف (خارجي)", "[DocLines]", "LineA");
        var loopB = b.N(K.ForEach, "فحص تكرار الأصناف (داخلي)", "[DocLines]", "LineB");
        var vDup = b.N(K.Validate, "لا صنف مكررًا في المستند", "NOT(AND([LineA.Item]=[LineB.Item],[LineA.id]!=[LineB.id]))");
        Ob.L(vEntity, loopA); Ob.L(loopA, loopB); Ob.L(loopB, vDup); Ob.L(vDup, loopB); Ob.A(loopB, loopA); // خروج الداخلية يعود للخارجية؛ Next الخارجية تبقى الداخلية

        // حلقة التحقق الشامل لكل سطر
        var loopLine = b.N(K.ForEach, "التحقق من كل سطر", "[DocLines]", "Line");
        Ob.A(loopA, loopLine);
        var readIt = b.N(K.Read, "قراءة الصنف", "[Line.Item]", "It", x[Items].Id);
        var vActive = b.N(K.Validate, "الصنف نشط؟", "[It.IsActive]");
        var vQty = b.N(K.Validate, "الكمية موجبة؟", "OR([Doc.DocType]=\"تسوية جرد\",[Line.Quantity]>0)");
        var vAdjQty = b.N(K.Validate, "كمية التسوية غير صفرية؟", "OR([Doc.DocType]<>\"تسوية جرد\",[Line.AdjustmentQty]!=0)");
        Ob.L(loopLine, readIt); Ob.L(readIt, vActive); Ob.L(vActive, vQty); Ob.L(vQty, vAdjQty);

        // افتتاحي: لا حركات سابقة للصنف
        var setFound = b.N(K.Set, "تصفير علم الحركة السابقة", "0", "Found");
        var loopMov = b.N(K.ForEach, "بحث حركات سابقة للصنف", "[AllMovements]", "Mov");
        var ifMov = b.N(K.If, "حركة سابقة لهذا الصنف؟", "[Mov.Item] = [Line.Item]");
        var setFound1 = b.N(K.Set, "وُجدت حركة سابقة", "1", "Found");
        var vOpen = b.N(K.Validate, "الافتتاحي ممنوع بعد حركات سابقة", "OR([Doc.DocType]<>\"رصيد افتتاحي\",[Found]=0)");
        Ob.L(vAdjQty, setFound); Ob.L(setFound, loopMov); Ob.L(loopMov, ifMov); Ob.L(ifMov, setFound1); Ob.L(setFound1, loopMov); Ob.A(ifMov, loopMov); Ob.A(loopMov, vOpen);

        // منع التاريخ الرجعي: لا اعتماد أقدم من آخر حركة معتمدة للصنف
        var setFound2 = b.N(K.Set, "تصفير علم التاريخ الرجعي", "0", "Found2");
        var loopMov3 = b.N(K.ForEach, "فحص تواريخ الصنف", "[AllMovements]", "Mov");
        var ifMov3 = b.N(K.If, "حركة لاحقة لتاريخ المستند؟", "AND([Mov.Item]=[Line.Item],[Mov.MovementDate]>[Doc.DocDate])");
        var setFound21 = b.N(K.Set, "وُجدت حركة لاحقة", "1", "Found2");
        var vBackdate = b.N(K.Validate, "لا اعتماد بتاريخ أقدم من آخر حركة للصنف", "[Found2]=0");
        Ob.L(vOpen, setFound2); Ob.L(setFound2, loopMov3); Ob.L(loopMov3, ifMov3); Ob.L(ifMov3, setFound21); Ob.L(setFound21, loopMov3); Ob.A(ifMov3, loopMov3); Ob.A(loopMov3, vBackdate);

        // رصيد الصنف الحالي لفحص سياسة السالب
        var balLoop = BalanceLoop(b, "[Line.Item]");
        var balHead = b.Nodes.Find(nd => nd.Target == "Bal" && nd.Kind == K.Set)!;
        Ob.L(vBackdate, balHead);
        var vOut = b.N(K.Validate, "الصادر لا يتجاوز الرصيد عند منع السالب", "OR([Doc.DocType]<>\"صادر\",[AllowNeg]=1,[Bal]-[Line.Quantity]>=0)");
        var vOutReason = b.N(K.Validate, "سبب الصرف مطلوب عند التجاوز المسموح", "OR([Doc.DocType]<>\"صادر\",[Bal]-[Line.Quantity]>=0,LEN([Doc.Reason])>0)");
        var vAdj = b.N(K.Validate, "التسوية السالبة لا تتجاوز الرصيد عند منع السالب", "OR([Doc.DocType]<>\"تسوية جرد\",[AllowNeg]=1,[Bal]+[Line.AdjustmentQty]>=0)");
        Ob.A(balLoop, vOut); Ob.L(vOut, vOutReason); Ob.L(vOutReason, vAdj); Ob.L(vAdj, loopLine);

        // الترقيم الرسمي عند الاعتماد (إن كان الرقم فارغًا)
        var ifNo = b.N(K.If, "المستند بلا رقم رسمي بعد؟", "LEN([Doc.DocNo]) = 0");
        Ob.A(loopLine, ifNo);
        var setPrefix = b.N(K.Set, "بادئة النوع", "IF([Doc.DocType]=\"وارد\",\"IN\",IF([Doc.DocType]=\"صادر\",\"OUT\",IF([Doc.DocType]=\"رصيد افتتاحي\",\"OPEN\",\"ADJ\")))", "Prefix");
        var setYear = b.N(K.Set, "سنة المستند", "YEAR([Doc.DocDate])", "YearNo");
        var setCnt0 = b.N(K.Set, "تصفير عدّاد الترقيم", "0", "Cnt");
        var readDocs = b.N(K.Read, "قراءة كل المستندات للترقيم", "", "AllDocs", x[Docs].Id);
        var loopCnt = b.N(K.ForEach, "عدّ مستندات النوع والسنة المرقمة", "[AllDocs]", "ADoc");
        var ifCnt = b.N(K.If, "مستند مرقم من النوع والسنة؟", "AND([ADoc.DocType]=[Doc.DocType],LEN([ADoc.DocNo])>0,YEAR([ADoc.DocDate])=[YearNo])");
        var incCnt = b.N(K.Set, "زيادة العدّاد", "[Cnt]+1", "Cnt");
        var setSeq = b.N(K.Set, "الرقم التسلسلي التالي", "[Cnt]+1", "SeqNo");
        var setDocNo = b.N(K.Set, "تكوين الرقم الرسمي", "CONCAT([Prefix],\"-\",TEXT([YearNo],\"0000\"),\"-\",TEXT([SeqNo],\"0000\"))", "DocNoNew");
        Ob.L(ifNo, setPrefix); Ob.L(setPrefix, setYear); Ob.L(setYear, setCnt0); Ob.L(setCnt0, readDocs); Ob.L(readDocs, loopCnt);
        Ob.L(loopCnt, ifCnt); Ob.L(ifCnt, incCnt); Ob.L(incCnt, loopCnt); Ob.A(ifCnt, loopCnt); Ob.A(loopCnt, setSeq); Ob.L(setSeq, setDocNo);

        // لقطة اسم الطرف
        var setParty0 = b.N(K.Set, "تصفير لقطة الطرف", "\"\"", "PartyNameVal");
        var ifIn = b.N(K.If, "وارد؟ لقطة اسم المورد", "[Doc.DocType]=\"وارد\"");
        var readSup = b.N(K.Read, "قراءة المورد", "[Doc.SupplierId]", "PartyRow", x[Suppliers].Id);
        var setPartySup = b.N(K.Set, "لقطة اسم المورد", "[PartyRow.Name]", "PartyNameVal");
        var ifOut = b.N(K.If, "صادر؟ لقطة اسم الجهة", "[Doc.DocType]=\"صادر\"");
        var readEnt = b.N(K.Read, "قراءة الجهة المستلمة", "[Doc.EntityId]", "PartyRow", x[Entities].Id);
        var setPartyEnt = b.N(K.Set, "لقطة اسم الجهة", "[PartyRow.Name]", "PartyNameVal");

        var writeLoop = b.N(K.ForEach, "كتابة حركات المستند", "[DocLines]", "Line");
        Ob.L(setDocNo, setParty0); Ob.L(setParty0, ifIn); Ob.L(ifIn, readSup); Ob.L(readSup, setPartySup); Ob.L(setPartySup, writeLoop);
        Ob.A(ifIn, ifOut); Ob.L(ifOut, readEnt); Ob.L(readEnt, setPartyEnt); Ob.L(setPartyEnt, writeLoop); Ob.A(ifOut, writeLoop);

        var setExisting = b.N(K.Set, "الرقم الحالي محفوظ", "[Doc.DocNo]", "DocNoNew");
        Ob.A(ifNo, setExisting); Ob.L(setExisting, setParty0);

        // حلقة الكتابة: لقطات السطر + حركة لكل سطر + تحديث ذاكرة الرصيد
        var readIt2 = b.N(K.Read, "قراءة الصنف عند الكتابة", "[Line.Item]", "It", x[Items].Id);
        var setEff = b.N(K.Set, "حساب الأثر الموقع", "IF([Doc.DocType]=\"صادر\",-[Line.Quantity],IF([Doc.DocType]=\"تسوية جرد\",[Line.AdjustmentQty],[Line.Quantity]))", "Eff");
        var setMType = b.N(K.Set, "نوع الحركة", "IF([Doc.DocType]=\"وارد\",\"وارد\",IF([Doc.DocType]=\"صادر\",\"صادر\",IF([Doc.DocType]=\"رصيد افتتاحي\",\"افتتاحي\",\"تسوية\")))", "MType");
        var updLine = b.N(K.Update, "ختم لقطات سطر المستند", "[Line.id]", "", x[DocLines].Id, new Dictionary<string, string>
        {
            ["ItemCode"] = "[It.Code]", ["ItemName"] = "[It.Name]", ["ItemType"] = "[It.Category]", ["Unit"] = "[It.Unit]"
        });
        var createMov = b.N(K.Create, "إنشاء حركة الدفتر", "", "", x[Movements].Id, new Dictionary<string, string>
        {
            ["MovementType"] = "[MType]", ["MovementDate"] = "[Doc.DocDate]", ["Item"] = "[Line.Item]",
            ["ItemCode"] = "[It.Code]", ["ItemName"] = "[It.Name]", ["ItemType"] = "[It.Category]", ["Unit"] = "[It.Unit]",
            ["Quantity"] = "ABS([Eff])", ["SignedQty"] = "[Eff]", ["DocumentId"] = "[DocId]", ["DocumentNo"] = "[DocNoNew]",
            ["LineId"] = "[Line.id]", ["PartyName"] = "[PartyNameVal]", ["IsReversal"] = "false",
            ["RecordedBy"] = "USER()", ["RecordedAt"] = "NOW()", ["Notes"] = "[Line.Notes]"
        });
        var updItem = b.N(K.Update, "تحديث رصيد الصنف الذاكري", "[Line.Item]", "", x[Items].Id, new Dictionary<string, string>
        {
            ["BalanceCache"] = "COALESCE([It.BalanceCache],0)+[Eff]"
        });
        Ob.L(writeLoop, readIt2); Ob.L(readIt2, setEff); Ob.L(setEff, setMType); Ob.L(setMType, updLine); Ob.L(updLine, createMov); Ob.L(createMov, updItem); Ob.L(updItem, writeLoop);

        var updDoc = b.N(K.Update, "اعتماد رأس المستند", "[DocId]", "", x[Docs].Id, new Dictionary<string, string>
        {
            ["State"] = "\"معتمد\"", ["DocNo"] = "[DocNoNew]", ["PartyName"] = "[PartyNameVal]",
            ["ApprovedBy"] = "USER()", ["ApprovedAt"] = "NOW()"
        });
        var ret = b.Ret("[DocNoNew]");
        Ob.A(writeLoop, updDoc); Ob.L(updDoc, ret);

        vars.Add(LV("AllDetailsTmp", T.List));
        NewOp(x, "Approve", "اعتماد مستند", "ApproveDocument",
            "اعتماد مستند مخزون (وارد/صادر/افتتاحي/تسوية) في معاملة ذرية واحدة: إعادة تحقق شاملة من القاعدة (حالة وحقول وأصناف نشطة وكميات وتكرار صنف وسياسة سالب وتاريخ رجعي)، ترقيم رسمي عند الاعتماد، ختم لقطات الأسطر، حركة دفتر لكل سطر، تحديث أرصدة الأصناف الذاكرية، وتحديث حالة المستند. فشل أي خطوة يلغي الكل. المدخل DocId معرّف المستند.",
            vars, b.Nodes, idem: "[DocId]");
    }

    // ---------- إلغاء مستند معتمد ----------
    private static void CancelOp(Ctx x)
    {
        var b = new Ob();
        var vars = new List<OperationVariable>
        {
            IV("DocId", T.Integer), IVN("CancelReason", T.String),
            LV("Doc", T.Dictionary), LV("It", T.Dictionary), LV("Mov", T.Dictionary), LV("Mov2", T.Dictionary),
            LV("DocMovs", T.List), LV("AllMovements", T.List), LV("SettingsList", T.List), LV("SRow", T.Dictionary),
            LV("AllowNeg", T.Integer), LV("Bal", T.Decimal), LV("Eff", T.Decimal)
        };

        var start = b.Start();
        var settingsLoop = SettingsHead(b, x, start);
        var readDoc = b.N(K.Read, "قراءة رأس المستند", "[DocId]", "Doc", x[Docs].Id);
        Ob.A(settingsLoop, readDoc);
        var vState = b.N(K.Validate, "المستند معتمد؟", "[Doc.State] = \"معتمد\"");
        var vReason = b.N(K.Validate, "سبب الإلغاء مطلوب", "LEN([CancelReason]) > 0");
        var readMovs = b.N(K.Read, "قراءة كل الحركات", "", "AllMovements", x[Movements].Id);
        var filt = b.N(K.Filter, "حركات هذا المستند الأصلية", "AND([Item.DocumentId]=[DocId],NOT([Item.IsReversal]))", "DocMovs", "AllMovements");
        var vMovs = b.N(K.Validate, "توجد حركات أصلية للمستند؟", "COUNT([DocMovs]) >= 1");
        Ob.L(readDoc, vState); Ob.L(vState, vReason); Ob.L(vReason, readMovs); Ob.L(readMovs, filt); Ob.L(filt, vMovs);

        var loopMov = b.N(K.ForEach, "إنشاء الحركات العكسية", "[DocMovs]", "Mov");
        Ob.L(vMovs, loopMov);
        var readIt = b.N(K.Read, "قراءة صنف الحركة", "[Mov.Item]", "It", x[Items].Id);
        Ob.L(loopMov, readIt);
        var balLoop = BalanceLoop(b, "[Mov.Item]");
        var balHead = b.Nodes.Find(nd => nd.Target == "Bal" && nd.Kind == K.Set)!;
        Ob.L(readIt, balHead);
        var vPolicy = b.N(K.Validate, "العكسية لا تكسر سياسة السالب", "OR([AllowNeg]=1,[Bal]-[Mov.SignedQty]>=0)");
        var setEff = b.N(K.Set, "أثر العكسية المعاكس", "-[Mov.SignedQty]", "Eff");
        var createRev = b.N(K.Create, "إنشاء الحركة العكسية", "", "", x[Movements].Id, new Dictionary<string, string>
        {
            ["MovementType"] = "\"عكس إلغاء\"", ["MovementDate"] = "[Doc.DocDate]", ["Item"] = "[Mov.Item]",
            ["ItemCode"] = "[Mov.ItemCode]", ["ItemName"] = "[Mov.ItemName]", ["ItemType"] = "[Mov.ItemType]", ["Unit"] = "[Mov.Unit]",
            ["Quantity"] = "ABS([Eff])", ["SignedQty"] = "[Eff]", ["DocumentId"] = "[DocId]", ["DocumentNo"] = "[Mov.DocumentNo]",
            ["LineId"] = "[Mov.LineId]", ["PartyName"] = "[Mov.PartyName]", ["IsReversal"] = "true",
            ["OriginalMovementId"] = "[Mov.id]", ["RecordedBy"] = "USER()", ["RecordedAt"] = "NOW()", ["Notes"] = "[CancelReason]"
        });
        var updItem = b.N(K.Update, "تحديث رصيد الصنف الذاكري", "[Mov.Item]", "", x[Items].Id, new Dictionary<string, string>
        {
            ["BalanceCache"] = "COALESCE([It.BalanceCache],0)-[Mov.SignedQty]"
        });
        Ob.A(balLoop, vPolicy); Ob.L(vPolicy, setEff); Ob.L(setEff, createRev); Ob.L(createRev, updItem); Ob.L(updItem, loopMov);

        var updDoc = b.N(K.Update, "وسم المستند بالملغى", "[DocId]", "", x[Docs].Id, new Dictionary<string, string>
        {
            ["State"] = "\"ملغى\"", ["CancelledBy"] = "USER()", ["CancelledAt"] = "NOW()", ["CancelReason"] = "[CancelReason]"
        });
        var ifStk = b.N(K.If, "مستند تسوية من جرد؟", "COALESCE([Doc.StocktakeId],0) > 0");
        var updStk = b.N(K.Update, "إلغاء محضر الجرد المرتبط", "[Doc.StocktakeId]", "", x[Stocktakes].Id, new Dictionary<string, string>
        {
            ["State"] = "\"ملغى\"", ["CancelReason"] = "[CancelReason]"
        });
        var ret = b.Ret("\"تم إلغاء المستند وإنشاء حركاته العكسية\"");
        Ob.A(loopMov, updDoc); Ob.L(updDoc, ifStk); Ob.L(ifStk, updStk); Ob.L(updStk, ret); Ob.A(ifStk, ret);

        NewOp(x, "Cancel", "إلغاء مستند", "CancelDocument",
            "إلغاء مستند معتمد بسبب إلزامي في معاملة ذرية واحدة: تحقق الحالة والسبب وسياسة السالب، إنشاء حركة عكسية مساوية معاكسة لكل حركة أصلية مربوطة بها، تحديث الأرصدة الذاكرية، ووسم المستند «ملغى» بمسببه ومستخدمه ووقته دون حذف أي سجل. إن كان المستند تسوية ناتجة عن جرد يُلغى المحضر المرتبط أيضًا.",
            vars, b.Nodes, idem: "[DocId]");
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
        var readMovs = b.N(K.Read, "قراءة كل الحركات", "", "AllMovements", x[Movements].Id);
        Ob.L(start, readStk); Ob.L(readStk, vState); Ob.L(vState, readDets); Ob.L(readDets, filt); Ob.L(filt, vEmpty); Ob.L(vEmpty, readItems); Ob.L(readItems, readMovs);

        var loopItems = b.N(K.ForEach, "التقاط دفتري لكل صنف نشط", "[AllItems]", "ItRow");
        Ob.L(readMovs, loopItems);
        var ifActive = b.N(K.If, "صنف نشط؟", "[ItRow.IsActive]");
        Ob.L(loopItems, ifActive); Ob.A(ifActive, loopItems);
        var balLoop = BalanceLoop(b, "[ItRow.id]");
        var balHead = b.Nodes.Find(nd => nd.Target == "Bal" && nd.Kind == K.Set)!;
        Ob.L(ifActive, balHead);
        var createDet = b.N(K.Create, "إنشاء سطر الجرد بالدفتري", "", "", x[StocktakeLines].Id, new Dictionary<string, string>
        {
            ["StocktakeId"] = "[StocktakeId]", ["Item"] = "[ItRow.id]", ["ItemCode"] = "[ItRow.Code]",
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
            "التقاط الأرصدة الدفترية لمحضر جرد مسودة: ينشئ سطرًا لكل صنف نشط بكمية دفترية مساوية لمجموع آثار حركاته الآن، ويوثّق وقت الالتقاط وملتقطه. لا يمس أي رصيد. المدخل StocktakeId معرّف المحضر.",
            vars, b.Nodes, idem: "[StocktakeId]");
    }

    // ---------- اعتماد تسوية جرد ----------
    private static void AdoptOp(Ctx x)
    {
        var b = new Ob();
        var vars = new List<OperationVariable>
        {
            IV("StocktakeId", T.Integer),
            LV("Stk", T.Dictionary), LV("AdjDoc", T.Integer), LV("D", T.Dictionary), LV("D2", T.Dictionary), LV("Mov2", T.Dictionary),
            LV("Dets", T.List), LV("AllMovements", T.List), LV("AllDetsTmp", T.List), LV("CallOut", T.Dictionary),
            LV("Bal", T.Decimal), LV("AdjId", T.Integer)
        };

        var start = b.Start();
        var readStk = b.N(K.Read, "قراءة محضر الجرد", "[StocktakeId]", "Stk", x[Stocktakes].Id);
        var vState = b.N(K.Validate, "المحضر قيد الجرد؟", "[Stk.State] = \"قيد الجرد\"");
        var readDets = b.N(K.Read, "قراءة كل تفاصيل الجرد", "", "AllDetsTmp", x[StocktakeLines].Id);
        var filt = b.N(K.Filter, "تفاصيل هذا المحضر", "[Item.StocktakeId] = [StocktakeId]", "Dets", "AllDetsTmp");
        var vAny = b.N(K.Validate, "توجد تفاصيل ملتقطة؟", "COUNT([Dets]) >= 1");
        var readMovs = b.N(K.Read, "قراءة كل الحركات", "", "AllMovements", x[Movements].Id);
        Ob.L(start, readStk); Ob.L(readStk, vState); Ob.L(vState, readDets); Ob.L(readDets, filt); Ob.L(filt, vAny); Ob.L(vAny, readMovs);

        // تحقق الحداثة: كل صنف مُدخل فعليًا لم تتغير حركته منذ الالتقاط
        var loopD = b.N(K.ForEach, "التحقق من حداثة كل سطر مُجرد", "[Dets]", "D");
        Ob.L(readMovs, loopD);
        var ifCounted = b.N(K.If, "سطر مُدخل فعليًا؟", "NOT(ISEMPTY([D.ActualQty]))");
        Ob.L(loopD, ifCounted); Ob.A(ifCounted, loopD);
        var balLoop = BalanceLoop(b, "[D.Item]");
        var balHead = b.Nodes.Find(nd => nd.Target == "Bal" && nd.Kind == K.Set)!;
        Ob.L(ifCounted, balHead);
        var vFresh = b.N(K.Validate, "لا حركة بعد الالتقاط لهذا الصنف", "[Bal] = [D.BookQty]");
        var vReasonRow = b.N(K.Validate, "سبب الفرق مطلوب", "OR([D.ActualQty]=[D.BookQty],LEN([D.Reason])>0)");
        Ob.A(balLoop, vFresh); Ob.L(vFresh, vReasonRow); Ob.L(vReasonRow, loopD);

        var createAdj = b.N(K.Create, "إنشاء مستند التسوية", "", "AdjDoc", x[Docs].Id, new Dictionary<string, string>
        {
            ["DocType"] = "\"تسوية جرد\"", ["DocDate"] = "[Stk.DocDate]", ["State"] = "\"مسودة\"",
            ["StocktakeId"] = "[StocktakeId]", ["Reason"] = "\"فروقات الجرد المعتمدة من محضر الجرد\"",
            ["CreatedBy"] = "USER()", ["CreatedAt"] = "NOW()"
        });
        var setAdjId = b.N(K.Set, "معرّف مستند التسوية", "[AdjDoc]", "AdjId"); // Create target = new record id (long)
        Ob.A(loopD, createAdj); Ob.L(createAdj, setAdjId);

        var loopD2 = b.N(K.ForEach, "كتابة أسطر التسوية للفروق", "[Dets]", "D2");
        Ob.L(setAdjId, loopD2);
        var ifDiff = b.N(K.If, "سطر بفرق غير صفري؟", "AND(NOT(ISEMPTY([D2.ActualQty])),[D2.ActualQty]-[D2.BookQty]!=0)");
        var createLine = b.N(K.Create, "إنشاء سطر التسوية", "", "", x[DocLines].Id, new Dictionary<string, string>
        {
            ["DocumentId"] = "[AdjId]", ["Item"] = "[D2.Item]", ["AdjustmentQty"] = "[D2.ActualQty]-[D2.BookQty]",
            ["ItemCode"] = "[D2.ItemCode]", ["ItemName"] = "[D2.ItemName]", ["ItemType"] = "[D2.ItemType]",
            ["Unit"] = "[D2.Unit]", ["Notes"] = "[D2.Reason]"
        });
        Ob.L(loopD2, ifDiff); Ob.L(ifDiff, createLine); Ob.L(createLine, loopD2); Ob.A(ifDiff, loopD2);

        var callApprove = b.N(K.Call, "اعتماد مستند التسوية", "", "CallOut", x.Ops["Approve"].OperationId, new Dictionary<string, string>
        {
            ["DocId"] = "[AdjId]"
        });
        var updStk = b.N(K.Update, "اعتماد محضر الجرد", "[StocktakeId]", "", x[Stocktakes].Id, new Dictionary<string, string>
        {
            ["State"] = "\"معتمد\"", ["AdjustmentDocId"] = "[AdjId]", ["ApprovedBy"] = "USER()", ["ApprovedAt"] = "NOW()"
        });
        var ret = b.Ret("\"تم اعتماد تسوية الجرد\"");
        Ob.A(loopD2, callApprove); Ob.L(callApprove, updStk); Ob.L(updStk, ret);

        NewOp(x, "Adopt", "اعتماد تسوية الجرد", "AdoptStocktake",
            "اعتماد تسوية محضر جرد قيد التنفيذ في معاملة ذرية واحدة: يتحقق أولًا من أن رصيد كل صنف مُدخل فعليًا لم يتغير منذ الالتقاط (ووجود سبب لكل فرق)، ثم ينشئ مستند «تسوية جرد» بأسطر الفروق ويعتمده باستدعاء عملية الاعتماد (فتُختم الحركات والأرصدة)، وأخيرًا يوسم المحضر «معتمد» ويربطه بمستند التسوية. المدخل StocktakeId معرّف المحضر.",
            vars, b.Nodes, idem: "[StocktakeId]");
    }

    // ================================================================== queries
    private static void Queries(Ctx x)
    {
        var items = x[Items]; var mv = x[Movements]; var docs = x[Docs]; var stkD = x[StocktakeLines];
        QueryColumn Grp(string alias, string field, string caption) => new() { Alias = alias, Field = field, GroupBy = true, Caption = caption };
        QueryColumn Agg(string alias, string field, QueryAggregate agg, string caption) => new() { Alias = alias, Field = field, Aggregate = agg, Caption = caption };
        QueryColumn Col(string alias, string field, string caption) => new() { Alias = alias, Field = field, Caption = caption };
        QueryJoin LeftMov() => new() { Alias = "m", TableId = mv.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Movements}.Item"].ForeignKeyFieldId!, Kind = JoinKind.Left };

        // المخزون الحالي: صف لكل صنف بكوده (لا بالاسم)، الرصيد مجموع الآثار الموقعة من الدفتر
        var stock = new QueryDef
        {
            Name = "المخزون الحالي",
            TableId = items.Id,
            Joins = [LeftMov()],
            Columns =
            [
                Grp("t", "Code", "كود الصنف"),
                Grp("t", "Name", "اسم الصنف"),
                Grp("t", "Category", "نوع الصنف"),
                Grp("t", "Unit", "الوحدة"),
                Grp("t", "MinQty", "الحد الأدنى"),
                Grp("t", "BalanceCache", "الرصيد (ذاكرة)"),
                Agg("m", "SignedQty", QueryAggregate.Sum, "الرصيد من الدفتر"),
                Agg("m", "MovementNumber", QueryAggregate.Count, "عدد الحركات"),
                Agg("m", "MovementDate", QueryAggregate.Max, "آخر حركة")
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(stock); x.Q[stock.Name] = stock;

        void Alert(string name, string opKey)
        {
            var q = new QueryDef
            {
                Name = name,
                TableId = items.Id,
                FilterOperation = new OperationBinding
                {
                    OperationId = x.Ops[opKey].OperationId,
                    Inputs = { ["Balance"] = "m.SignedQty", ["MinQty"] = "t.MinQty" }
                },
                Joins = [LeftMov()],
                Columns =
                [
                    Grp("t", "Code", "كود الصنف"),
                    Grp("t", "Name", "اسم الصنف"),
                    Grp("t", "Category", "نوع الصنف"),
                    Grp("t", "Unit", "الوحدة"),
                    Grp("t", "MinQty", "الحد الأدنى"),
                    Agg("m", "SignedQty", QueryAggregate.Sum, "الرصيد")
                ],
                Sort = [new QuerySort { Alias = "t", Field = "Code" }],
                Limit = 5000
            };
            x.D.Queries.Add(q); x.Q[name] = q;
        }
        Alert("أصناف منخفضة الرصيد", "IsLow");
        Alert("أصناف نافدة", "IsZero");
        Alert("أصناف ذات رصيد سالب", "IsNegative");

        var inactive = new QueryDef
        {
            Name = "أصناف غير نشطة",
            TableId = items.Id,
            Columns =
            [
                Col("t", "Code", "كود الصنف"), Col("t", "Name", "اسم الصنف"), Col("t", "Category", "نوع الصنف"),
                Col("t", "Unit", "الوحدة"), Col("t", "BalanceCache", "الرصيد (ذاكرة)"), Col("t", "MinQty", "الحد الأدنى")
            ],
            Filters = new Dictionary<string, ConditionNode> { ["t"] = ConditionNode.Compare("IsActive", CompareOp.Equals, "false") },
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(inactive); x.Q[inactive.Name] = inactive;

        // دفتر الحركات وسجل حركة الصنف (شبكة واحدة قابلة للبحث والتصفية بالصنف/التاريخ/النوع)
        var ledgerCols = new List<QueryColumn>
        {
            Col("t", "MovementNumber", "رقم الحركة"), Col("t", "MovementDate", "التاريخ"), Col("t", "MovementType", "نوع الحركة"),
            Col("t", "ItemCode", "كود الصنف"), Col("t", "ItemName", "اسم الصنف"), Col("t", "ItemType", "نوع الصنف"), Col("t", "Unit", "الوحدة"),
            Col("t", "Quantity", "الكمية"), Col("t", "SignedQty", "الأثر في الرصيد"), Col("t", "DocumentNo", "رقم المستند"),
            Col("t", "PartyName", "الطرف"), Col("t", "IsReversal", "عكسية"), Col("t", "RecordedBy", "المسجل"), Col("t", "Notes", "ملاحظات")
        };
        var ledgerSort = new List<QuerySort>
        {
            new() { Alias = "t", Field = "MovementDate" },
            new() { Alias = "t", Field = "MovementNumber" }
        };
        var ledger = new QueryDef { Name = "دفتر الحركات", TableId = mv.Id, Columns = ledgerCols, Sort = ledgerSort, Limit = 5000 };
        x.D.Queries.Add(ledger); x.Q[ledger.Name] = ledger;

        QueryDef MovementTotals(string name, string movementType, string sumCaption)
        {
            var q = new QueryDef
            {
                Name = name,
                TableId = mv.Id,
                Columns =
                [
                    Grp("t", "ItemCode", "كود الصنف"),
                    Grp("t", "ItemName", "اسم الصنف"),
                    Grp("t", "ItemType", "نوع الصنف"),
                    Grp("t", "Unit", "الوحدة"),
                    Agg("t", "Quantity", QueryAggregate.Sum, sumCaption),
                    Agg("t", "MovementNumber", QueryAggregate.Count, "عدد الحركات")
                ],
                Filters = new Dictionary<string, ConditionNode> { ["t"] = ConditionNode.Compare("MovementType", CompareOp.Equals, movementType) },
                Sort = [new QuerySort { Alias = "t", Field = "ItemCode" }],
                Limit = 5000
            };
            x.D.Queries.Add(q); x.Q[name] = q;
            return q;
        }
        MovementTotals("إجمالي الوارد", "وارد", "الكمية الواردة");
        MovementTotals("إجمالي الصادر", "صادر", "الكمية الصادرة");
        MovementTotals("إجمالي الافتتاحي", "افتتاحي", "الكمية الافتتاحية");

        QueryDef ByParty(string name, string movementType, string sumCaption)
        {
            var q = new QueryDef
            {
                Name = name,
                TableId = mv.Id,
                Columns =
                [
                    Grp("t", "PartyName", "الطرف"),
                    Grp("t", "Unit", "الوحدة"),
                    Agg("t", "Quantity", QueryAggregate.Sum, sumCaption),
                    Agg("t", "MovementNumber", QueryAggregate.Count, "عدد الحركات")
                ],
                Filters = new Dictionary<string, ConditionNode> { ["t"] = ConditionNode.Compare("MovementType", CompareOp.Equals, movementType) },
                Sort = [new QuerySort { Alias = "t", Field = "PartyName" }],
                Limit = 5000
            };
            x.D.Queries.Add(q); x.Q[name] = q;
            return q;
        }
        ByParty("الوارد حسب المورد", "وارد", "الكمية الواردة");
        ByParty("الصادر حسب الجهة", "صادر", "الكمية الصادرة");

        var adjustments = new QueryDef
        {
            Name = "تسويات الجرد والحركات العكسية",
            TableId = mv.Id,
            Columns = ledgerCols,
            Filters = new Dictionary<string, ConditionNode>
            {
                ["t"] = ConditionNode.Compare("MovementType", CompareOp.In, "تسوية|عكس إلغاء")
            },
            Sort = ledgerSort,
            Limit = 5000
        };
        x.D.Queries.Add(adjustments); x.Q[adjustments.Name] = adjustments;

        var cancelledDocs = new QueryDef
        {
            Name = "المستندات الملغاة",
            TableId = docs.Id,
            Columns =
            [
                Col("t", "DocNo", "رقم المستند"), Col("t", "DocType", "النوع"), Col("t", "DocDate", "التاريخ"),
                Col("t", "PartyName", "الطرف"), Col("t", "CancelledBy", "ألغاه"), Col("t", "CancelledAt", "وقت الإلغاء"),
                Col("t", "CancelReason", "سبب الإلغاء"), Col("t", "ApprovedBy", "اعتمده")
            ],
            Filters = new Dictionary<string, ConditionNode> { ["t"] = ConditionNode.Compare("State", CompareOp.Equals, StCancelled) },
            Sort = [new QuerySort { Alias = "t", Field = "DocDate" }],
            Limit = 5000
        };
        x.D.Queries.Add(cancelledDocs); x.Q[cancelledDocs.Name] = cancelledDocs;

        // فروقات الجرد: تفاصيل المحاضر المرتبطة برؤوسها وأصنافها بلقطاتها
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
                Col("t", "ItemCode", "كود الصنف"), Col("t", "ItemName", "اسم الصنف"), Col("t", "ItemType", "نوع الصنف"), Col("t", "Unit", "الوحدة"),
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
        void R(string name, string title, string table, string columns, ConditionNode? filter = null, string? sort = null, string? group = null, bool landscape = false, string? subtitle = null, bool grandTotals = false, List<string>? signatures = null, string? header = null, string? footer = null)
        {
            var t = x[table];
            var r = new ReportDef
            {
                Name = name, Title = title, Subtitle = subtitle, TableId = t.Id, Filter = filter, GroupBy = group, Landscape = landscape,
                RightToLeft = true, ShowGrandTotals = grandTotals,
                Signatures = signatures ?? ["أمين المخزن", "المراجع", "المعتمد"],
                HeaderText = header, FooterText = footer
            };
            foreach (var c in columns.Split(','))
            {
                var path = c.Trim();
                var header2 = path.Contains('.')
                    ? x.F(path.Split('.')[0] == "DocumentId" ? Docs : path.Split('.')[0], path.Split('.')[1]).DisplayName
                    : t.Field(path)?.DisplayName ?? path;
                r.Columns.Add(new ReportColumn { Path = path, Header = header2 });
            }
            if (sort is not null) foreach (var p in sort.Split(',')) r.Sort.Add(new SortSpec { Path = p.TrimStart('-'), Descending = p.StartsWith('-') });
            x.D.Reports.Add(r);
        }

        const string declaration = "نشهد بصحة صرف المواد الموضحة أعلاه إلى الجهة المستلمة، وأن الكميات مطابقة للمستندات، والله ولي التوفيق.";

        R("RptStockStatement", "المخزون الحالي", Movements, "ItemCode,ItemName,ItemType,Unit,Quantity,SignedQty,MovementType",
            sort: "ItemCode,MovementDate", group: "Item", landscape: true,
            subtitle: "الرصيد = مجموع الأثر الموقع لكل حركات الصنف (أصلية + عكسية). لا تُجمع كميات وحدات مختلفة في إجمالي واحد عام.");

        R("RptLedger", "دفتر حركات المخزون", Movements, "MovementNumber,MovementDate,MovementType,ItemCode,ItemName,Unit,Quantity,SignedQty,DocumentNo,PartyName,IsReversal,RecordedBy,Notes",
            sort: "MovementDate,MovementNumber", landscape: true,
            subtitle: "كل الحركات زمنيًا بما فيها العكسية (تظهر بحالتها ويُحتسب أثرها مع الأصلية).");

        R("RptInboundBySupplier", "الوارد حسب المورد", Movements, "MovementDate,MovementNumber,ItemCode,ItemName,Unit,Quantity,DocumentNo,PartyName",
            ConditionNode.Compare("MovementType", CompareOp.Equals, "وارد"), "PartyName,MovementDate", group: "PartyName", landscape: true);

        R("RptOutboundByEntity", "الصادر حسب الجهة", Movements, "MovementDate,MovementNumber,ItemCode,ItemName,Unit,Quantity,DocumentNo,PartyName",
            ConditionNode.Compare("MovementType", CompareOp.Equals, "صادر"), "PartyName,MovementDate", group: "PartyName", landscape: true);

        R("RptAdjustments", "التسويات والحركات العكسية", Movements, "MovementDate,MovementNumber,MovementType,ItemCode,ItemName,Unit,SignedQty,DocumentNo,PartyName,OriginalMovementId",
            ConditionNode.Compare("MovementType", CompareOp.In, "تسوية|عكس إلغاء"), "MovementDate", landscape: true,
            subtitle: "فروقات الجرد المعتمدة والحركات العكسية من إلغاء المستندات، بأثرها الموقع كاملًا.");

        R("RptCancelledDocs", "المستندات الملغاة", Docs, "DocNo,DocType,DocDate,PartyName,ApprovedBy,CancelledBy,CancelledAt,CancelReason",
            ConditionNode.Compare("State", CompareOp.Equals, StCancelled), "DocDate", landscape: true,
            subtitle: "المستندات الملغاة بحركاتها العكسية وسبب الإلغاء ومستخدمه ووقته — لا تُعرض كمعتمدة.");

        R("RptStocktakeDiffs", "فروقات الجرد", StocktakeLines, "ItemCode,ItemName,ItemType,Unit,BookQty,ActualQty,DiffQty,Reason",
            ConditionNode.Compare("ActualQty", CompareOp.IsNotEmpty, ""), "ItemCode", landscape: true,
            subtitle: "الفرق = الفعلي − الدفتري وقت الالتقاط، للأسطر المُدخلة فعليًا فقط (الفارغ لم يُجرد).");

        // سندات الصرف: حركات الصادر الأصلية بلقطات مستندها (رقم/تاريخ/طرف)، مصنفة بالمستند،
        // صيغ عرض رسمية لسند الصادر نفسه دون أي حركة إضافية. النسخة الملغاة من الحركات العكسية الموسومة.
        List<string> voucherSigs = ["إعداد", "أمين المخزن", "رئيس القسم", "المعتمد", "المستلم"];
        R("RptIssueVoucher", "سند صرف", Movements,
            "DocumentNo,MovementDate,PartyName,ItemCode,ItemName,ItemType,Unit,Quantity,Notes",
            ConditionNode.Compare("MovementType", CompareOp.Equals, "صادر"),
            "DocumentNo,ItemCode", group: "DocumentId", landscape: false,
            subtitle: "سند صرف رسمي — كل مجموعة برقم سند صرفها، بلا أي أثر إضافي على المخزون.",
            signatures: voucherSigs,
            header: "نظام حسين الجديد — سند صرف مخزون",
            footer: declaration);

        R("RptIssueVoucherCancelled", "سند صرف ملغى (حركات عكسية)", Movements,
            "DocumentNo,MovementDate,PartyName,ItemCode,ItemName,ItemType,Unit,Quantity,OriginalMovementId,Notes",
            ConditionNode.Compare("MovementType", CompareOp.Equals, "عكس إلغاء"),
            "DocumentNo,ItemCode", group: "DocumentId", landscape: false,
            subtitle: "ملغى — الحركات العكسية الناتجة عن إلغاء مستندات (بأرقام مستنداتها الأصلية)؛ السندات الملغاة لا يُعتمد بها.",
            signatures: voucherSigs,
            header: "نظام حسين الجديد — سند صرف مخزون (ملغى)",
            footer: declaration);
    }

    // ================================================================== rules
    private static void Rules(Ctx x)
    {
        var items = x[Items]; var docs = x[Docs]; var lines = x[DocLines]; var mv = x[Movements];
        var stk = x[Stocktakes]; var stkLines = x[StocktakeLines];

        void AddRule(string name, string description, TableDef t, RuleTrigger[] triggers, int priority, params RuleBranch[] branches) =>
            x.D.Rules.Add(new RuleDef { Name = name, Description = description, TableId = t.Id, Triggers = [.. triggers], Priority = priority, Branches = [.. branches] });
        RuleBranch Br(string? condition, params RuleEffect[] effects) => new() { Condition = condition is null ? null : ConditionNode.Expr(condition), Effects = [.. effects] };
        RuleEffect Block(string message) => new() { Type = RuleEffectType.BlockSave, Message = message };
        RuleEffect SetV(FieldDef f, string value) => new() { Type = RuleEffectType.SetValue, Target = f.Id, Value = value };

        // ---- الأصناف
        AddRule("ختم آخر تعديل (صنف)", "BeforeSave: ختم «تاريخ آخر تعديل» عند كل حفظ لبطاقة الصنف.", items,
            [RuleTrigger.BeforeSave], 1,
            Br(null, SetV(x.F(Items, "UpdatedAt"), "=NOW()")));

        AddRule("منع إلغاء تنشيط صنف له رصيد غير صفري", "BeforeSave: لا يُعطَّل صنف رصيده الذاكري غير صفري (يُصفَّر أولًا بحركة مشروعة).",
            items, [RuleTrigger.BeforeSave], 2,
            Br("NOT(IsActive) AND COALESCE(BalanceCache,0)<>0",
                Block("لا يمكن تعطيل هذا الصنف ورصيده غير صفري. صفّر الرصيد بحركة مشروعة أولًا ثم عطّله.")));

        // ---- المستندات
        AddRule("ختم آخر تعديل (مستند)", "BeforeSave: ختم «تاريخ آخر تعديل» عند كل حفظ للمستند.", docs,
            [RuleTrigger.BeforeSave], 1,
            Br(null, SetV(x.F(Docs, "UpdatedAt"), "=NOW()")));

        AddRule("اشتراطات الاعتماد حسب النوع", "BeforeSave: المعتمد واردًا يحتاج موردًا، والمعتمد صادرًا يحتاج جهة مستلمة.",
            docs, [RuleTrigger.BeforeSave], 2,
            Br("State=\"معتمد\" AND DocType=\"وارد\" AND ISEMPTY(SupplierId)", Block("مستند الوارد المعتمد يحتاج موردًا من سجل الموردين.")),
            Br("State=\"معتمد\" AND DocType=\"صادر\" AND ISEMPTY(EntityId)", Block("مستند الصادر المعتمد يحتاج جهة مستلمة من سجل الجهات.")));

        AddRule("سبب الإلغاء إلزامي", "BeforeSave: لا حالة «ملغى» بلا سبب.", docs,
            [RuleTrigger.BeforeSave], 3,
            Br("State=\"ملغى\" AND ISEMPTY(CancelReason)", Block("إلغاء المستند يحتاج سببًا واضحًا في حقل «سبب الإلغاء».")));

        AddRule("حقول الطرف حسب نوع المستند", "FormLoad/FieldChange: الوارد يُظهر المورد ويخفي حقول الصرف؛ الصادر العكس؛ الافتتاحي يُظهر المصدر فقط؛ التسوية تخفي الكل.",
            docs, [RuleTrigger.FormLoad, RuleTrigger.FieldChange], 4,
            BrCondField(x, Docs, "\"وارد\"", ["SupplierId", "ReferenceType", "ReferenceNo"], ["EntityId", "Department", "ReceiverEmployee", "StoreKeeper", "SourceNote"]),
            BrCondField(x, Docs, "\"صادر\"", ["EntityId", "Department", "ReceiverEmployee", "StoreKeeper", "Reason", "ReferenceType", "ReferenceNo"], ["SupplierId", "SourceNote"]),
            BrCondField(x, Docs, "\"رصيد افتتاحي\"", ["SourceNote"], ["SupplierId", "EntityId", "Department", "ReceiverEmployee", "StoreKeeper", "ReferenceType", "ReferenceNo"]));

        AddRule("تنقية الطرف غير المناسب عند تبديل النوع", "FieldChange+BeforeSave: الوارد يمسح الجهة المستلمة، والصادر يمسح المورد، فلا يُحفظ مستند متناقض.",
            docs, [RuleTrigger.FieldChange, RuleTrigger.BeforeSave], 5,
            new RuleBranch { Condition = ConditionNode.Compare("DocType", CompareOp.Equals, DocIn), Effects = [SetV(x.F(Docs, "EntityId"), "")] },
            new RuleBranch { Condition = ConditionNode.Compare("DocType", CompareOp.Equals, DocOut), Effects = [SetV(x.F(Docs, "SupplierId"), "")] });

        // ---- الأسطر
        AddRule("اشتراطات كمية سطر المستند", "BeforeSave: كمية الوارد/الصادر/الافتتاحي أكبر من صفر؛ وكمية التسوية غير صفرية عند وجودها.",
            lines, [RuleTrigger.BeforeSave], 1,
            Br("ISEMPTY(AdjustmentQty) AND LOOKUP(\"DocumentId\",\"DocType\")<>\"تسوية جرد\" AND (ISEMPTY(Quantity) OR Quantity<=0)",
                Block("كمية السطر يجب أن تكون أكبر من صفر في مستندات الوارد والصادر والافتتاحي.")),
            Br("LOOKUP(\"DocumentId\",\"DocType\")=\"تسوية جرد\" AND ISNOTEMPTY(AdjustmentQty) AND AdjustmentQty=0",
                Block("كمية التسوية لا يمكن أن تكون صفرًا — احذف السطر إن لم يوجد فرق.")));

        AddRule("الصنف النشط فقط في الأسطر", "BeforeSave: لا سطر على صنف معطّل (يُعاد التحقق تنفيذيًا عند الاعتماد أيضًا).",
            lines, [RuleTrigger.BeforeSave], 2,
            Br("ISNOTEMPTY(Item) AND NOT(BOOLEAN(LOOKUP(\"Item\",\"IsActive\")))",
                Block("هذا الصنف معطّل ولا يمكن وضعه في مستند جديد. فعّله من بطاقته أو اختر صنفًا نشطًا.")));

        // ---- الحركات (ضمان سلامة الدفتر في كل مسارات الحفظ)
        AddRule("اتساق أثر الحركة ونوعها", "BeforeSave: الأثر صفر ممنوع؛ الافتتاحي والوارد موجبان؛ الصادر سالب؛ الكمية المطلقة مشتقة من الأثر.",
            mv, [RuleTrigger.BeforeSave], 1,
            Br("SignedQty=0", Block("أثر الحركة في الرصيد لا يمكن أن يكون صفرًا.")),
            Br("(MovementType=\"وارد\" OR MovementType=\"افتتاحي\") AND SignedQty<0", Block("أثر حركتي الوارد والافتتاحي يجب أن يكون موجبًا.")),
            Br("MovementType=\"صادر\" AND SignedQty>0", Block("أثر حركة الصادر يجب أن يكون سالبًا.")),
            Br(null, SetV(x.F(Movements, "Quantity"), "=ABS(SignedQty)")));

        AddRule("ختم لقطات الصنف على الحركة", "BeforeSave: تُختم لقطات كود/اسم/نوع/وحدة الصنف من بطاقته الحالية فتبقى الطباعة صحيحة تاريخيًا.",
            mv, [RuleTrigger.BeforeSave], 2,
            Br(null,
                SetV(x.F(Movements, "ItemCode"), "=LOOKUP(\"Item\",\"Code\")"),
                SetV(x.F(Movements, "ItemName"), "=LOOKUP(\"Item\",\"Name\")"),
                SetV(x.F(Movements, "ItemType"), "=LOOKUP(\"Item\",\"Category\")"),
                SetV(x.F(Movements, "Unit"), "=LOOKUP(\"Item\",\"Unit\")")));

        AddRule("ختم آخر تعديل (حركة)", "BeforeSave: ختم «تاريخ آخر تعديل» عند كل حفظ.", mv,
            [RuleTrigger.BeforeSave], 3,
            Br(null, SetV(x.F(Movements, "UpdatedAt"), "=NOW()")));

        // ---- الجرد
        AddRule("ختم آخر تعديل (محضر)", "BeforeSave: ختم «تاريخ آخر تعديل» عند كل حفظ للمحضر.", stk,
            [RuleTrigger.BeforeSave], 1,
            Br(null, SetV(x.F(Stocktakes, "UpdatedAt"), "=NOW()")));

        AddRule("حساب فرق الجرد ومنع السالب", "BeforeSave: الفرق = الفعلي − الدفتري عند إدخال الفعلي (وفارغ قبله)؛ الفعلي لا يكون سالبًا.",
            stkLines, [RuleTrigger.BeforeSave], 1,
            Br("ISNOTEMPTY(ActualQty) AND ActualQty<0", Block("الكمية الفعلية لا يمكن أن تكون سالبة.")),
            Br(null, SetV(x.F(StocktakeLines, "DiffQty"), "=IF(ISNOTEMPTY(ActualQty),ActualQty-BookQty,0)")));

        AddRule("ختم لقطات الصنف على سطر الجرد", "BeforeSave: تُختم لقطات الصنف من بطاقته عند الحفظ.",
            stkLines, [RuleTrigger.BeforeSave], 2,
            Br(null,
                SetV(x.F(StocktakeLines, "ItemCode"), "=LOOKUP(\"Item\",\"Code\")"),
                SetV(x.F(StocktakeLines, "ItemName"), "=LOOKUP(\"Item\",\"Name\")"),
                SetV(x.F(StocktakeLines, "ItemType"), "=LOOKUP(\"Item\",\"Category\")"),
                SetV(x.F(StocktakeLines, "Unit"), "=LOOKUP(\"Item\",\"Unit\")")));
    }

    private static RuleBranch BrCondField(Ctx x, string table, string typeExpr, string[] show, string[] hide)
    {
        var effects = new List<RuleEffect>();
        foreach (var f in show) effects.Add(new RuleEffect { Type = RuleEffectType.Show, Target = x.F(table, f).Id });
        foreach (var f in hide) effects.Add(new RuleEffect { Type = RuleEffectType.Hide, Target = x.F(table, f).Id });
        return new RuleBranch { Condition = ConditionNode.Expr($"DocType={typeExpr}"), Effects = effects };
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

    private static ActionStep OpAction(string opKey, Ctx x, params (string K, string V)[] extra)
    {
        var ps = new List<(string, string)> { ("OperationId", x.Ops[opKey].OperationId), ("Refresh", "true"), ("ShowResult", "true") };
        ps.AddRange(extra);
        return A(ActionType.RunComplexOperation, [.. ps]);
    }

    // ================================================================== screens
    private static Dictionary<string, ScreenDef> Screens(Ctx x, FormSet forms)
    {
        var sc = new Dictionary<string, ScreenDef>();
        sc["dashboard"] = DashboardScreen(x, forms);
        sc["items"] = ItemsScreen(x, forms);
        sc["stock"] = StockScreen(x);
        sc["docs"] = DocumentsScreen(x, forms);
        sc["stocktake"] = StocktakeScreen(x, forms);
        sc["parties"] = PartiesScreen(x, forms);
        sc["reports"] = ReportsScreen(x);
        sc["settings"] = SettingsScreen(x, forms.ByTable[Settings]);
        return sc;
    }

    private static ScreenDef DashboardScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "DashboardScreen", "الرئيسية", "📊");
        s.Components.Add(Title("لوحة نظام حسين الجديد — مؤشرات حقيقية من الدفتر"));
        double kx = 20;
        s.Components.Add(Kpi("kpiItems", kx, 60, "أصناف نشطة", x[Items], AggregateKind.Count, null,
            ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "📦")); kx += 292;
        s.Components.Add(Kpi("kpiDrafts", kx, 60, "مستندات مسودة", x[Docs], AggregateKind.Count, null,
            ConditionNode.Compare("State", CompareOp.Equals, StDraft), "🧾")); kx += 292;
        s.Components.Add(Kpi("kpiCounts", kx, 60, "محاضر قيد الجرد", x[Stocktakes], AggregateKind.Count, null,
            ConditionNode.Compare("State", CompareOp.Equals, StCounting), "🔎")); kx += 292;
        s.Components.Add(Kpi("kpiMoves", kx, 60, "إجمالي الحركات", x[Movements], AggregateKind.Count, null, null, "📜"));

        s.Components.Add(QueryGrid("gridLow", "أصناف منخفضة الرصيد", x.Q["أصناف منخفضة الرصيد"], 20, 190, 570, 180));
        s.Components.Add(QueryGrid("gridZero", "أصناف نافدة (رصيد صفري)", x.Q["أصناف نافدة"], 610, 190, 570, 180));
        s.Components.Add(QueryGrid("gridNeg", "أصناف ذات رصيد سالب", x.Q["أصناف ذات رصيد سالب"], 20, 384, 570, 180));
        s.Components.Add(QueryGrid("gridLedger", "آخر حركات الدفتر", x.Q["دفتر الحركات"], 610, 384, 570, 180));

        double bx = 20; const double by = 580;
        void Nav(string name, string text, string key, double w = 190)
        {
            var b = Btn(name, bx, by, w, text, A(ActionType.OpenScreen, ("ScreenId", "")));
            b.Events["Click"] = [A(ActionType.OpenScreen, ("ScreenId", "__" + key))];
            bx += w + 8; s.Components.Add(b);
        }
        Nav("btnGoItems", "📦 المخزون والأصناف", "items");
        Nav("btnGoDocs", "🧾 مركز العمليات", "docs");
        Nav("btnGoStocktake", "🔎 الجرد", "stocktake");
        Nav("btnGoParties", "🤝 الأطراف", "parties");
        Nav("btnGoReports", "📊 التقارير والبحث", "reports");
        Nav("btnGoSettings", "🛠 الإعدادات", "settings");
        s.Height = 660;
        Z(s);
        return s;
    }

    private static ScreenDef ItemsScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "ItemsScreen", "المخزون والأصناف", "📦");
        s.Components.Add(Title("المخزون والأصناف — بطاقة صنف بكود فريد ورصيد مشتق من الدفتر"));
        s.Components.Add(Grid("gridItems", x[Items], forms.Item, 20, 60, 1160, 300,
            columns: "Code,Name,Category,Unit,Barcode,BalanceCache,MinQty,StoragePlace,IsActive"));
        s.Components.Add(Hint("lblSimilar", 372,
            "تنبيه: يجوز تشابه أسماء الأصناف — كل صنف مُعرّف بكوده الفريد (ITM-####) ومعرّفه الداخلي، ولا تُدمج أرصدة المتشابهات أبدًا. ابحث بالكود أو الاسم أو النوع أو الوحدة أو الباركود من شريط الشبكة، وتحقق قبل إضافة اسم مشابه من عدم وجوده. «الرصيد (ذاكرة)» محسوب من الدفتر داخل معاملات الاعتماد؛ الحقيقة للدفتر."));
        s.Components.Add(QueryGrid("gridLow", "منخفضة الرصيد", x.Q["أصناف منخفضة الرصيد"], 20, 432, 570, 170));
        s.Components.Add(QueryGrid("gridZero", "نافدة", x.Q["أصناف نافدة"], 610, 432, 570, 170));
        s.Components.Add(QueryGrid("gridNeg", "ذات رصيد سالب", x.Q["أصناف ذات رصيد سالب"], 20, 616, 570, 170));
        s.Components.Add(QueryGrid("gridInactive", "غير النشطة", x.Q["أصناف غير نشطة"], 610, 616, 570, 170));
        s.Height = 810;
        Z(s);
        return s;
    }

    private static ScreenDef StockScreen(Ctx x)
    {
        var s = Screen(x, "StockScreen", "المخزون الحالي", "∑");
        s.Components.Add(Title("المخزون الحالي — الرصيد من الدفتر لكل صنف بكوده"));
        s.Components.Add(QueryGrid("gridStock", "المخزون الحالي", x.Q["المخزون الحالي"], 20, 60, 1160, 320));
        s.Components.Add(Hint("lblStock", 392,
            "الرصيد من الدفتر = مجموع الأثر الموقع (افتتاحي + وارد − صادر + تسويات + عكسيات). عمود «الرصيد (ذاكرة)» من بطاقة الصنف للمطابقة؛ عند أي اختلاف فالدفتر هو الحقيقة. التصنيف: سالب < صفر، نافد = صفر، منخفض > صفر ولا يتجاوز الحد الأدنى، متاح أكبر من الحد."));
        s.Components.Add(QueryGrid("gridIn", "إجمالي الوارد", x.Q["إجمالي الوارد"], 20, 452, 570, 190));
        s.Components.Add(QueryGrid("gridOut", "إجمالي الصادر", x.Q["إجمالي الصادر"], 610, 452, 570, 190));
        s.Height = 670;
        Z(s);
        return s;
    }

    private static ScreenDef DocumentsScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "DocumentsScreen", "مركز العمليات", "🧾");
        s.Components.Add(Title("مركز العمليات — مستندات المخزون بأنواعها وحالاتها"));

        double bx = 20; const double by = 58;
        void ActBtn(string name, string text, double w, params ActionStep[] steps)
        {
            s.Components.Add(Btn(name, bx, by, w, text, steps));
            bx += w + 8;
        }
        ActBtn("btnApprove", "✅ اعتماد المستند المحدد", 230,
            OpAction("Approve", x, ("Args", "DocId=$recordId")));
        ActBtn("btnCancel", "⛔ إلغاء المستند المحدد", 230,
            OpAction("Cancel", x, ("Args", "DocId=$recordId\nCancelReason=[CancelReason]")));
        ActBtn("btnPrintVoucher", "🖨 طباعة سندات الصرف", 220,
            A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == "RptIssueVoucher").Id)));

        s.Components.Add(Hint("lblOps", 104,
            "سير العمل: أنشئ المستند وحرّر سطوره في شبكة «تفاصيل المستندات» داخل البطاقة ثم احفظه مسودة، حدّده هنا ثم اضغط «اعتماد المستند المحدد» (تُعاد كل التحققات من القاعدة داخل العملية). للإلغاء: اكتب «سبب الإلغاء» في بطاقة المستند المعتمد واحفظه، ثم حدّده واضغط «إلغاء المستند المحدد» — تُنشأ حركات عكسية ولا يُحذف شيء."));

        double gy = 160;
        void DocGrid(string name, string title, string type)
        {
            var g = Grid(name, x[Docs], forms.Doc, 20, gy, 1160, 150,
                ConditionNode.Compare("DocType", CompareOp.Equals, type),
                "DocNo,State,DocDate,PartyName,CreatedBy,ApprovedBy,CancelledBy,CancelReason");
            g.Text = title;
            s.Components.Add(g);
            gy += 162;
        }
        DocGrid("gridIn", "سندات الوارد", DocIn);
        DocGrid("gridOut", "سندات الصادر", DocOut);
        DocGrid("gridOpen", "أرصدة افتتاحية", DocOpen);
        DocGrid("gridAdj", "تسويات الجرد", DocAdj);
        s.Height = 840;
        Z(s);
        return s;
    }

    private static ScreenDef StocktakeScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "StocktakeScreen", "الجرد", "🔎");
        s.Components.Add(Title("الجرد — محاضر الجرد والتسويات"));

        double bx = 20; const double by = 58;
        void ActBtn(string name, string text, double w, params ActionStep[] steps)
        {
            s.Components.Add(Btn(name, bx, by, w, text, steps));
            bx += w + 8;
        }
        ActBtn("btnCapture", "📷 التقاط الدفتري للمحضر المحدد", 280,
            OpAction("Capture", x, ("Args", "StocktakeId=$recordId")));
        ActBtn("btnAdopt", "✅ اعتماد تسوية المحضر المحدد", 280,
            OpAction("Adopt", x, ("Args", "StocktakeId=$recordId")));

        s.Components.Add(Hint("lblStk", 104,
            "الخطوات: أنشئ المحضر وحدّد نطاقه، حدّده واضغط «التقاط الدفتري» (يُوثّق وقت الالتقاط)، حرّر «الكمية الفعلية المعدودة» في شبكة التفاصيل داخل البطاقة (الفارغ = لم يُجرد)، اكتب سبب كل فرق، ثم «اعتماد تسوية المحضر المحدد». أي حركة لصنف مجرد بعد الالتقاط توقف الاعتماد حتى إعادة المراجعة. الحفظ وحده لا يمس الرصيد أبدًا."));
        s.Components.Add(Grid("gridStk", x[Stocktakes], forms.Stocktake, 20, 160, 1160, 300,
            columns: "DocNo,DocDate,State,Scope,CountedBy,CapturedAt,ApprovedAt,AdjustmentDocId"));
        s.Components.Add(QueryGrid("gridDiffs", "فروقات الجرد", x.Q["فروقات الجرد"], 20, 476, 1160, 220));
        s.Height = 720;
        Z(s);
        return s;
    }

    private static ScreenDef PartiesScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "PartiesScreen", "الأطراف", "🤝");
        s.Components.Add(Title("الأطراف — الموردون والجهات المستلمة"));
        s.Components.Add(Grid("gridSup", x[Suppliers], forms.ByTable[Suppliers], 20, 60, 570, 300,
            columns: "Code,Name,Phone,ContactPerson,Address,IsActive"));
        s.Components.Add(Grid("gridEnt", x[Entities], forms.ByTable[Entities], 610, 60, 570, 300,
            columns: "Code,Name,EntityType,ContactPerson,Phone,IsActive"));
        s.Components.Add(Hint("lblParties", 372,
            "الاختيار في المستندات من هذين السجلين المعتمدين فقط (لا كتابة حرة). لإضافة طرف أثناء تحرير مستند: احفظ المسودة، أضف الطرف هنا، ثم عد إلى البطاقة واختره — لا تُفقد بياناتك. المورد/الجهة المرتبطان بمستندات لا يُحذفان — عطّلهما بدلًا من الحذف."));
        s.Height = 440;
        Z(s);
        return s;
    }

    private static ScreenDef ReportsScreen(Ctx x)
    {
        var s = Screen(x, "ReportsScreen", "التقارير والبحث", "📊");
        s.Components.Add(Title("التقارير والبحث — من بيانات حقيقية، بفصل الوحدات ووضوح الإلغاءات"));
        s.Components.Add(QueryGrid("gridLedger", "دفتر الحركات (بحث شامل بالكود/الاسم/الرقم/التاريخ)", x.Q["دفتر الحركات"], 20, 60, 1160, 230));
        s.Components.Add(QueryGrid("gridInSup", "الوارد حسب المورد", x.Q["الوارد حسب المورد"], 20, 304, 570, 180));
        s.Components.Add(QueryGrid("gridOutEnt", "الصادر حسب الجهة", x.Q["الصادر حسب الجهة"], 610, 304, 570, 180));
        s.Components.Add(QueryGrid("gridAdj", "تسويات وحركات عكسية", x.Q["تسويات الجرد والحركات العكسية"], 20, 498, 570, 180));
        s.Components.Add(QueryGrid("gridCancelled", "المستندات الملغاة", x.Q["المستندات الملغاة"], 610, 498, 570, 180));
        double bx = 20; const double by = 692;
        void Prn(string name, string text, string report, double w)
        {
            s.Components.Add(Btn(name, bx, by, w, text, A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == report).Id))));
            bx += w + 8;
        }
        Prn("btnPrnVoucher", "🖨 سند الصرف", "RptIssueVoucher", 190);
        Prn("btnPrnVoucherX", "🖨 سند صرف ملغى", "RptIssueVoucherCancelled", 210);
        Prn("btnPrnLedger", "🖨 دفتر الحركات", "RptLedger", 200);
        Prn("btnPrnStock", "🖨 كشف المخزون", "RptStockStatement", 200);
        Prn("btnPrnAdj", "🖨 التسويات", "RptAdjustments", 180);
        s.Height = 750;
        Z(s);
        return s;
    }

    private static ScreenDef SettingsScreen(Ctx x, FormDef form)
    {
        var s = Screen(x, "SettingsScreen", "الإعدادات", "🛠");
        s.Name = "SettingsScreen"; s.Title = "الإعدادات";
        s.Components.Add(Title("إعدادات نظام حسين الجديد"));
        s.Components.Add(Btn("btnBackup", 640, 16, 140, "نسخ احتياطي", A(ActionType.Backup)));
        s.Components.Add(Btn("btnRestore", 790, 16, 150, "استعادة نسخة",
            A(ActionType.Confirm, ("Message", "ستستعيد نسخة احتياطية وتحل محل البيانات الحالية بعد إنشاء نسخة أمان تلقائية. متابعة؟")), A(ActionType.RestoreBackup)));
        var g = Grid("gridSettings", x[Settings], form, 20, 60, 1160, 240,
            columns: "SystemName,OrganizationName,WarehouseName,DefaultMinQty,AllowNegativeStock,PrintDeclaration");
        s.Components.Add(g);
        s.Components.Add(Hint("lblSettings", 314,
            "«السماح بالرصيد السالب» سياسة تنفيذية تطبقها عمليات الاعتماد والإلغاء كلها (الافتراضي: منع). بلا صف إعدادات تُعامَل السياسة كمنع. النسخ الاحتياطي التلقائي كل 24 ساعة من إعدادات النظام، والاستعادة تنشئ نسخة أمان قبل الاستبدال؛ قد تفقد الاستعادة ما حُفظ بعد النسخة المستعادة — سجّل ذلك في سجل التدقيق."));
        s.Height = 380;
        Z(s);
        return s;
    }

    // ================================================================== workflows (notification only)
    private static void Workflows(Ctx x)
    {
        TemplateEnrichment.AddStatusWorkflow(x.D, x[Docs], "State", StApproved,
            "إشعار اعتماد مستند", "اعتُمد المستند {DocNo} ({DocType})");
        TemplateEnrichment.AddStatusWorkflow(x.D, x[Docs], "State", StCancelled,
            "إشعار إلغاء مستند", "أُلغي المستند {DocNo} ({DocType})", "سبب الإلغاء: {CancelReason}");
        TemplateEnrichment.AddStatusWorkflow(x.D, x[Stocktakes], "State", StApproved,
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
        DesignOps.AddNav(d, "المخزون والأصناف", NavTargetType.Screen, sc["items"].Id, "📦");
        DesignOps.AddNav(d, "المخزون الحالي", NavTargetType.Screen, sc["stock"].Id, "∑");
        DesignOps.AddNav(d, "مركز العمليات", NavTargetType.Screen, sc["docs"].Id, "🧾");
        DesignOps.AddNav(d, "الجرد", NavTargetType.Screen, sc["stocktake"].Id, "🔎");
        DesignOps.AddNav(d, "الأطراف", NavTargetType.Screen, sc["parties"].Id, "🤝");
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
        List<string> Ops() => [.. opActions];

        RoleTemplate Role(string name, string description, SystemPermission sys, Dictionary<string, TablePermission> tables, bool withOps, params string[] keys) =>
            new()
            {
                Name = name, Description = description, System = sys, TablesByName = tables,
                Actions = (withOps ? Ops().Concat(keys) : keys).Distinct().ToDictionary(k => k, _ => true)
            };
        void Set(Dictionary<string, TablePermission> t, TablePermission p, params string[] names) { foreach (var n in names) t[n] = p; }

        var manager = All(Full);
        var keeper = All(RO);
        Set(keeper, RW, Items, Suppliers, Entities, Docs, DocLines, Stocktakes, StocktakeLines);
        Set(keeper, RW, Movements); // إضافة/تعديل للعمليات فقط (لا حذف) — الشاشة للقراءة
        var reporter = All(RO);
        var reader = All(RO);
        Set(reader, RO, Settings);

        return
        [
            Role("مدير النظام", "إدارة كل بيانات النظام وإعداداته والنسخ الاحتياطي والاستعادة داخل هذا النظام فقط؛ اعتماد وإلغاء المستندات وتسويات الجرد.",
                SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup | SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks | SystemPermission.DesignReports | SystemPermission.ManageReports,
                manager, true, "husseinnew:ops"),
            Role("أمين المخزن", "إدارة الأصناف والأطراف والمستندات والجرد، واعتماد وإلغاء المستندات وتسويات الجرد عبر العمليات المنشورة، دون تغيير الإعدادات.",
                SystemPermission.Run | SystemPermission.ManageTasks, keeper, true, "husseinnew:ops"),
            Role("مسؤول تقارير", "عرض وبحث وتقارير وطباعة وتصدير دون أي تعديل أو اعتماد.",
                SystemPermission.Run | SystemPermission.ManageTasks, reporter, false),
            Role("قارئ", "عرض المصرَّح له فقط دون تعديل.",
                SystemPermission.Run, reader, false),
        ];
    }
}
