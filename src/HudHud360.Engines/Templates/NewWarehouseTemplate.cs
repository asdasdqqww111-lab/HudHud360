using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Importable template «مخزن جديد» (Product ID: NewWarehouse) — a single-warehouse inventory system
/// for non-technical users, built entirely on the platform's existing engines (tables → SQLite,
/// forms/screens, rules, reports, queries, RBAC) plus the general derived-stock guard
/// (<see cref="DerivedStockDef"/>). Structure only — no demo or operational data is inserted.
///
/// Data model: Items, StockMovements (one log; «الوارد»/«الصادر» are typed screens over it, each
/// movement carries item snapshots so unregistered items can be recorded with their own data),
/// InventorySettings (single row incl. the real AllowNegativeStock policy, default: forbidden),
/// OperationLog. Balances are NEVER stored: they are derived on demand as SUM(signed BalanceEffect)
/// per item, so edits/deletes/relinks are correct by construction and cross-unit totals never mix
/// (each item has exactly one unit). The guard enforces the negative policy transactionally on every
/// write path (see <see cref="Inventory.DerivedStockGuard"/> in HudHud360.Engines).
///
/// Stock-status policy (documented, configurable per item via MinStock/ReorderPoint):
/// balance &lt; 0 → «رصيد سالب», = 0 → «رصيد صفري», ≤ reorder point → «وصل إلى حد إعادة الطلب»,
/// ≤ minimum → «منخفض», otherwise «متوفر». Set ReorderPoint &gt;= MinStock for distinct states;
/// ReorderPoint = 0 disables the reorder state (zero is classified before it). Quantity policy
/// (spec §12.9): zero and negative quantities are accepted exactly as entered — never converted
/// or sign-flipped; BalanceEffect stays signed (+وارد / −صادر of the entered quantity) and the
/// negative-balance guard still applies on the resulting balance.
/// </summary>
public static class NewWarehouseTemplate
{
    public const string Id = "NewWarehouse";
    public const string Name = "مخزن جديد";
    public const string SystemName = "مخزن جديد";

    private const string Items = "Items", Movement = "StockMovements",
        Settings = "InventorySettings", OperationLog = "OperationLog";
    private const string TypeIn = "وارد", TypeOut = "صادر";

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
            Name = "مخزن جديد", IsDark = true, Primary = "#0F766E", Accent = "#F59E0B",
            Background = "#0C0E12", Surface = "#16181D", Text = "#F5F5F5", MutedText = "#A7A9AD",
            Border = "#454A55", InputBackground = "#20232A", InputBorder = "#454A55"
        };
        d.Settings.RightToLeft = true;
        d.Settings.Language = "ar";
        d.Settings.RequireDeleteReason = true;
        d.DerivedStock = new DerivedStockDef { Enabled = true };
        Tables(x);
        Relations(x);
        Tune(x);
        var forms = Forms(x);
        StockOperations(x);   // status + alert-classification operations (queries bind to them)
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
            "Code|رقم الصنف|auto(ITEM)!;Name|اسم الصنف|text*;ItemType|نوع الصنف|choice(منتج/مادة خام/قطع غيار/مستهلكات/أخرى);" +
            "Unit|الوحدة|choice(قطعة/كيلوغرام/متر/لتر/عبوة/كرتون/طرد);MinStock|الحد الأدنى للمخزون|dec;ReorderPoint|حد إعادة الطلب|dec;" +
            "IsActive|نشط|bool;Notes|ملاحظات|long",
            "كل صنف له وحدة واحدة فقط، فلا تُجمع كميات وحدات مختلفة أبدًا. رقم الصنف يُولَّد تلقائيًا بمولّد تسلسلي ولا يُعدَّل يدويًا (فريد دائمًا). الرصيد لا يُخزَّن هنا: يُشتق من حركات المخزون (وارد − صادر).");
        Table(x, Movement, "حركات المخزون", "↔",
            "MovementNumber|رقم الحركة|auto(MOV)!;Type|نوع الحركة|choice(وارد/صادر)*;MovementDate|تاريخ الحركة|date*;" +
            "ItemCodeSnapshot|رقم الصنف|text;ItemNameSnapshot|اسم الصنف|text;ItemTypeSnapshot|نوع الصنف|text;UnitSnapshot|الوحدة|text;" +
            "Quantity|الكمية|dec*;BalanceEffect|الأثر على الرصيد|dec;" +
            "Supplier|المورد|text;Recipient|الجهة المستلمة|text;DocumentNumber|رقم المستند|text;Receiver|المستلم|text;Notes|ملاحظات|long",
            "سجل واحد للوارد والصادر: شاشة «الوارد» تعرض النوع وارد وشاشة «الصادر» تعرض النوع صادر. الرصيد = مجموع الأثر الموقّع للحركات. لقطات بيانات الصنف تُملأ من الصنف عند اختياره، وتُحفظ كما سُجّلت عند تسجيل حركة لصنف غير مسجل. BalanceEffect يُحسب تلقائيًا ولا يُعدَّل يدويًا. الكمية تُحفظ كما أُدخلت (بما فيها الصفرية أو السالبة) دون أي تحويل تلقائي.");
        Table(x, Settings, "إعدادات المخزن", "🛠",
            "OrganizationName|اسم الجهة|text;WarehouseName|اسم المخزن|text;WarehouseManager|مسؤول المخزن|text;" +
            "DefaultMinStock|الحد الافتراضي للمخزون|dec;DefaultUnit|الوحدة الافتراضية|choice(قطعة/كيلوغرام/متر/لتر/عبوة/كرتون/طرد);" +
            "AllowNegativeStock|السماح بالرصيد السالب|bool;PrintHeader|ترويسة الطباعة|text;PrintFooter|تذييل الطباعة|text;Notes|ملاحظات|long",
            "سجل إعدادات واحد نشط. «السماح بالرصيد السالب» مفعّل/معطّل فعليًا في المحرك: عند التعطيل (الافتراضي) تُرفض أي حركة تجعل رصيد صنف سالبًا في أي نقطة زمنية، مع عرض الأرقام. ترويسة/تذييل الطباعة يظهران في تقارير النظام عند اختيار «إظهار الترويسة».");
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
        x.F(Movement, "MovementNumber").Settings.AutoNumberPadding = 6;
        // Quantity intentionally has no Min: spec §12.9 accepts zero/negative quantities as entered.
        x.F(Movement, "MovementDate").DefaultValue = "=TODAY()";
        x.F(Settings, "DefaultMinStock").Settings.Min = 0;
        x.F(Settings, "AllowNegativeStock").DefaultValue = "false"; // spec default: negative balances forbidden
        x.F(OperationLog, "PerformedAt").DefaultValue = "=NOW()";

        ReadOnly(x[Movement], "BalanceEffect", "MovementNumber");
        // MovementNumber stays visible: it is the primary search key on every movement screen.

        Order(x[Items], "Code", "Name", "ItemType", "Unit", "MinStock", "ReorderPoint", "IsActive", "Notes");
        Order(x[Movement], "MovementNumber", "MovementDate", "Type", "ItemID", "ItemCodeSnapshot", "ItemNameSnapshot", "ItemTypeSnapshot", "UnitSnapshot",
            "Quantity", "BalanceEffect", "Supplier", "Recipient", "DocumentNumber", "Receiver", "Notes");
        Order(x[Settings], "OrganizationName", "WarehouseName", "WarehouseManager", "DefaultMinStock", "DefaultUnit", "AllowNegativeStock", "PrintHeader", "PrintFooter", "Notes");
        Order(x[OperationLog], "PerformedAt", "Action", "TargetTable", "TargetRecord", "PerformedBy", "Details", "OldValues", "NewValues");

        x[Items].DisplayFieldId = x.F(Items, "Name").Id;
        x[Movement].DisplayFieldId = x.F(Movement, "MovementNumber").Id;
        x[Settings].DisplayFieldId = x.F(Settings, "WarehouseName").Id;
        x[OperationLog].DisplayFieldId = x.F(OperationLog, "Action").Id;

        IndexDef Ix(string table, bool unique, params string[] fields) => new() { Name = string.Join("_", fields), Unique = unique, FieldIds = fields.Select(f => x.F(table, f).Id).ToList() };
        x[Movement].Indexes.Add(Ix(Movement, false, "ItemID", "MovementDate"));
        x[Movement].Indexes.Add(Ix(Movement, false, "Type", "MovementDate"));
        x[Movement].Indexes.Add(Ix(Movement, false, "MovementDate", "MovementNumber"));
        x[Items].Indexes.Add(Ix(Items, false, "Code"));
        x.F(Movement, "MovementDate").Indexed = true;
        x.F(Items, "Code").Indexed = true;
    }

    // ================================================================== forms
    private static FormFieldDef FF(Ctx x, string table, string field, string? label = null, bool ro = false, bool hidden = false, string? def = null, int span = 1, bool? required = null) =>
        new() { FieldId = x.F(table, field).Id, Label = label, ReadOnly = ro || x.F(table, field).ReadOnly, Hidden = hidden, DefaultValue = def, ColumnSpan = span, Required = required };

    private static FormDef MovementForm(Ctx x, string name, string title, string? presetType)
    {
        var f = new FormDef { Name = name, Title = title, TableId = x[Movement].Id, Width = 680, AllowDrafts = false };
        var sec = new FormSection { Title = title, Columns = 2 };
        sec.Fields.Add(FF(x, Movement, "MovementNumber", "رقم الحركة", ro: true));
        if (presetType is null) sec.Fields.Add(FF(x, Movement, "Type", "نوع الحركة", required: true));
        else sec.Fields.Add(FF(x, Movement, "Type", "نوع الحركة", hidden: true, def: presetType, required: true));
        sec.Fields.Add(FF(x, Movement, "MovementDate", "تاريخ الحركة", required: true));
        sec.Fields.Add(FF(x, Movement, "ItemID", "الصنف"));
        sec.Fields.Add(FF(x, Movement, "ItemCodeSnapshot", "رقم الصنف"));
        sec.Fields.Add(FF(x, Movement, "ItemNameSnapshot", "اسم الصنف"));
        sec.Fields.Add(FF(x, Movement, "ItemTypeSnapshot", "نوع الصنف"));
        sec.Fields.Add(FF(x, Movement, "UnitSnapshot", "الوحدة"));
        sec.Fields.Add(FF(x, Movement, "Quantity", "الكمية", required: true));
        sec.Fields.Add(FF(x, Movement, "BalanceEffect", "الأثر على الرصيد", ro: true));
        sec.Fields.Add(FF(x, Movement, "Supplier", "المورد"));
        sec.Fields.Add(FF(x, Movement, "Recipient", "الجهة المستلمة"));
        sec.Fields.Add(FF(x, Movement, "DocumentNumber", "رقم المستند"));
        sec.Fields.Add(FF(x, Movement, "Receiver", "المستلم"));
        sec.Fields.Add(FF(x, Movement, "Notes", "ملاحظات", span: 2));
        f.Sections.Add(sec);
        x.D.Forms.Add(f);
        return f;
    }

    private sealed record FormSet(FormDef Item, FormDef Inbound, FormDef Outbound, FormDef Movement, Dictionary<string, FormDef> ByTable);

    private static FormSet Forms(Ctx x)
    {
        var byTable = new Dictionary<string, FormDef>();
        foreach (var name in new[] { Items, Settings, OperationLog })
            byTable[name] = DesignOps.GenerateForm(x.D, x[name]);
        // item card: the item form carries its full movement ledger as a child grid (spec §07)
        byTable[Items].ChildRelationIds = [x.Rel[$"{Movement}.ItemID"].Id];
        byTable[Items].Width = 760;
        byTable[Settings].AllowDrafts = false;
        byTable[OperationLog].AllowDrafts = false;
        return new FormSet(
            byTable[Items],
            MovementForm(x, "InboundForm", "تسجيل وارد", TypeIn),
            MovementForm(x, "OutboundForm", "تسجيل صادر", TypeOut),
            MovementForm(x, "MovementForm", "حركة مخزون", null),
            byTable);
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
    /// <summary>Read-only grid bound to a saved query (runtime renders query results with paging).</summary>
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

    // ================================================================== screens (7 definitions + auto «التقارير» group = 8)
    private static Dictionary<string, ScreenDef> Screens(Ctx x, FormSet forms)
    {
        var sc = new Dictionary<string, ScreenDef>();
        sc["items"] = ItemsScreen(x, forms.Item);
        sc["in"] = MovementScreen(x, "InboundScreen", "الوارد", "📥", forms.Inbound, TypeIn);
        sc["out"] = MovementScreen(x, "OutboundScreen", "الصادر", "📤", forms.Outbound, TypeOut);
        sc["stock"] = StockScreen(x, forms.Item);
        sc["search"] = SearchScreen(x, forms.Movement);
        sc["settings"] = SettingsScreen(x, forms.ByTable[Settings]);
        sc["dashboard"] = Dashboard(x, sc);
        return sc;
    }

    private static ScreenDef MovementScreen(Ctx x, string name, string title, string icon, FormDef form, string type)
    {
        var t = x[Movement];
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
        Add(Btn("btnHome", 0, 0, 130, "⌂ الرئيسية", A(ActionType.OpenScreen, ("ScreenId", x.D.HomeScreenId ?? ""))));
        var filter = ConditionNode.Compare("Type", CompareOp.Equals, type);
        var cols = type == TypeIn
            ? "MovementNumber,MovementDate,ItemID,ItemNameSnapshot,Quantity,BalanceEffect,Supplier,DocumentNumber,Receiver,Notes"
            : "MovementNumber,MovementDate,ItemID,ItemNameSnapshot,Quantity,BalanceEffect,Recipient,DocumentNumber,Receiver,Notes";
        s.Components.Add(Grid("grid", t, form, 20, 154, 1160, 560, filter, cols));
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
        if (s.FindComponent("grid") is { } g) { g.Height = 590; g.Props[PropKeys.Columns] = "Code,Name,ItemType,Unit,MinStock,ReorderPoint,IsActive,Notes"; }
        if (s.FindComponent("lblTitle") is { } l) l.Text = "إدارة الأصناف";
        s.Title = "إدارة الأصناف";
        s.Components.Add(Hint("lblHint", 720, "فتح الصنف يعرض بطاقة الصنف كاملة مع سجل حركاته. الحذف ممنوع للصنف المرتبط بحركات؛ عطّله بدلًا من حذفه للحفاظ على التاريخ."));
        s.Height = 800;
        Z(s);
        return s;
    }

    private static ScreenDef StockScreen(Ctx x, FormDef itemForm)
    {
        var s = Screen(x, "StockScreen", "المخزون", "∑", ScreenKind.Dashboard);
        var items = x[Items]; var mv = x[Movement];
        s.Components.Add(Title("المخزون"));
        s.Components.Add(Hint("lblHint", 104,
            "الأرصدة تُحسب مباشرةً من حركات المخزون (وارد ناقص صادر) ولا تُخزَّن كقيمة قابلة للتعديل. «كشف المخزون» أسفله يعرض لكل صنف الكمية المتبقية وحالة المخزون؛ ولإجمالي الوارد والصادر لكل صنف استخدم استعلامي «إجمالي الوارد للصنف» و«إجمالي الصادر للصنف». النقر المزدوج على صنف في جدول الأصناف يفتح بطاقته مع سجل حركاته."));
        ConditionNode Type(string v) => ConditionNode.Compare("Type", CompareOp.Equals, v);
        var kIn = Kpi("kpiIn", 20, 160, "إجمالي الوارد", mv, AggregateKind.Sum, "Quantity", Type(TypeIn), "📥");
        var kOut = Kpi("kpiOut", 310, 160, "إجمالي الصادر", mv, AggregateKind.Sum, "Quantity", Type(TypeOut), "📤");
        var kNet = Kpi("kpiNet", 600, 160, "صافي الحركة", mv, AggregateKind.Sum, "BalanceEffect", null, "⇄");
        var kMov = Kpi("kpiMov", 890, 160, "إجمالي الحركات", mv, AggregateKind.Count, null, null, "↔");
        var kItems = Kpi("kpiItems", 20, 280, "إجمالي الأصناف", items, AggregateKind.Count, null, ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "📦");
        foreach (var k in new[] { kMov, kItems }) k.Props[PropKeys.Format] = "#,0";
        var byType = C(ComponentType.Chart, "chartType", 20, 410, 570, 300, "الكميات حسب نوع الحركة");
        byType.Props[PropKeys.TableId] = mv.Id; byType.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byType.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byType.Props[PropKeys.GroupFieldId] = mv.Field("Type")!.Id;
        byType.Props[PropKeys.ChartType] = "Bar";
        var byMonth = C(ComponentType.Chart, "chartMonth", 610, 410, 570, 300, "الكميات شهرياً");
        byMonth.Props[PropKeys.TableId] = mv.Id; byMonth.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byMonth.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byMonth.Props[PropKeys.GroupFieldId] = mv.Field("MovementDate")!.Id;
        byMonth.Props[PropKeys.ChartType] = "Line"; byMonth.Props[PropKeys.Period] = "month";
        s.Components.AddRange([kIn, kOut, kNet, kMov, kItems, byType, byMonth]);
        s.Components.Add(QueryGrid("gridStockStatement", "كشف المخزون — الكمية المتبقية وحالة كل صنف", x.Q["كشف المخزون"], 20, 730, 1160, 300));
        s.Components.Add(Grid("gridItems", items, itemForm, 20, 1050, 1160, 300, columns: "Code,Name,ItemType,Unit,MinStock,ReorderPoint,Notes", readOnly: true));
        s.Height = 1380;
        Z(s);
        return s;
    }

    private static ScreenDef SearchScreen(Ctx x, FormDef movementForm)
    {
        var s = Screen(x, "SearchScreen", "البحث", "🔍");
        s.Components.Add(Title("البحث الموحّد"));
        s.Components.Add(Hint("lblHint", 104,
            "ابحث برقم الحركة أو الصنف أو التاريخ أو المورد أو الجهة المستلمة أو رقم المستند. البحث الفوري الجزئي فعّال أثناء الكتابة. للبحث في الأصناف استخدم «البحث الموحّد» في التنقل."));
        var box = C(ComponentType.SearchBox, "txtSearch", 20, 62, 400, 36);
        box.Props[PropKeys.TargetComponent] = "grid"; box.Props[PropKeys.Placeholder] = "ابحث بالنص...";
        s.Components.Add(box);
        s.Components.Add(Grid("grid", x[Movement], movementForm, 20, 150, 1160, 560,
            columns: "MovementNumber,MovementDate,Type,ItemID,ItemNameSnapshot,Quantity,BalanceEffect,Supplier,Recipient,DocumentNumber,Notes"));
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
            "«السماح بالرصيد السالب» إعداد حقيقي: عند إيقافه (الافتراضي) يرفض المحرك أي حركة تجعل رصيد صنف سالبًا. فحص سلامة النظام الكامل متاح من مدير الأنظمة (زر «فحص السلامة»)."));
        if (s.FindComponent("grid") is { } g) g.Props[PropKeys.Columns] = "OrganizationName,WarehouseName,WarehouseManager,DefaultMinStock,DefaultUnit,AllowNegativeStock,Notes";
        s.Height = 790;
        Z(s);
        return s;
    }

    private static ScreenDef Dashboard(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var s = Screen(x, "NewWarehouseHome", "الرئيسية", "📊", ScreenKind.Dashboard);
        var items = x[Items]; var mv = x[Movement];
        s.Components.Add(Title("لوحة التحكم"));
        s.Components.Add(Btn("btnPrint", 1010, 14, 170, "🖨 طباعة كشف المخزون",
            A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == "RptCurrentStock").Id))));
        ConditionNode Type(string v) => ConditionNode.Compare("Type", CompareOp.Equals, v);
        var kItems = Kpi("kpiItems", 20, 110, "إجمالي الأصناف", items, AggregateKind.Count, null, ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "📦");
        var kIn = Kpi("kpiIn", 310, 110, "إجمالي الوارد", mv, AggregateKind.Sum, "Quantity", Type(TypeIn), "📥");
        var kOut = Kpi("kpiOut", 600, 110, "إجمالي الصادر", mv, AggregateKind.Sum, "Quantity", Type(TypeOut), "📤");
        var kNet = Kpi("kpiNet", 890, 110, "صافي الحركة", mv, AggregateKind.Sum, "BalanceEffect", null, "⇄");
        var kMov = Kpi("kpiMov", 20, 230, "إجمالي الحركات", mv, AggregateKind.Count, null, null, "↔");
        foreach (var k in new[] { kItems, kMov }) k.Props[PropKeys.Format] = "#,0";
        // alert cards are clickable: they navigate to the stock screen where the classified counts live
        foreach (var (kpi, key) in new[] { (kIn, "in"), (kOut, "out"), (kNet, "stock"), (kMov, "search"), (kItems, "items") })
            kpi.Events["Click"] = [A(ActionType.OpenScreen, ("ScreenId", sc[key].Id))];
        var byType = C(ComponentType.Chart, "chartType", 20, 360, 570, 300, "الكميات حسب نوع الحركة");
        byType.Props[PropKeys.TableId] = mv.Id; byType.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byType.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byType.Props[PropKeys.GroupFieldId] = mv.Field("Type")!.Id;
        byType.Props[PropKeys.ChartType] = "Bar";
        var byMonth = C(ComponentType.Chart, "chartMonth", 610, 360, 570, 300, "الكميات شهرياً");
        byMonth.Props[PropKeys.TableId] = mv.Id; byMonth.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byMonth.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byMonth.Props[PropKeys.GroupFieldId] = mv.Field("MovementDate")!.Id;
        byMonth.Props[PropKeys.ChartType] = "Line"; byMonth.Props[PropKeys.Period] = "month";
        s.Components.Add(Hint("lblAlerts", 660,
            "تنبيهات المخزون — مصنّفة تلقائيًّا من الأرصدة الفعلية (وارد ناقص صادر) مقابل الحد الأدنى وحد إعادة الطلب لكل صنف:"));
        s.Components.Add(QueryGrid("gridLow", "أصناف منخفضة المخزون", x.Q["أصناف منخفضة المخزون"], 20, 716, 570, 170));
        s.Components.Add(QueryGrid("gridReorder", "أصناف وصلت إلى حد إعادة الطلب", x.Q["أصناف وصلت إلى حد إعادة الطلب"], 610, 716, 570, 170));
        s.Components.Add(QueryGrid("gridZero", "أصناف ذات رصيد صفري", x.Q["أصناف ذات رصيد صفري"], 20, 898, 570, 170));
        s.Components.Add(QueryGrid("gridNegative", "أصناف ذات رصيد سالب", x.Q["أصناف ذات رصيد سالب"], 610, 898, 570, 170));
        var recent = Grid("gridRecent", mv, null, 20, 1090, 1160, 190, columns: "MovementNumber,MovementDate,Type,ItemNameSnapshot,Quantity,BalanceEffect", readOnly: true);
        s.Components.AddRange([kItems, kIn, kOut, kNet, kMov, byType, byMonth, recent]);
        double bx = 20; const double by = 1300;
        void Nav(string name, string text, string key, double w = 160)
        {
            var b = Btn(name, bx, by, w, text, A(ActionType.OpenScreen, ("ScreenId", sc[key].Id)));
            bx += w + 8; s.Components.Add(b);
        }
        Nav("btnGoItems", "📦 الأصناف", "items");
        Nav("btnGoIn", "📥 الوارد", "in");
        Nav("btnGoOut", "📤 الصادر", "out");
        Nav("btnGoStock", "∑ المخزون", "stock");
        Nav("btnGoSearch", "🔍 البحث", "search");
        Nav("btnGoSettings", "🛠 الإعدادات", "settings");
        s.Height = 1380;
        Z(s);
        return s;
    }

    // ================================================================== reports (11)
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
        R("RptCurrentStock", "المخزون الحالي", Movement, "ItemCodeSnapshot,ItemNameSnapshot,UnitSnapshot,BalanceEffect", sort: "ItemNameSnapshot", group: "ItemID", landscape: true, totals: "BalanceEffect");
        R("RptInboundPeriod", "الوارد خلال فترة", Movement, "MovementNumber,MovementDate,ItemNameSnapshot,Quantity,Supplier,DocumentNumber,Receiver,Notes", ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), "MovementDate", landscape: true, totals: "Quantity");
        R("RptOutboundPeriod", "الصادر خلال فترة", Movement, "MovementNumber,MovementDate,ItemNameSnapshot,Quantity,Recipient,DocumentNumber,Receiver,Notes", ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), "MovementDate", landscape: true, totals: "Quantity");
        R("RptItemMovements", "حركة صنف محدد", Movement, "MovementDate,MovementNumber,Type,Quantity,BalanceEffect,DocumentNumber", sort: "ItemID,MovementDate", group: "ItemID", landscape: true, totals: "Quantity,BalanceEffect");
        R("RptLowStock", "الأصناف منخفضة المخزون", Items, "Code,Name,ItemType,Unit,MinStock,ReorderPoint", ConditionNode.Compare("MinStock", CompareOp.GreaterThan, "0"), "Code",
            subtitle: "الأصناف ذات حد أدنى معرّف. لمعرفة المنخفضة فعليًا قارن الرصيد بالحد الأدنى في استعلام «كشف المخزون» — التقرير وحده لا يحسب الرصيد.");
        R("RptDailyMovements", "الحركة اليومية", Movement, "MovementDate,MovementNumber,Type,ItemNameSnapshot,Quantity,BalanceEffect", sort: "MovementDate", group: "MovementDate", landscape: true, totals: "Quantity,BalanceEffect");
        R("RptMonthlyMovements", "الحركة الشهرية", Movement, "MovementDate,MovementNumber,Type,ItemNameSnapshot,Quantity,BalanceEffect", sort: "MovementDate", group: "MovementDate", landscape: true, totals: "Quantity,BalanceEffect");
        R("RptItemCard", "بطاقة حركة صنف تفصيلية", Movement, "MovementDate,MovementNumber,Type,ItemCodeSnapshot,ItemNameSnapshot,Quantity,BalanceEffect,Supplier,Recipient,DocumentNumber,Receiver,Notes", sort: "ItemID,MovementDate", group: "ItemID", landscape: true, totals: "Quantity,BalanceEffect");
        R("RptHistoricalBalance", "رصيد الصنف في تاريخ سابق", Movement, "ItemNameSnapshot,MovementDate,Quantity,BalanceEffect", sort: "ItemID,MovementDate", group: "ItemID", landscape: true,
            subtitle: "للحصول على رصيد كما في تاريخ محدد: صفِّ تاريخ الحركة بحيث يكون «أصغر من أو يساوي» ذلك التاريخ؛ الإجمالي المعروض هو الرصيد التاريخي لا الحالي.", totals: "BalanceEffect");
        R("RptComparePeriods", "مقارنة الوارد والصادر بين فترتين", Movement, "Type,Quantity,BalanceEffect", group: "Type", landscape: true,
            subtitle: "قارن فترتين بتطبيق مرشح تاريخ الحركة على هذا التقرير مرتين (مرة لكل فترة) ومقارنة إجماليات الوارد والصادر.", totals: "Quantity,BalanceEffect");
        R("RptNoMovementItems", "الأصناف التي لم تتحرك خلال فترة", Items, "Code,Name,ItemType,Unit,MinStock,ReorderPoint,Notes", sort: "Code",
            subtitle: "الأصناف غير الظاهرة في تقارير الحركات خلال الفترة المختارة لم تتحرك في تلك الفترة.");
    }

    // ================================================================== queries
    private static void Queries(Ctx x)
    {
        var items = x[Items]; var mv = x[Movement];
        var bal = new QueryDef
        {
            Name = "رصيد الصنف",
            TableId = items.Id,
            Joins =
            [
                new QueryJoin { Alias = "m", TableId = mv.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Movement}.ItemID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
            ],
            Columns =
            [
                new QueryColumn { Alias = "t", Field = "Code", GroupBy = true, Caption = "رقم الصنف" },
                new QueryColumn { Alias = "t", Field = "Name", GroupBy = true, Caption = "اسم الصنف" },
                new QueryColumn { Alias = "t", Field = "ItemType", GroupBy = true, Caption = "نوع الصنف" },
                new QueryColumn { Alias = "t", Field = "Unit", GroupBy = true, Caption = "الوحدة" },
                new QueryColumn { Alias = "m", Field = "BalanceEffect", Aggregate = QueryAggregate.Sum, Caption = "الرصيد" }
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(bal);

        QueryDef Totals(string name, string type, string caption) => new()
        {
            Name = name,
            TableId = items.Id,
            Joins =
            [
                new QueryJoin { Alias = "m", TableId = mv.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Movement}.ItemID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
            ],
            Columns =
            [
                new QueryColumn { Alias = "t", Field = "Code", GroupBy = true, Caption = "رقم الصنف" },
                new QueryColumn { Alias = "t", Field = "Name", GroupBy = true, Caption = "اسم الصنف" },
                new QueryColumn { Alias = "m", Field = "Quantity", Aggregate = QueryAggregate.Sum, Caption = caption }
            ],
            Filters = new Dictionary<string, ConditionNode> { ["m"] = ConditionNode.Compare("Type", CompareOp.Equals, type) },
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(Totals("إجمالي الوارد للصنف", TypeIn, "إجمالي الوارد"));
        x.D.Queries.Add(Totals("إجمالي الصادر للصنف", TypeOut, "إجمالي الصادر"));

        // stock statement: per-item in/out totals, derived balance, thresholds, and the status
        // text computed by the «حالة المخزون» operation column (evaluated after grouping).
        OperationBinding StockInputs() => new()
        {
            OperationId = x.Ops["StockStatus"].OperationId,
            Inputs = { ["Balance"] = "m.BalanceEffect", ["MinStock"] = "t.MinStock", ["ReorderPoint"] = "t.ReorderPoint" }
        };
        QueryColumn Grp(string alias, string field, string caption) => new() { Alias = alias, Field = field, GroupBy = true, Caption = caption };
        // NOTE: alias Filters land in SQL WHERE, which would drop items having movements in only
        // one direction; the statement therefore uses one unfiltered LEFT JOIN (derived balance).
        // Per-direction totals live in the dedicated «إجمالي الوارد/الصادر للصنف» queries.
        var statement = new QueryDef
        {
            Name = "كشف المخزون",
            TableId = items.Id,
            Joins =
            [
                new QueryJoin { Alias = "m", TableId = mv.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Movement}.ItemID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
            ],
            Columns =
            [
                Grp("t", "Code", "رقم الصنف"),
                Grp("t", "Name", "اسم الصنف"),
                Grp("t", "ItemType", "نوع الصنف"),
                Grp("t", "Unit", "الوحدة"),
                Grp("t", "MinStock", "الحد الأدنى"),
                Grp("t", "ReorderPoint", "حد إعادة الطلب"),
                new QueryColumn { Alias = "m", Field = "BalanceEffect", Aggregate = QueryAggregate.Sum, Caption = "الكمية المتبقية" },
                Grp("t", "Notes", "ملاحظات"),
                new QueryColumn { Caption = "حالة المخزون", Operation = StockInputs() }
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(statement);
        x.Q[statement.Name] = statement;

        // alert lists for the dashboard: same shape, rows classified by a boolean operation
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
                Joins =
                [
                    new QueryJoin { Alias = "m", TableId = mv.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Movement}.ItemID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
                ],
                Columns =
                [
                    Grp("t", "Code", "رقم الصنف"),
                    Grp("t", "Name", "اسم الصنف"),
                    Grp("t", "ItemType", "نوع الصنف"),
                    Grp("t", "Unit", "الوحدة"),
                    Grp("t", "MinStock", "الحد الأدنى"),
                    Grp("t", "ReorderPoint", "حد إعادة الطلب"),
                    new QueryColumn { Alias = "m", Field = "BalanceEffect", Aggregate = QueryAggregate.Sum, Caption = "الكمية المتبقية" }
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

        // item ledger: movements in chronological order (secondary: padded movement number = insertion order)
        var hist = new QueryDef
        {
            Name = "سجل حركة الصنف",
            TableId = mv.Id,
            Columns =
            [
                new QueryColumn { Alias = "t", Field = "MovementNumber", Caption = "رقم الحركة" },
                new QueryColumn { Alias = "t", Field = "MovementDate", Caption = "التاريخ" },
                new QueryColumn { Alias = "t", Field = "Type", Caption = "النوع" },
                new QueryColumn { Alias = "t", Field = "ItemNameSnapshot", Caption = "الصنف" },
                new QueryColumn { Alias = "t", Field = "Quantity", Caption = "الكمية" },
                new QueryColumn { Alias = "t", Field = "BalanceEffect", Caption = "الأثر على الرصيد" },
                new QueryColumn { Alias = "t", Field = "Supplier", Caption = "المورد" },
                new QueryColumn { Alias = "t", Field = "Recipient", Caption = "الجهة المستلمة" },
                new QueryColumn { Alias = "t", Field = "DocumentNumber", Caption = "رقم المستند" }
            ],
            Sort =
            [
                new QuerySort { Alias = "t", Field = "MovementDate" },
                new QuerySort { Alias = "t", Field = "MovementNumber" }
            ],
            Limit = 5000
        };
        x.D.Queries.Add(hist);
    }

    // ================================================================== rules
    private static void Rules(Ctx x)
    {
        var mv = x[Movement];
        x.D.Rules.Add(new RuleDef
        {
            Name = "حساب الأثر على الرصيد", TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "BalanceEffect").Id, Value = "=IF(Type=\"صادر\",-Quantity,Quantity)" }] }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "نوع الحركة مطلوب", TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 2,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Compare("Type", CompareOp.IsEmpty, null),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "نوع الحركة مطلوب (وارد أو صادر)." }]
            }]
        });

        // A movement must identify its item either by relation or by snapshot text (unregistered items).
        x.D.Rules.Add(new RuleDef
        {
            Name = "بيانات الصنف مطلوبة", TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 3,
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
            Name = "تأكيد تسجيل الحركة", TableId = mv.Id, Triggers = [RuleTrigger.AfterSave], Priority = 4,
            Branches = [new RuleBranch
            {
                Condition = null,
                Effects = [new RuleEffect { Type = RuleEffectType.Notify, Message = "تم تسجيل حركة {Type} للصنف {ItemNameSnapshot} بكمية {Quantity}." }]
            }]
        });
    }

    // ================================================================== stock operations (pure, reusable)
    // Bound from queries (status column / alert filters); every role gets "operation:{id}" in Roles().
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


    // ================================================================== workflows (notification only)
    private static void Workflows(Ctx x)
    {
        var mv = x[Movement];
        TemplateEnrichment.AddStatusWorkflow(x.D, mv, "Type", TypeIn,
            "إشعار وارد جديد", "سُجل وارد {MovementNumber} للصنف {ItemNameSnapshot} بكمية {Quantity}");
        TemplateEnrichment.AddStatusWorkflow(x.D, mv, "Type", TypeOut,
            "إشعار صادر جديد", "سُجل صادر {MovementNumber} للصنف {ItemNameSnapshot} بكمية {Quantity}");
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
        DesignOps.AddNav(d, "المخزون", NavTargetType.Screen, sc["stock"].Id, "∑");
        DesignOps.AddNav(d, "البحث", NavTargetType.Screen, sc["search"].Id, "🔍");
        DesignOps.AddNav(d, "الإعدادات", NavTargetType.Screen, sc["settings"].Id, "🛠");
        DesignOps.EnsureStandardNavigation(d); // «التقارير» group + tasks, unified search, notifications (8th destination)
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
            Role("مدير النظام", "إدارة كل بيانات وإعدادات المخزن والنسخ الاحتياطي داخل هذا النظام فقط (الاستعادة لدى مدير المنصة فقط)؛ ليس مديراً للمنصة.",
                SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup | SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks | SystemPermission.DesignReports | SystemPermission.ManageReports,
                admin, "newwarehouse:doc.in", "newwarehouse:doc.out", "newwarehouse:itemcard"),
            Role("أمين المخزن", "إدارة الأصناف وتسجيل وتعديل وحذف كل حركات الوارد والصادر والإعدادات.",
                SystemPermission.Run | SystemPermission.ManageTasks, keeper, "newwarehouse:doc.in", "newwarehouse:doc.out", "newwarehouse:itemcard"),
            Role("مسؤول الوارد", "تسجيل حركات الوارد والأصناف. ملاحظة: الوارد والصادر في سجل واحد، فلا يفصل المحرك صلاحيات الحذف حسب النوع.",
                SystemPermission.Run, inbound, "newwarehouse:doc.in", "newwarehouse:itemcard"),
            Role("مسؤول الصادر", "تسجيل حركات الصادر والأصناف. ملاحظة: الوارد والصادر في سجل واحد، فلا يفصل المحرك صلاحيات الحذف حسب النوع.",
                SystemPermission.Run, outbound, "newwarehouse:doc.out", "newwarehouse:itemcard"),
            Role("قراءة فقط", "عرض وطباعة وتصدير التقارير والاستعلامات دون أي تعديل.",
                SystemPermission.Run, reader, "newwarehouse:itemcard"),
        ];
    }
}
