using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Importable template «مخزن حسين» (Product ID: HusseinWarehouse) — a professional single-warehouse
/// inventory system for HudHud360, built from scratch on the platform's real engines (tables → SQLite,
/// one unified movement card, rules, queries, reports, RBAC) plus the derived-stock guard.
/// Structure only — no demo or operational data is inserted.
///
/// Design principles (spec):
///  • An item is defined ONCE (items table); movements reference it by a REQUIRED relation and carry
///    stamped snapshots (code/name/type/unit), so the user never re-types item data per movement.
///    Duplicate items are prevented by a UNIQUE index on (Name, ItemType, Unit).
///  • ONE unified movement screen and ONE movement card adapt to the movement Type (وارد/صادر is the
///    first field): show/hide rules toggle المورد/الجهة المستلمة, a purge rule clears the stale party
///    text when the type changes, and validation re-runs per type.
///  • Movements are the single source of truth. Per-item totals are stored rule-computed effect
///    fields (InEffect/OutEffect/BalanceEffect) that are ZERO for cancelled movements, so the stock
///    statement (exactly six columns: اسم الصنف/نوع الصنف/الوحدة/إجمالي الوارد/إجمالي الصادر/
///    الكمية المتبقية) is a single one-row-per-item LEFT JOIN aggregate:
///        الكمية المتبقية = إجمالي الوارد − إجمالي الصادر
///    Cancellation is a status (حالة الحركة = ملغاة) preserved in history and excluded from every
///    total; the guard reads EffectiveQuantity (0 when cancelled) via DerivedStockDef.QuantityField,
///    so cancelled rows stay out of the negative-balance recomputation too.
///  • Negative balances are policy-controlled from the settings table (default: forbidden, including
///    historically, enforced transactionally by the derived-stock guard on every write path).
/// </summary>
public static class HusseinWarehouseTemplate
{
    public const string Id = "HusseinWarehouse";
    public const string Name = "مخزن حسين";
    public const string SystemName = "مخزن حسين";

    private const string Items = "Items", Movement = "StockMovements",
        Settings = "InventorySettings", OperationLog = "OperationLog";
    private const string TypeIn = "وارد", TypeOut = "صادر";
    private const string StatusActive = "نشطة", StatusCancelled = "ملغاة";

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
            Name = "مخزن حسين", IsDark = true, Primary = "#9A3412", Accent = "#0F766E",
            Background = "#100F0D", Surface = "#1A1714", Text = "#F5F5F5", MutedText = "#A7A9AD",
            Border = "#454A55", InputBackground = "#242019", InputBorder = "#454A55"
        };
        d.Settings.RightToLeft = true;
        d.Settings.Language = "ar";
        d.Settings.RequireDeleteReason = true;      // إعدادات النظام: مطالبة بسبب الحذف
        d.Settings.DateFormat = "yyyy/MM/dd";
        d.Settings.AutoBackupHours = 24;             // نسخ احتياطي تلقائي كل 24 ساعة
        d.Settings.BackupRetention = 5;
        d.Tasks = new TaskSettings                   // إعدادات المهام (تظهر في المهام والإشعارات)
        {
            Statuses = ["جديدة", "قيد المتابعة", "منجزة", "ملغاة"],
            Priorities = ["منخفضة", "متوسطة", "عالية", "عاجلة"],
            CompletedStatus = "منجزة"
        };
        // الرصيد المشتق: الحارس يقرأ EffectiveQuantity (صفر للملغاة) فيستبعد الملغاة من إعادة الحساب
        // الأمنية، بينما تبقى صفوفها في السجل التاريخي. المنع الافتراضي تاريخيًا أيضًا.
        d.DerivedStock = new DerivedStockDef { Enabled = true, QuantityField = "EffectiveQuantity" };
        Tables(x);
        Relations(x);
        Tune(x);
        var forms = Forms(x);
        StockOperations(x);   // عمليات تصنيف الحالة والتنبيه (ترتبط بها الاستعلامات واللوحة)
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
            "Code|رقم الصنف|auto(HUS)!;Name|اسم الصنف|text*;ItemType|نوع الصنف|choice(منتج/مادة خام/قطع غيار/مستهلكات/أخرى)*;" +
            "Unit|الوحدة|choice(قطعة/علبة/كرتون/كيلو/لتر/متر/حزمة/طرد)*;Description|وصف الصنف|long;MinStock|الحد الأدنى|dec;" +
            "IsActive|نشط|bool;CreatedAt|تاريخ الإنشاء|datetime;UpdatedAt|تاريخ آخر تعديل|datetime;Notes|ملاحظات|long",
            "سجل مركزي للأصناف: يُعرَّف كل صنف مرة واحدة فقط وتُجلب بياناته تلقائيًا في كل حركة ومخزون وتقرير. رقم الصنف تلقائي فريد. يُمنع تكرار الصنف نفسه (الاسم + النوع + الوحدة) بفهرس فريد مركّب. «الحد الأدنى» يُفعّل تنبيهات الانخفاض في اللوحة. تعطيل الصنف يمنع استخدامه في حركات جديدة ويبقيه ظاهرًا في التاريخ. حذف صنف مرتبط بحركات ممنوع — عطّله بدلًا من حذفه. الرصيد لا يُخزَّن هنا: يُشتق من الحركات.");
        Table(x, Movement, "حركات المخزون", "↔",
            "MovementNumber|رقم الحركة|auto(MOV)!;Type|نوع الحركة|choice(وارد/صادر)*;Status|حالة الحركة|choice(نشطة/ملغاة);MovementDate|تاريخ الحركة|date*;" +
            "ItemCodeSnapshot|رقم الصنف|text;ItemNameSnapshot|اسم الصنف|text;ItemTypeSnapshot|نوع الصنف|text;UnitSnapshot|الوحدة|text;" +
            "Quantity|الكمية|dec*;EffectiveQuantity|الكمية المؤثرة|dec;BalanceEffect|الأثر في الرصيد|dec;InEffect|الوارد المؤثر|dec;OutEffect|الصادر المؤثر|dec;" +
            "Supplier|المورد|text;Recipient|الجهة المستلمة|text;DocumentNumber|رقم السند|text;Receiver|المستلم|text;CancelReason|سبب الإلغاء|text;Notes|ملاحظة|long;" +
            "CreatedAt|تاريخ الإنشاء|datetime;UpdatedAt|تاريخ آخر تعديل|datetime",
            "بطاقة حركة موحدة واحدة للوارد والصادر يتكيف محتواها مع نوع الحركة (نوع الحركة أول حقل). الصنف إلزامي من سجل الأصناف ولا تُقبل حركة بلا صنف أو لنوعه ووحدته بيانات مخالفة؛ بيانات الصنف تُختم تلقائيًا. الكمية يجب أن تكون أكبر من صفر. الحقول المؤثرة محسوبة بالقواعد (صفر للحركة الملغاة) وهي أساس المخزون والتقارير. الإلغاء بتغيير الحالة إلى «ملغاة» مع سبب: يبقى السجل التاريخي ويخرج من كل الحسابات. الحذف النهائي بسبب إلزامي.");
        Table(x, Settings, "إعدادات المخزن", "🛠",
            "SystemName|اسم النظام|text;WarehouseName|اسم المخزن|text;WarehouseManager|مسؤول المخزن|text;" +
            "DefaultMinStock|الحد الافتراضي للأدنى|dec;DefaultUnit|الوحدة الافتراضية|choice(قطعة/علبة/كرتون/كيلو/لتر/متر/حزمة/طرد);" +
            "AllowNegativeStock|السماح بالرصيد السالب|bool;PrintHeader|ترويسة الطباعة|text;PrintFooter|تذييل الطباعة|text;Notes|ملاحظات|long",
            "سجل إعدادات واحد نشط. «السماح بالرصيد السالب» مفعّل/معطّل فعليًا في المحرك بشكل موحد على كل الشاشات والتقارير: عند التعطيل (الافتراضي) تُرفض أي حركة تجعل رصيد صنف سالبًا في أي نقطة زمنية، مع عرض الأرقام الدقيقة. النسخ الاحتياطي التلقائي كل 24 ساعة من إعدادات النظام، واليدوي من أزرار هذه الشاشة.");
        Table(x, OperationLog, "سجل العمليات", "🛡",
            "Action|الإجراء|text*;TargetTable|الجدول|text;TargetRecord|السجل|text;Details|التفاصيل|long;" +
            "OldValues|القيم السابقة|long;NewValues|القيم الجديدة|long;PerformedBy|المُجري|text;PerformedAt|وقت التنفيذ|datetime",
            "سجل يدوي لعمليات المخزون المهمة. السجل الرسمي الكامل (إضافة/تعديل/تعطيل/إلغاء/حذف/نسخ احتياطي...) محفوظ في سجل تدقيق المنصة تلقائيًا ومحمي من التعديل.");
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
        // كل حركة مرتبطة بصنف واحد إلزاميًا من سجل الأصناف؛ والحذف مقيد حمايةً للتاريخ والأرصدة.
        Rel(x, Items, Movement, "ItemID", "الصنف", required: true);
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
        x.F(Movement, "MovementNumber").Settings.AutoNumberPadding = 6;
        x.F(Movement, "MovementDate").DefaultValue = "=TODAY()";
        x.F(Movement, "Status").DefaultValue = StatusActive;
        x.F(Movement, "CreatedAt").DefaultValue = "=NOW()";
        x.F(Movement, "UpdatedAt").DefaultValue = "=NOW()";
        x.F(Items, "CreatedAt").DefaultValue = "=NOW()";
        x.F(Items, "UpdatedAt").DefaultValue = "=NOW()";
        x.F(Settings, "DefaultMinStock").Settings.Min = 0;
        x.F(Settings, "AllowNegativeStock").DefaultValue = "false"; // الافتراضي: منع الرصيد السالب
        x.F(OperationLog, "PerformedAt").DefaultValue = "=NOW()";

        ReadOnly(x[Movement], "MovementNumber", "ItemCodeSnapshot", "ItemNameSnapshot", "ItemTypeSnapshot", "UnitSnapshot",
            "EffectiveQuantity", "BalanceEffect", "InEffect", "OutEffect", "CreatedAt", "UpdatedAt");
        ReadOnly(x[Items], "Code", "CreatedAt", "UpdatedAt");

        Order(x[Items], "Code", "Name", "ItemType", "Unit", "Description", "MinStock", "IsActive", "CreatedAt", "UpdatedAt", "Notes");
        Order(x[Movement], "MovementNumber", "Type", "Status", "MovementDate", "ItemID", "ItemCodeSnapshot", "ItemNameSnapshot", "ItemTypeSnapshot", "UnitSnapshot",
            "Quantity", "EffectiveQuantity", "BalanceEffect", "InEffect", "OutEffect", "Supplier", "Recipient", "DocumentNumber", "Receiver", "CancelReason", "Notes", "CreatedAt", "UpdatedAt");
        Order(x[Settings], "SystemName", "WarehouseName", "WarehouseManager", "DefaultMinStock", "DefaultUnit", "AllowNegativeStock", "PrintHeader", "PrintFooter", "Notes");
        Order(x[OperationLog], "PerformedAt", "Action", "TargetTable", "TargetRecord", "PerformedBy", "Details", "OldValues", "NewValues");

        x[Items].DisplayFieldId = x.F(Items, "Name").Id;
        x[Movement].DisplayFieldId = x.F(Movement, "MovementNumber").Id;
        x[Settings].DisplayFieldId = x.F(Settings, "WarehouseName").Id;
        x[OperationLog].DisplayFieldId = x.F(OperationLog, "Action").Id;

        IndexDef Ix(string table, bool unique, params string[] fields) => new() { Name = string.Join("_", fields), Unique = unique, FieldIds = fields.Select(f => x.F(table, f).Id).ToList() };
        // منع تكرار الصنف نفسه: الاسم + النوع + الوحدة فريد مركبًا على مستوى قاعدة البيانات
        x[Items].Indexes.Add(Ix(Items, true, "Name", "ItemType", "Unit"));
        x[Items].Indexes.Add(Ix(Items, false, "Code"));
        x[Movement].Indexes.Add(Ix(Movement, false, "ItemID", "MovementDate"));
        x[Movement].Indexes.Add(Ix(Movement, false, "Type", "Status", "MovementDate"));
        x[Movement].Indexes.Add(Ix(Movement, false, "DocumentNumber", "MovementDate"));
        x[Movement].Field("MovementDate")!.Indexed = true;
        x[Movement].Field("MovementNumber")!.Indexed = true;
        x[Items].Field("Code")!.Indexed = true;
    }

    // ================================================================== forms (بطاقة حركة موحدة واحدة)
    private static FormFieldDef FF(Ctx x, string table, string field, string? label = null, bool ro = false, bool hidden = false, string? def = null, int span = 1, bool? required = null) =>
        new() { FieldId = x.F(table, field).Id, Label = label, ReadOnly = ro || x.F(table, field).ReadOnly, Hidden = hidden, DefaultValue = def, ColumnSpan = span, Required = required };

    private static FormDef MovementForm(Ctx x)
    {
        var f = new FormDef { Name = "MovementForm", Title = "بطاقة حركة مخزون", TableId = x[Movement].Id, Width = 680, AllowDrafts = false };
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
        sec.Fields.Add(FF(x, Movement, "Quantity", "الكمية", required: true));
        sec.Fields.Add(FF(x, Movement, "BalanceEffect", "الأثر في الرصيد", ro: true));
        sec.Fields.Add(FF(x, Movement, "Supplier", "المورد"));
        sec.Fields.Add(FF(x, Movement, "Recipient", "الجهة المستلمة"));
        sec.Fields.Add(FF(x, Movement, "DocumentNumber", "رقم السند"));
        sec.Fields.Add(FF(x, Movement, "Receiver", "المستلم"));
        sec.Fields.Add(FF(x, Movement, "CancelReason", "سبب الإلغاء"));
        sec.Fields.Add(FF(x, Movement, "Notes", "ملاحظة", span: 2));
        sec.Fields.Add(FF(x, Movement, "CreatedAt", "تاريخ الإنشاء", ro: true));
        sec.Fields.Add(FF(x, Movement, "UpdatedAt", "تاريخ آخر تعديل", ro: true));
        f.Sections.Add(sec);
        x.D.Forms.Add(f);
        return f;
    }

    private sealed record FormSet(FormDef Item, FormDef Movement, Dictionary<string, FormDef> ByTable);

    private static FormSet Forms(Ctx x)
    {
        var byTable = new Dictionary<string, FormDef>();
        foreach (var name in new[] { Items, Settings, OperationLog })
            byTable[name] = DesignOps.GenerateForm(x.D, x[name]);
        // item card: the item form carries its full movement ledger as a child grid
        byTable[Items].ChildRelationIds = [x.Rel[$"{Movement}.ItemID"].Id];
        byTable[Items].Width = 760;
        byTable[Settings].AllowDrafts = false;
        byTable[OperationLog].AllowDrafts = false;
        return new FormSet(byTable[Items], MovementForm(x), byTable);
    }

    // ================================================================== stock operations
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
                Category = "المخزون",
                Status = OperationStatus.Published,
                MaxRows = 10000, // platform cap (Plan validation: 1-10000); queries limit at 5000 rows
                Variables =
                [
                    // Nullable: aggregate inputs are NULL for items that never moved (LEFT JOIN sums)
                    new() { Name = "Balance", Type = OperationType.Decimal, Scope = OperationScope.Input, Nullable = true },
                    new() { Name = "MinStock", Type = OperationType.Decimal, Scope = OperationScope.Input, Nullable = true }
                ],
                Nodes = [start, ret]
            };
            x.D.ComplexOperations.Add(op);
            x.Ops[key] = op;
            return op;
        }

        Make("StockStatus", "حالة المخزون", "StockStatus",
            "تصنيف حالة مخزون صنف من رصيده وحدّه الأدنى: سالب ← صفري ← منخفض ← متوفر.",
            "IF(COALESCE([Balance],0)<0,\"رصيد سالب\",IF(COALESCE([Balance],0)=0,\"رصيد صفري\",IF(COALESCE([Balance],0)<=COALESCE([MinStock],0),\"منخفض\",\"متوفر\")))",
            "الحالة");
        Make("IsLow", "صنف منخفض الرصيد؟", "IsLowStock",
            "مرشح تنبيه اللوحة: رصيد موجب لا يتجاوز الحد الأدنى للمخزون.",
            "COALESCE([Balance],0)>0 AND COALESCE([Balance],0)<=COALESCE([MinStock],0)", "النتيجة");
        Make("IsZero", "صنف ذو رصيد صفري؟", "IsZeroBalance",
            "مرشح تنبيه اللوحة: الرصيد صفر تمامًا.",
            "COALESCE([Balance],0)=0", "النتيجة");
        Make("IsNegative", "صنف ذو رصيد سالب؟", "IsNegativeBalance",
            "مرشح تنبيه اللوحة: الرصيد سالب (يظهر عند السماح بالرصيد السالب من الإعدادات).",
            "COALESCE([Balance],0)<0", "النتيجة");
    }

    // ================================================================== queries
    private static void Queries(Ctx x)
    {
        var items = x[Items]; var mv = x[Movement];
        QueryColumn Grp(string alias, string field, string caption) => new() { Alias = alias, Field = field, GroupBy = true, Caption = caption };
        QueryColumn Agg(string alias, string field, QueryAggregate agg, string caption) => new() { Alias = alias, Field = field, Aggregate = agg, Caption = caption };
        QueryJoin LeftJoin() => new() { Alias = "m", TableId = mv.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Movement}.ItemID"].ForeignKeyFieldId!, Kind = JoinKind.Left };
        var active = ConditionNode.Compare("Status", CompareOp.Equals, StatusActive);

        // المخزون الحالي: ستة أعمدة دقيقة بالترتيب المطلوب، صف واحد لكل صنف (حتى بلا حركات)
        var statement = new QueryDef
        {
            Name = "المخزون الحالي",
            TableId = items.Id,
            Joins = [LeftJoin()],
            Columns =
            [
                Grp("t", "Name", "اسم الصنف"),
                Grp("t", "ItemType", "نوع الصنف"),
                Grp("t", "Unit", "الوحدة"),
                Agg("m", "InEffect", QueryAggregate.Sum, "إجمالي الوارد"),
                Agg("m", "OutEffect", QueryAggregate.Sum, "إجمالي الصادر"),
                Agg("m", "BalanceEffect", QueryAggregate.Sum, "الكمية المتبقية")
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Name" }],
            Limit = 5000
        };
        x.D.Queries.Add(statement);
        x.Q[statement.Name] = statement;

        // per-direction totals (active movements only): total + count + last date per item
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
            Filters = new Dictionary<string, ConditionNode>
            {
                ["m"] = ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, type), active)
            },
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(Totals("إجمالي الوارد للصنف", TypeIn, "إجمالي الوارد"));
        x.D.Queries.Add(Totals("إجمالي الصادر للصنف", TypeOut, "إجمالي الصادر"));

        // alert lists: rows classified by boolean operations over the derived balance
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
                    Grp("t", "ItemType", "نوع الصنف"),
                    Grp("t", "Unit", "الوحدة"),
                    Grp("t", "MinStock", "الحد الأدنى"),
                    Agg("m", "BalanceEffect", QueryAggregate.Sum, "الكمية المتبقية")
                ],
                Sort = [new QuerySort { Alias = "t", Field = "Code" }],
                Limit = 5000
            };
            x.D.Queries.Add(q);
            x.Q[name] = q;
        }
        Alert("أصناف منخفضة الرصيد", "IsLow");
        Alert("أصناف ذات رصيد صفري", "IsZero");
        Alert("أصناف ذات رصيد سالب", "IsNegative");

        // سجل حركة الصنف: كل حركات صنف زمنيًا (بما فيها الملغاة بحالتها)
        var hist = new QueryDef
        {
            Name = "سجل حركة الصنف",
            TableId = mv.Id,
            Columns =
            [
                new() { Alias = "t", Field = "MovementNumber", Caption = "رقم الحركة" },
                new() { Alias = "t", Field = "MovementDate", Caption = "تاريخ الحركة" },
                new() { Alias = "t", Field = "Type", Caption = "نوع الحركة" },
                new() { Alias = "t", Field = "Status", Caption = "حالة الحركة" },
                new() { Alias = "t", Field = "ItemNameSnapshot", Caption = "اسم الصنف" },
                new() { Alias = "t", Field = "ItemTypeSnapshot", Caption = "نوع الصنف" },
                new() { Alias = "t", Field = "UnitSnapshot", Caption = "الوحدة" },
                new() { Alias = "t", Field = "Quantity", Caption = "الكمية" },
                new() { Alias = "t", Field = "BalanceEffect", Caption = "الأثر في الرصيد" },
                new() { Alias = "t", Field = "Supplier", Caption = "المورد" },
                new() { Alias = "t", Field = "Recipient", Caption = "الجهة المستلمة" },
                new() { Alias = "t", Field = "DocumentNumber", Caption = "رقم السند" },
                new() { Alias = "t", Field = "Receiver", Caption = "المستلم" },
                new() { Alias = "t", Field = "Notes", Caption = "ملاحظة" }
            ],
            Sort =
            [
                new QuerySort { Alias = "t", Field = "MovementDate" },
                new QuerySort { Alias = "t", Field = "MovementNumber" }
            ],
            Limit = 5000
        };
        x.D.Queries.Add(hist);

        QueryDef Grouped(string name, string type, string groupField, string groupCaption, string sumCaption, bool sortByCountDesc = false)
        {
            return new QueryDef
            {
                Name = name,
                TableId = mv.Id,
                Columns =
                [
                    Grp("t", groupField, groupCaption),
                    Agg("t", "Quantity", QueryAggregate.Sum, sumCaption),
                    Agg("t", "MovementNumber", QueryAggregate.Count, "عدد الحركات")
                ],
                Filters = new Dictionary<string, ConditionNode>
                {
                    ["t"] = ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, type), active)
                },
                Sort = [sortByCountDesc
                    ? new QuerySort { Alias = "t", Field = "MovementNumber", Descending = true }
                    : new QuerySort { Alias = "t", Field = groupField }],
                Limit = 5000
            };
        }
        x.D.Queries.Add(Grouped("الوارد حسب المورد", TypeIn, "Supplier", "المورد", "إجمالي الوارد"));
        x.D.Queries.Add(Grouped("الصادر حسب الجهة المستلمة", TypeOut, "Recipient", "الجهة المستلمة", "إجمالي الصادر"));

        // الأكثر حركة: items by active-movement count (descending)
        var topMoved = new QueryDef
        {
            Name = "الأصناف الأكثر حركة",
            TableId = mv.Id,
            Columns =
            [
                Grp("t", "ItemNameSnapshot", "اسم الصنف"),
                Agg("t", "MovementNumber", QueryAggregate.Count, "عدد الحركات"),
                Agg("t", "InEffect", QueryAggregate.Sum, "إجمالي الوارد"),
                Agg("t", "OutEffect", QueryAggregate.Sum, "إجمالي الصادر")
            ],
            Filters = new Dictionary<string, ConditionNode> { ["t"] = active },
            // NOTE: sorting by the count aggregate field orders by raw values, so sort by name (deterministic)
            Sort = [new QuerySort { Alias = "t", Field = "ItemNameSnapshot" }],
            Limit = 50
        };
        x.D.Queries.Add(topMoved);
        x.Q[topMoved.Name] = topMoved; // referenced by the dashboard grid

        // daily totals (active movements)
        var daily = new QueryDef
        {
            Name = "إجمالي الحركات اليومية",
            TableId = mv.Id,
            Columns =
            [
                Grp("t", "MovementDate", "التاريخ"),
                Agg("t", "InEffect", QueryAggregate.Sum, "الوارد"),
                Agg("t", "OutEffect", QueryAggregate.Sum, "الصادر"),
                Agg("t", "MovementNumber", QueryAggregate.Count, "عدد الحركات")
            ],
            Filters = new Dictionary<string, ConditionNode> { ["t"] = active },
            Sort = [new QuerySort { Alias = "t", Field = "MovementDate" }],
            Limit = 5000
        };
        x.D.Queries.Add(daily);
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
        ConditionNode Active() => ConditionNode.Compare("Status", CompareOp.Equals, StatusActive);
        R("RptCurrentStock", "المخزون الحالي", Movement, "ItemCodeSnapshot,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,InEffect,OutEffect,BalanceEffect", sort: "ItemNameSnapshot", group: "ItemID", landscape: true,
            subtitle: "الكمية المتبقية = إجمالي الوارد − إجمالي الصادر، محسوبة من الحركات النشطة فقط (الملغاة مستبعدة) ولا تُخزَّن يدويًا.", totals: "InEffect,OutEffect,BalanceEffect");
        R("RptInbound", "الوارد", Movement, "MovementNumber,MovementDate,ItemNameSnapshot,Quantity,Supplier,DocumentNumber,Receiver,Notes",
            ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), Active()), "MovementDate", landscape: true, totals: "Quantity");
        R("RptOutbound", "الصادر", Movement, "MovementNumber,MovementDate,ItemNameSnapshot,Quantity,Recipient,DocumentNumber,Receiver,Notes",
            ConditionNode.All(ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), Active()), "MovementDate", landscape: true, totals: "Quantity");
        R("RptLedger", "سجل الحركات", Movement, "MovementNumber,Type,Status,MovementDate,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,Quantity,BalanceEffect,Supplier,Recipient,DocumentNumber,Receiver,CancelReason,Notes", sort: "MovementDate,MovementNumber", landscape: true,
            subtitle: "كل الحركات بما فيها الملغاة (تظهر بحالتها ولا تدخل في الأرصدة).", totals: "Quantity,BalanceEffect");
        R("RptItemMovements", "حركة صنف محدد", Movement, "MovementDate,MovementNumber,Type,Status,Quantity,BalanceEffect,DocumentNumber,Supplier,Recipient", sort: "ItemID,MovementDate", group: "ItemID", landscape: true, totals: "Quantity,BalanceEffect");
        R("RptPeriod", "الوارد والصادر خلال فترة", Movement, "MovementDate,Type,ItemNameSnapshot,Quantity,BalanceEffect,Status", sort: "MovementDate", group: "Type", landscape: true,
            subtitle: "صفِّ «تاريخ الحركة» ضمن الفترة المطلوب (من/إلى) عند تشغيل التقرير؛ الإجماليات للوارد والصادر النشطين.", totals: "Quantity,BalanceEffect");
        R("RptItemsByType", "الأصناف حسب النوع", Items, "ItemType,Name,Unit,MinStock,IsActive", sort: "ItemType,Name", group: "ItemType",
            subtitle: "تجميع الأصناف حسب نوع الصنف.");
        R("RptItemsByUnit", "الأصناف حسب الوحدة", Items, "Unit,Name,ItemType,MinStock,IsActive", sort: "Unit,Name", group: "Unit",
            subtitle: "تجميع الأصناف حسب وحدة القياس.");
        R("RptNegativeBalances", "الأرصدة السالبة", Items, "Code,Name,ItemType,Unit,MinStock", sort: "Code",
            subtitle: "تظهر الأرصدة السالبة فعليًا في «كشف المخزون»/استعلام «أصناف ذات رصيد سالب» عند تفعيل السماح بالسالب من الإعدادات — هذا التقرير يعرض بطاقات الأصناف المرشحة.");
        R("RptLowStock", "الأصناف منخفضة الرصيد", Items, "Code,Name,ItemType,Unit,MinStock,IsActive", ConditionNode.Compare("MinStock", CompareOp.GreaterThan, "0"), "Code",
            subtitle: "الأصناف ذات حد أدنى معرف. لمعرفة المنخفضة فعليًا راجع استعلام «أصناف منخفضة الرصيد» المقارن للرصيد بالحد الأدنى.");
    }

    // ================================================================== rules
    private static void Rules(Ctx x)
    {
        var mv = x[Movement];

        x.D.Rules.Add(new RuleDef
        {
            Name = "حساب الكميات المؤثرة", Description = "BeforeSave: الكمية المؤثرة والأثر وإجماليا الوارد والصادر صفرٌ للحركة الملغاة، وإلا حسب النوع (وارد +، صادر −).",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch
            {
                Condition = null,
                Effects =
                [
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "EffectiveQuantity").Id, Value = "=IF(Status=\"ملغاة\",0,Quantity)" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "BalanceEffect").Id, Value = "=IF(Status=\"ملغاة\",0,IF(Type=\"صادر\",-Quantity,Quantity))" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "InEffect").Id, Value = "=IF(AND(Status<>\"ملغاة\",Type=\"وارد\"),Quantity,0)" },
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "OutEffect").Id, Value = "=IF(AND(Status<>\"ملغاة\",Type=\"صادر\"),Quantity,0)" }
                ]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "البيانات الأساسية مطلوبة", Description = "BeforeSave: لا حركة دون نوع أو صنف أو تاريخ أو كمية.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 2,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("ISEMPTY(Type) OR ISEMPTY(ItemID) OR ISEMPTY(MovementDate) OR ISEMPTY(Quantity)"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الحركة ناقصة: نوع الحركة والصنف وتاريخ الحركة والكمية كلها مطلوبة." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "الكمية أكبر من صفر", Description = "BeforeSave: كمية الحركة يجب أن تكون أكبر من صفر (الوارد والصادر معًا).",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 3,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("Quantity<=0"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الكمية يجب أن تكون أكبر من صفر." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "الصنف النشط فقط للحركات الجديدة", Description = "BeforeSave: لا تُسجَّل حركة نشطة جديدة على صنف معطّل (يُسمح بإلغاء حركة قديمة لصنف عُطّل لاحقًا).",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 4,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("ISNOTEMPTY(ItemID) AND Status<>\"ملغاة\" AND NOT(BOOLEAN(LOOKUP(\"ItemID\",\"IsActive\")))"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "هذا الصنف معطّل ولا يمكن تسجيل حركات جديدة عليه. فعّل الصنف أولًا من بطاقته أو اختر صنفًا نشطًا." }]
            }]
        });

        // بطاقة موحدة تتكيف مع النوع: إظهار/إخفاء حقلي الطرف (FormLoad عند الفتح + FieldChange عند التبديل)
        x.D.Rules.Add(new RuleDef
        {
            Name = "حقول الطرف حسب نوع الحركة", Description = "FormLoad/FieldChange: الوارد يُظهر «المورد» ويخفي «الجهة المستلمة»، والصادر العكس — دون إعادة تحميل البطاقة.",
            TableId = mv.Id, Triggers = [RuleTrigger.FormLoad, RuleTrigger.FieldChange], Priority = 5,
            Branches =
            [
                new RuleBranch
                {
                    Condition = ConditionNode.Compare("Type", CompareOp.Equals, TypeOut),
                    Effects =
                    [
                        new RuleEffect { Type = RuleEffectType.Hide, Target = x.F(Movement, "Supplier").Id },
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "Recipient").Id }
                    ]
                },
                new RuleBranch
                {
                    Condition = ConditionNode.Compare("Type", CompareOp.Equals, TypeIn),
                    Effects =
                    [
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "Supplier").Id },
                        new RuleEffect { Type = RuleEffectType.Hide, Target = x.F(Movement, "Recipient").Id }
                    ]
                },
                new RuleBranch
                {
                    Condition = null,
                    Effects =
                    [
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "Supplier").Id },
                        new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Movement, "Recipient").Id }
                    ]
                }
            ]
        });

        // عند تبديل النوع تُمسح بيانات الطرف غير المناسب فلا تُحفظ حركة متناقضة
        x.D.Rules.Add(new RuleDef
        {
            Name = "تنقية حقل الطرف عند تبديل النوع", Description = "FieldChange + BeforeSave: التبديل إلى صادر يمسح «المورد»، والتبديل إلى وارد يمسح «الجهة المستلمة» — حيًا في البطاقة وعند الحفظ معًا.",
            TableId = mv.Id, Triggers = [RuleTrigger.FieldChange, RuleTrigger.BeforeSave], Priority = 6,
            Branches =
            [
                new RuleBranch
                {
                    Condition = ConditionNode.Compare("Type", CompareOp.Equals, TypeOut),
                    Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "Supplier").Id, Value = "" }]
                },
                new RuleBranch
                {
                    Condition = ConditionNode.Compare("Type", CompareOp.Equals, TypeIn),
                    Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "Recipient").Id, Value = "" }]
                }
            ]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "ختم تاريخ آخر تعديل (حركة)", Description = "BeforeSave: يُختم «تاريخ آخر تعديل» عند كل حفظ للحركة.",
            TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 7,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "UpdatedAt").Id, Value = "=NOW()" }] }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "ختم تاريخ آخر تعديل (صنف)", Description = "BeforeSave: يُختم «تاريخ آخر تعديل» عند كل حفظ لبطاقة الصنف.",
            TableId = x[Items].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Items, "UpdatedAt").Id, Value = "=NOW()" }] }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "تأكيد تسجيل الحركة", Description = "AfterSave: إشعار تأكيد ببيانات الحركة المسجلة.",
            TableId = mv.Id, Triggers = [RuleTrigger.AfterSave], Priority = 8,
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
    private static Dictionary<string, ScreenDef> Screens(Ctx x, FormSet forms)
    {
        var sc = new Dictionary<string, ScreenDef>();
        sc["items"] = ItemsScreen(x, forms.Item);
        sc["movements"] = MovementsScreen(x, forms.Movement);
        sc["ledger"] = LedgerScreen(x, forms.Movement);
        sc["stock"] = StockScreen(x, forms.Item);
        sc["search"] = SearchScreen(x, forms.Movement);
        sc["settings"] = SettingsScreen(x, forms.ByTable[Settings]);
        sc["dashboard"] = Dashboard(x, sc);
        return sc;
    }

    private static ScreenDef MovementsScreen(Ctx x, FormDef form)
    {
        var t = x[Movement];
        var s = Screen(x, "MovementsScreen", "إدارة حركات المخزون", "↔");
        var refresh = A(ActionType.Refresh, ("Target", "grid"));
        var search = C(ComponentType.SearchBox, "txtSearch", 460, 108, 360, 34);
        search.Props[PropKeys.TargetComponent] = "grid"; search.Props[PropKeys.Placeholder] = "ابحث برقم الحركة أو الصنف أو السند...";
        s.Components.AddRange([Title("إدارة حركات المخزون"), search,
            Hint("lblHint", 152, "شاشة موحدة لكل الحركات: اختر نوع الحركة (وارد/صادر) أولًا في البطاقة فيتختص الحقول تلقائيًا (المورد للوارد، الجهة المستلمة للصادر). الصنف يُختار من سجل الأصناف وبياناته ورصيده الحالي ظاهرين. الإلغاء بتغيير حالة الحركة إلى «ملغاة» من بطاقة الحركة — يبقى السجل ويخرج من الحسابات.")]);
        double bx = 20; const double by = 62;
        void Add(ComponentDef b) { b.X = bx; b.Y = by; bx += b.Width + 8; s.Components.Add(b); }
        Add(Btn("btnNew", 0, 0, 110, "＋ حركة جديدة", A(ActionType.Add, ("TableId", t.Id), ("FormId", form.Id)), refresh));
        Add(Btn("btnOpen", 0, 0, 90, "فتح", A(ActionType.OpenRecord, ("TableId", t.Id), ("FormId", form.Id)), refresh));
        Add(Btn("btnCancel", 0, 0, 140, "إلغاء الحركة",
            A(ActionType.Confirm, ("Message", "سيتم تعليم الحركة المحددة «ملغاة» واستبعادها من حسابات المخزون (يبقى سجلها التاريخي). متابعة؟")),
            A(ActionType.SetField, ("TableId", t.Id), ("Field", "Status"), ("Value", StatusCancelled)), refresh));
        Add(Btn("btnDelete", 0, 0, 110, "حذف", A(ActionType.Delete, ("TableId", t.Id)), refresh));
        Add(Btn("btnExport", 0, 0, 130, "تصدير Excel", A(ActionType.ExportXlsx, ("TableId", t.Id))));
        Add(Btn("btnHome", 0, 0, 130, "⌂ الرئيسية", A(ActionType.OpenScreen, ("ScreenId", x.D.HomeScreenId ?? ""))));
        s.Components.Add(Grid("grid", t, form, 20, 206, 1160, 400,
            columns: "MovementNumber,Type,Status,MovementDate,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,Quantity,BalanceEffect,Supplier,Recipient,DocumentNumber,Receiver,Notes"));
        s.Components.Add(QueryGrid("gridStatement", "المخزون الحالي — الرصيد قبل تسجيل الحركة", x.Q["المخزون الحالي"], 20, 622, 1160, 240));
        s.Height = 900;
        Z(s);
        return s;
    }

    private static ScreenDef LedgerScreen(Ctx x, FormDef form)
    {
        var t = x[Movement];
        var s = Screen(x, "LedgerScreen", "سجل الحركات", "📜");
        var refresh = A(ActionType.Refresh, ("Target", "grid"));
        var search = C(ComponentType.SearchBox, "txtSearch", 460, 108, 360, 34);
        search.Props[PropKeys.TargetComponent] = "grid"; search.Props[PropKeys.Placeholder] = "ابحث برقم الحركة أو الصنف أو السند أو المورد...";
        s.Components.AddRange([Title("سجل الحركات"), search,
            Hint("lblHint", 152, "كل الحركات المسجلة بما فيها الملغاة (تظهر بحالتها ولا تدخل في المخزون). تعديل الحركة يتم من بطاقتها الموحدة دون إنشاء حركة جديدة، وإلغاؤها بتغيير الحالة إلى «ملغاة» مع سبب.")]);
        double bx = 20; const double by = 62;
        void Add(ComponentDef b) { b.X = bx; b.Y = by; bx += b.Width + 8; s.Components.Add(b); }
        Add(Btn("btnOpen", 0, 0, 130, "فتح / تعديل", A(ActionType.OpenRecord, ("TableId", t.Id), ("FormId", form.Id)), refresh));
        Add(Btn("btnCancel", 0, 0, 140, "إلغاء الحركة",
            A(ActionType.Confirm, ("Message", "سيتم تعليم الحركة المحددة «ملغاة» واستبعادها من حسابات المخزون (يبقى سجلها التاريخي). متابعة؟")),
            A(ActionType.SetField, ("TableId", t.Id), ("Field", "Status"), ("Value", StatusCancelled)), refresh));
        Add(Btn("btnDelete", 0, 0, 110, "حذف", A(ActionType.Delete, ("TableId", t.Id)), refresh));
        Add(Btn("btnExport", 0, 0, 130, "تصدير Excel", A(ActionType.ExportXlsx, ("TableId", t.Id))));
        Add(Btn("btnHome", 0, 0, 130, "⌂ الرئيسية", A(ActionType.OpenScreen, ("ScreenId", x.D.HomeScreenId ?? ""))));
        s.Components.Add(Grid("grid", t, form, 20, 206, 1160, 560,
            columns: "MovementNumber,Type,Status,MovementDate,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,Quantity,Supplier,Recipient,Receiver,DocumentNumber,Notes"));
        s.Height = 800;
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
        if (s.FindComponent("grid") is { } g) { g.Height = 540; g.Props[PropKeys.Columns] = "Code,Name,ItemType,Unit,Description,MinStock,IsActive,CreatedAt"; }
        if (s.FindComponent("lblTitle") is { } l) l.Text = "إدارة الأصناف";
        s.Title = "إدارة الأصناف";
        s.Components.Add(Hint("lblHint", 670, "يُعرَّف كل صنف مرة واحدة فقط هنا، وتُجلب بياناته تلقائيًا في كل حركة. يُمنع تكرار تركيبة (الاسم + النوع + الوحدة). فتح الصنف يعرض بطاقته مع سجل حركاته. تعطيل الصنف يمنع حركات جديدة عليه ويبقي تاريخه. الحذف ممنوع للصنف المرتبط بحركات."));
        s.Height = 760;
        Z(s);
        return s;
    }

    private static ScreenDef StockScreen(Ctx x, FormDef itemForm)
    {
        var s = Screen(x, "StockScreen", "المخزون الحالي", "∑", ScreenKind.Dashboard);
        var items = x[Items]; var mv = x[Movement];
        s.Components.Add(Title("المخزون الحالي"));
        s.Components.Add(Hint("lblHint", 104,
            "صف واحد لكل صنف: الكمية المتبقية = إجمالي الوارد − إجمالي الصادر (الحركات النشطة فقط)، محسوبة من الحركات المخزنة مباشرة ولا تُدخَل يدويًا. الأصناف بلا حركات تظهر بأصفار. تتحدث الأرقام فورًا عند حفظ أو تعديل أو إلغاء أي حركة."));
        var kIn = Kpi("kpiIn", 20, 160, "إجمالي الوارد", mv, AggregateKind.Sum, "InEffect", null, "📥");
        var kOut = Kpi("kpiOut", 310, 160, "إجمالي الصادر", mv, AggregateKind.Sum, "OutEffect", null, "📤");
        var kBal = Kpi("kpiBal", 600, 160, "الكمية المتبقية (كل الأصناف)", mv, AggregateKind.Sum, "BalanceEffect", null, "∑");
        var kItems = Kpi("kpiItems", 890, 160, "عدد الأصناف", items, AggregateKind.Count, null, null, "📦");
        kItems.Props[PropKeys.Format] = "#,0";
        s.Components.AddRange([kIn, kOut, kBal, kItems]);
        s.Components.Add(QueryGrid("gridStatement", "المخزون الحالي", x.Q["المخزون الحالي"], 20, 290, 1160, 380));
        s.Components.Add(Grid("gridItems", items, itemForm, 20, 690, 1160, 300, columns: "Code,Name,ItemType,Unit,Description,MinStock,IsActive", readOnly: true));
        s.Height = 1030;
        Z(s);
        return s;
    }

    private static ScreenDef SearchScreen(Ctx x, FormDef movementForm)
    {
        var s = Screen(x, "SearchScreen", "البحث", "🔍");
        s.Components.Add(Title("البحث الموحّد"));
        s.Components.Add(Hint("lblHint", 104,
            "ابحث برقم الحركة أو الصنف أو رقم السند أو المورد أو الجهة المستلمة أو المستلم. البحث الفوري الجزئي فعّال أثناء الكتابة، والنقر المزدوج على أي حركة يفتح بطاقتها. للبحث في الأصناف استخدم «البحث الموحّد» في التنقل."));
        var box = C(ComponentType.SearchBox, "txtSearch", 20, 62, 400, 36);
        box.Props[PropKeys.TargetComponent] = "grid"; box.Props[PropKeys.Placeholder] = "ابحث بالنص...";
        s.Components.Add(box);
        s.Components.Add(Grid("grid", x[Movement], movementForm, 20, 150, 1160, 560,
            columns: "MovementNumber,Type,Status,MovementDate,ItemNameSnapshot,ItemTypeSnapshot,UnitSnapshot,Quantity,Supplier,Recipient,DocumentNumber,Receiver,Notes"));
        Z(s);
        return s;
    }

    private static ScreenDef SettingsScreen(Ctx x, FormDef form)
    {
        var s = DesignOps.GenerateListScreen(x.D, x[Settings], form);
        s.Name = "SettingsScreen"; s.Title = "الإعدادات";
        if (s.FindComponent("lblTitle") is { } l) l.Text = "الإعدادات";
        s.Components.Add(Btn("btnBackup", 640, 16, 140, "نسخ احتياطي", A(ActionType.Backup)));
        s.Components.Add(Btn("btnRestore", 790, 16, 150, "استعادة نسخة", A(ActionType.Confirm, ("Message", "ستستعيد نسخة احتياطية وتحل محل البيانات الحالية بعد إنشاء نسخة أمان تلقائية. متابعة؟")), A(ActionType.RestoreBackup)));
        s.Components.Add(Btn("btnRefresh", 950, 16, 160, "⟳ تحديث البيانات", A(ActionType.Refresh, ("Target", "grid"))));
        s.Components.Add(Hint("lblHint", 730,
            "«السماح بالرصيد السالب» إعداد حقيقي موحد على كل الشاشات والتقارير: عند إيقافه (الافتراضي) يرفض المحرك أي حركة تجعل رصيد صنف سالبًا مع عرض الأرقام. النسخ الاحتياطي التلقائي كل 24 ساعة، واليدوي والاستعادة من الأزرار أعلاه. فحص سلامة النظام من مدير الأنظمة."));
        if (s.FindComponent("grid") is { } g) g.Props[PropKeys.Columns] = "SystemName,WarehouseName,WarehouseManager,DefaultMinStock,DefaultUnit,AllowNegativeStock,PrintHeader,PrintFooter,Notes";
        s.Height = 790;
        Z(s);
        return s;
    }

    private static ScreenDef Dashboard(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var s = Screen(x, "HusseinWarehouseHome", "الرئيسية", "📊", ScreenKind.Dashboard);
        var items = x[Items]; var mv = x[Movement];
        s.Components.Add(Title("لوحة التحكم"));
        s.Components.Add(Btn("btnPrint", 1010, 14, 170, "🖨 طباعة المخزون الحالي",
            A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == "RptCurrentStock").Id))));
        ConditionNode Type(string v) => ConditionNode.All(
            ConditionNode.Compare("Type", CompareOp.Equals, v),
            ConditionNode.Compare("Status", CompareOp.Equals, StatusActive));
        var kItems = Kpi("kpiItems", 20, 110, "إجمالي عدد الأصناف", items, AggregateKind.Count, null, null, "📦");
        var kActive = Kpi("kpiActive", 310, 110, "الأصناف النشطة", items, AggregateKind.Count, null, ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "✅");
        var kInCount = Kpi("kpiInCount", 600, 110, "حركات الوارد", mv, AggregateKind.Count, null, Type(TypeIn), "📥");
        var kOutCount = Kpi("kpiOutCount", 890, 110, "حركات الصادر", mv, AggregateKind.Count, null, Type(TypeOut), "📤");
        var kIn = Kpi("kpiIn", 20, 230, "إجمالي الكميات الواردة", mv, AggregateKind.Sum, "InEffect", null, "📥");
        var kOut = Kpi("kpiOut", 310, 230, "إجمالي الكميات الصادرة", mv, AggregateKind.Sum, "OutEffect", null, "📤");
        var kBal = Kpi("kpiBal", 600, 230, "إجمالي الكمية المتبقية", mv, AggregateKind.Sum, "BalanceEffect", null, "∑");
        var kMov = Kpi("kpiMov", 890, 230, "إجمالي الحركات النشطة", mv, AggregateKind.Count, null, ConditionNode.Compare("Status", CompareOp.Equals, StatusActive), "↔");
        foreach (var k in new[] { kItems, kActive, kInCount, kOutCount, kMov }) k.Props[PropKeys.Format] = "#,0";
        foreach (var (kpi, key) in new[] { (kItems, "items"), (kActive, "items"), (kInCount, "movements"), (kOutCount, "movements"), (kIn, "stock"), (kOut, "stock"), (kBal, "stock"), (kMov, "ledger") })
            kpi.Events["Click"] = [A(ActionType.OpenScreen, ("ScreenId", sc[key].Id))];
        var byType = C(ComponentType.Chart, "chartType", 20, 360, 570, 300, "صافي أثر الحركات حسب النوع");
        byType.Props[PropKeys.TableId] = mv.Id; byType.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byType.Props[PropKeys.ValueFieldId] = mv.Field("BalanceEffect")!.Id; byType.Props[PropKeys.GroupFieldId] = mv.Field("Type")!.Id;
        byType.Props[PropKeys.ChartType] = "Bar";
        var byMonth = C(ComponentType.Chart, "chartMonth", 610, 360, 570, 300, "صافي الأثر شهرياً");
        byMonth.Props[PropKeys.TableId] = mv.Id; byMonth.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byMonth.Props[PropKeys.ValueFieldId] = mv.Field("BalanceEffect")!.Id; byMonth.Props[PropKeys.GroupFieldId] = mv.Field("MovementDate")!.Id;
        byMonth.Props[PropKeys.ChartType] = "Line"; byMonth.Props[PropKeys.Period] = "month";
        s.Components.AddRange([kItems, kActive, kInCount, kOutCount, kIn, kOut, kBal, kMov, byType, byMonth]);
        var recent = Grid("gridRecent", mv, null, 20, 676, 570, 260, columns: "MovementNumber,MovementDate,Type,Status,ItemNameSnapshot,Quantity,BalanceEffect", readOnly: true);
        s.Components.Add(recent);
        s.Components.Add(QueryGrid("gridTopMoved", "الأصناف الأكثر حركة", x.Q["الأصناف الأكثر حركة"], 610, 676, 570, 260));
        s.Components.Add(QueryGrid("gridLow", "أصناف منخفضة الرصيد", x.Q["أصناف منخفضة الرصيد"], 20, 948, 570, 180));
        s.Components.Add(QueryGrid("gridZero", "أصناف ذات رصيد صفري", x.Q["أصناف ذات رصيد صفري"], 610, 948, 570, 180));
        s.Components.Add(QueryGrid("gridNegative", "أصناف ذات رصيد سالب (عند السماح به)", x.Q["أصناف ذات رصيد سالب"], 20, 1140, 1160, 170));
        double bx = 20; const double by = 1332;
        void Nav(string name, string text, string key, double w = 160)
        {
            var b = Btn(name, bx, by, w, text, A(ActionType.OpenScreen, ("ScreenId", sc[key].Id)));
            bx += w + 8; s.Components.Add(b);
        }
        Nav("btnGoItems", "📦 الأصناف", "items");
        Nav("btnGoMovements", "↔ الحركات", "movements", 170);
        Nav("btnGoLedger", "📜 السجل", "ledger");
        Nav("btnGoStock", "∑ المخزون الحالي", "stock", 180);
        Nav("btnGoSearch", "🔍 البحث", "search");
        Nav("btnGoSettings", "🛠 الإعدادات", "settings");
        s.Height = 1420;
        Z(s);
        return s;
    }

    // ================================================================== workflows (notification only)
    private static void Workflows(Ctx x)
    {
        var mv = x[Movement];
        TemplateEnrichment.AddStatusWorkflow(x.D, mv, "Status", StatusCancelled,
            "إشعار إلغاء حركة", "أُلغيت الحركة {MovementNumber} للصنف {ItemNameSnapshot}", "سبب الإلغاء: {CancelReason}");
        TemplateEnrichment.AddStatusWorkflow(x.D, mv, "Type", TypeOut,
            "إشعار صادر جديد", "سُجل صادر {MovementNumber} للصنف {ItemNameSnapshot} بكمية {Quantity}");
    }

    // ================================================================== navigation
    private static void Navigation(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var d = x.D;
        d.HomeScreenId = sc["dashboard"].Id;
        foreach (var s in sc.Values)
            foreach (var comp in s.Components)
                if (comp.Name == "btnHome" && comp.Events.TryGetValue("Click", out var steps))
                    foreach (var step in steps) step.Params["ScreenId"] = sc["dashboard"].Id;
        DesignOps.AddNav(d, "الرئيسية", NavTargetType.Screen, sc["dashboard"].Id, "📊");
        DesignOps.AddNav(d, "إدارة الأصناف", NavTargetType.Screen, sc["items"].Id, "📦");
        DesignOps.AddNav(d, "إدارة حركات المخزون", NavTargetType.Screen, sc["movements"].Id, "↔");
        DesignOps.AddNav(d, "المخزون الحالي", NavTargetType.Screen, sc["stock"].Id, "∑");
        DesignOps.AddNav(d, "سجل الحركات", NavTargetType.Screen, sc["ledger"].Id, "📜");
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
        var clerk = All(RO);
        Set(clerk, RWD, Movement);
        Set(clerk, RW, Items);
        var reader = All(RO);

        return
        [
            Role("مدير مخزن حسين", "إدارة كل بيانات وإعدادات المخزن (بما فيها السماح بالرصيد السالب) والنسخ الاحتياطي داخل هذا النظام فقط؛ ليس مديراً للمنصة.",
                SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup | SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks | SystemPermission.DesignReports | SystemPermission.ManageReports,
                admin, "hussein:doc.move", "hussein:itemcard"),
            Role("أمين المخزن", "إدارة الأصناف وتسجيل وتعديل وإلغاء كل الحركات والإعدادات.",
                SystemPermission.Run | SystemPermission.ManageTasks, keeper, "hussein:doc.move", "hussein:itemcard"),
            Role("مسجل الحركات", "تسجيل حركات الوارد والصادر وتعديلها وإلغاؤها، وإضافة أصناف جديدة عند الحاجة.",
                SystemPermission.Run, clerk, "hussein:doc.move", "hussein:itemcard"),
            Role("مراجع المخزون", "مراجعة الأصناف والحركات والمخزون والتقارير دون تعديل البيانات التشغيلية.",
                SystemPermission.Run | SystemPermission.ManageTasks, reader, "hussein:itemcard"),
            Role("قراءة فقط", "عرض وطباعة وتصدير التقارير والاستعلامات دون أي تعديل.",
                SystemPermission.Run, reader, "hussein:itemcard"),
        ];
    }
}
