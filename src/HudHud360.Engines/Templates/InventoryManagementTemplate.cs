using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Importable template «نظام إدارة المخزون الاحترافي» (Product ID: InventoryManagement).
/// A complete, production-ready inventory system built entirely on the platform's existing
/// engines (tables → SQLite, forms/screens, rules, reports, queries, actions, RBAC). Structure
/// only — no demo or operational data is inserted.
///
/// Data model: Items, Movement (a single log recording both وارد and صادر with a Type field),
/// Settings, OperationLog. The running balance of every item is NOT stored as an editable value:
/// it is derived from the posted movements and computed on demand by a multi-table query
/// (SUM of the signed BalanceEffect), so it is always correct, never manually editable, and
/// stays correct after edits/deletes. Balances are viewed through the platform's runtime
/// «الاستعلامات» page (which appears automatically when the design has queries).
///
/// Each item uses a single unit, so quantities are summed only within that unit — no cross-unit
/// aggregation is ever performed, which keeps the balance unit-safe by construction.
/// </summary>
public static class InventoryManagementTemplate
{
    public const string Id = "InventoryManagement";
    public const string Name = "نظام إدارة المخزون الاحترافي";
    public const string SystemName = "مخزن احترافي";

    // fixed internal names
    private const string Categories = "Categories", Items = "Items", Movement = "Movement",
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
        public TableDef this[string name] => T[name];
        public FieldDef F(string table, string field) => T[table].Field(field) ?? throw new InvalidOperationException($"{table}.{field}");
    }

    public static TemplateResult Build()
    {
        var x = new Ctx();
        var d = x.D;
        d.Theme = new ThemeDef
        {
            Name = "مخزن احترافي", IsDark = true, Primary = "#F5A623", Accent = "#F5A623",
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
        Table(x, Categories, "التصنيفات", "🗂",
            "Code|رمز التصنيف|text!;Name|اسم التصنيف|text*;IsActive|نشط|bool;Description|الوصف|long",
            "تصنيفات هرمية للأصناف (تصنيف أب اختياري).");
        Table(x, Items, "الأصناف", "📦",
            "Code|رمز الصنف|text*!;Name|اسم الصنف|text*;Unit|الوحدة|choice(قطعة/كيلو/متر/لتر/عبوة/صندوق);" +
            "ReorderLevel|حد إعادة الطلب|dec;MinStock|الحد الأدنى|dec;IsActive|نشط|bool;Barcode|الباركود|barcode;Description|الوصف|long",
            "كل صنف له وحدة واحدة؛ تُحصَر الكميات بتلك الوحدة فلا يحصل جمع على وحدات مختلفة. الرصيد يُستمد من حركات المخزون ولا يُخزَّن كقيمة قابلة للتعديل.");
        Table(x, Movement, "حركات المخزون", "↔",
            "MovementNumber|رقم الحركة|auto(MOV);Type|نوع الحركة|choice(وارد/صادر)*;MovementDate|تاريخ الحركة|date*;" +
            "Quantity|الكمية|dec*;BalanceEffect|الأثر على الرصيد|dec;Notes|ملاحظات|long",
            "سجل شامل للوارد والصادر. الرصيد = مجموع الأثر الموقّع (وارد +، صادر −) للحركات المرحّلة لكل صنف. BalanceEffect يُحسب تلقائياً عند الحفظ ولا يُعدَّل يدوياً.");
        Table(x, Settings, "إعدادات المخزون", "🛠",
            "AllowNegativeStock|السماح بالرصيد السالب|bool;QuantityDecimals|منازل الكميات العشرية|int;LowStockAlert|تنبيه انخفاض الكمية|bool;CurrencySymbol|رمز العملة|text;Notes|ملاحظات|long",
            "سجل واحد نشط. تُطبَّق القيم الافتراضية عند الغياب: السماح بالسالب، ٣ منازل، التنبيه مفعّل.");
        Table(x, OperationLog, "سجل التشغيل", "🛡",
            "Action|الإجراء|text*;TargetTable|الجدول|text;TargetRecord|السجل|text;Details|التفاصيل|long;PerformedBy|المُجري|text;PerformedAt|وقت التنفيذ|datetime",
            "سجل عمليات المخزون اليدوية. يُسجَّل أيضاً في سجل التدقيق المدمج بالمنصة تلقائياً.");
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
        Rel(x, Categories, Categories, "ParentCategoryID", "التصنيف الأب", del: ReferentialAction.SetNull);
        Rel(x, Categories, Items, "CategoryID", "التصنيف");
        Rel(x, Items, Movement, "ItemID", "الصنف", required: true, del: ReferentialAction.Cascade);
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

        x.F(Items, "ReorderLevel").Settings.Min = 0;
        x.F(Items, "MinStock").Settings.Min = 0;
        x.F(Movement, "Quantity").Settings.Min = 0;
        x.F(Movement, "MovementDate").DefaultValue = "=TODAY()";
        x.F(Settings, "AllowNegativeStock").DefaultValue = "true";
        x.F(Settings, "QuantityDecimals").DefaultValue = "3";
        x.F(Settings, "QuantityDecimals").Settings.Min = 0; x.F(Settings, "QuantityDecimals").Settings.Max = 6;
        x.F(Settings, "LowStockAlert").DefaultValue = "true";
        x.F(Settings, "CurrencySymbol").DefaultValue = "ر.س";
        x.F(OperationLog, "PerformedAt").DefaultValue = "=NOW()";

        // BalanceEffect is engine-computed: read-only, never hand-edited.
        ReadOnly(x[Movement], "BalanceEffect", "MovementNumber");
        x.F(Movement, "MovementNumber").HiddenInLists = true;
        x.F(Movement, "ItemID").HiddenInLists = false;

        Order(x[Categories], "Code", "Name", "ParentCategoryID", "IsActive", "Description");
        Order(x[Items], "Code", "Name", "CategoryID", "Unit", "ReorderLevel", "MinStock", "IsActive", "Barcode", "Description");
        Order(x[Movement], "MovementNumber", "MovementDate", "Type", "ItemID", "Quantity", "BalanceEffect", "Notes");
        Order(x[Settings], "AllowNegativeStock", "QuantityDecimals", "LowStockAlert", "CurrencySymbol", "Notes");
        Order(x[OperationLog], "PerformedAt", "Action", "TargetTable", "TargetRecord", "PerformedBy", "Details");

        x[Categories].DisplayFieldId = x.F(Categories, "Name").Id;
        x[Items].DisplayFieldId = x.F(Items, "Name").Id;
        x[Movement].DisplayFieldId = x.F(Movement, "MovementNumber").Id;
        x[Settings].DisplayFieldId = x.F(Settings, "CurrencySymbol").Id;
        x[OperationLog].DisplayFieldId = x.F(OperationLog, "Action").Id;

        IndexDef Ix(string table, bool unique, params string[] fields) => new() { Name = string.Join("_", fields), Unique = unique, FieldIds = fields.Select(f => x.F(table, f).Id).ToList() };
        x[Movement].Indexes.Add(Ix(Movement, false, "ItemID", "MovementDate"));
        x[Movement].Indexes.Add(Ix(Movement, false, "Type", "MovementDate"));
        x[Movement].Indexes.Add(Ix(Movement, false, "ItemID", "Type"));
        x[Items].Indexes.Add(Ix(Items, false, "Code"));
        x.F(Movement, "MovementDate").Indexed = true;
        x.F(Items, "Code").Indexed = true;
    }

    // ================================================================== forms
    private static FormFieldDef FF(Ctx x, string table, string field, string? label = null, bool ro = false, bool hidden = false, string? def = null, int span = 1, bool? required = null) =>
        new() { FieldId = x.F(table, field).Id, Label = label, ReadOnly = ro || x.F(table, field).ReadOnly, Hidden = hidden, DefaultValue = def, ColumnSpan = span, Required = required };

    private static FormDef MovementForm(Ctx x)
    {
        var f = new FormDef { Name = "MovementForm", Title = "حركة مخزون", TableId = x[Movement].Id, Width = 620, AllowDrafts = false };
        var sec = new FormSection { Title = "حركة المخزون", Columns = 2 };
        sec.Fields.Add(FF(x, Movement, "MovementNumber", "رقم الحركة", ro: true));
        sec.Fields.Add(FF(x, Movement, "Type", "نوع الحركة", required: true));
        sec.Fields.Add(FF(x, Movement, "ItemID", "الصنف", required: true));
        sec.Fields.Add(FF(x, Movement, "MovementDate", "تاريخ الحركة"));
        sec.Fields.Add(FF(x, Movement, "Quantity", "الكمية", required: true));
        sec.Fields.Add(FF(x, Movement, "BalanceEffect", "الأثر على الرصيد", ro: true));
        sec.Fields.Add(FF(x, Movement, "Notes", "ملاحظات", span: 2));
        f.Sections.Add(sec);
        x.D.Forms.Add(f);
        return f;
    }

    private static (FormDef Movement, Dictionary<string, FormDef> ByTable) Forms(Ctx x)
    {
        var mv = MovementForm(x);
        var byTable = new Dictionary<string, FormDef>();
        foreach (var name in new[] { Categories, Items, Settings, OperationLog })
        {
            var f = DesignOps.GenerateForm(x.D, x[name]);
            byTable[name] = f;
        }
        byTable[Items].ChildRelationIds = [x.Rel[$"{Movement}.ItemID"].Id];
        byTable[Items].Width = 720;
        byTable[OperationLog].AllowDrafts = false;
        byTable[Settings].AllowDrafts = false;
        return (mv, byTable);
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

    // ================================================================== screens (8)
    private static Dictionary<string, ScreenDef> Screens(Ctx x, (FormDef Movement, Dictionary<string, FormDef> ByTable) forms)
    {
        var sc = new Dictionary<string, ScreenDef>();
        var mv = forms.Movement;
        sc["dashboard"] = Dashboard(x);
        sc["items"] = ItemsScreen(x, forms.ByTable[Items]);
        sc["in"] = MovementScreen(x, "InboundScreen", "الوارد", "📥", mv, TypeIn);
        sc["out"] = MovementScreen(x, "OutboundScreen", "الصادر", "📤", mv, TypeOut);
        sc["stock"] = StockScreen(x);
        sc["search"] = SearchScreen(x);
        sc["settings"] = SettingsScreen(x, forms.ByTable[Settings]);
        // reports group is added automatically by EnsureStandardNavigation (Design.Reports.Count > 0)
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
        var filter = ConditionNode.Compare("Type", CompareOp.Equals, type);
        s.Components.Add(Grid("grid", t, form, 20, 154, 1160, 560, filter, "MovementNumber,MovementDate,Type,ItemID,Quantity,BalanceEffect,Notes"));
        Z(s);
        return s;
    }

    private static ScreenDef ItemsScreen(Ctx x, FormDef form)
    {
        var s = ListScreen(x, Items, form);
        var t = x[Items];
        s.Components.Add(Btn("btnDeactivate", 1030, 70, 150, "تعطيل الصنف",
            A(ActionType.SetField, ("TableId", t.Id), ("Field", "IsActive"), ("Value", "false")),
            A(ActionType.Refresh, ("Target", "grid"))));
        s.Components.Add(Btn("btnLowStock", 20, 70, 150, "منخفضة الكمية",
            A(ActionType.Filter, ("Target", "grid"), ("Field", "ReorderLevel"), ("Operator", "GreaterThan"), ("Value", "=[ReorderLevel]"))));
        if (s.FindComponent("grid") is { } g) { g.Height = 590; g.Props[PropKeys.Columns] = "Code,Name,CategoryID,Unit,ReorderLevel,MinStock,IsActive"; }
        Z(s);
        return s;
    }

    private static ScreenDef StockScreen(Ctx x)
    {
        var s = Screen(x, "StockScreen", "المخزون", "∑", ScreenKind.Dashboard);
        var items = x[Items]; var mv = x[Movement];
        s.Components.Add(Title("المخزون"));
        var hint = C(ComponentType.Label, "lblHint", 20, 104, 1160, 50,
            "الأرصدة تُحسب مباشرةً من حركات المخزون (وارد +، صادر −) ولا تُخزَّن كقيمة قابلة للتعديل. لعرض رصيد كل صنف افتح صفحة «الاستعلامات» ← «رصيد الصنف»، أو راجع تقرير «الأرصدة الحالية».");
        hint.Props[PropKeys.FontSize] = "13";
        s.Components.Add(hint);
        // base-table KPIs ( Movement table — single table, safe to aggregate )
        ComponentDef Kpi(string name, double kx, double ky, string text, TableDef t, AggregateKind agg, string? valueField, ConditionNode? filter, string icon)
        {
            var k = C(ComponentType.Kpi, name, kx, ky, 280, 110, text);
            k.Props[PropKeys.TableId] = t.Id; k.Props[PropKeys.Aggregate] = agg.ToString(); k.Props[PropKeys.Icon] = icon;
            if (valueField is not null) k.Props[PropKeys.ValueFieldId] = t.Field(valueField)!.Id;
            if (filter is not null) k.Props[PropKeys.Filter] = Json.Serialize(filter, false);
            k.Props[PropKeys.Format] = "#,0.###";
            return k;
        }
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
        s.Height = 820;
        Z(s);
        return s;
    }

    private static ScreenDef SearchScreen(Ctx x)
    {
        var s = Screen(x, "SearchScreen", "البحث", "🔍");
        s.Components.Add(Title("البحث"));
        var hint = C(ComponentType.Label, "lblHint", 20, 104, 1160, 28,
            "البحث الموحّد في المنصة يشمل جميع الجداول. اختر الجدول أدناه للتصفية الفورية.");
        hint.Props[PropKeys.FontSize] = "13";
        s.Components.Add(hint);
        var cb = C(ComponentType.ComboBox, "cmbTable", 20, 62, 280, 36);
        cb.Props[PropKeys.TableId] = x[Items].Id;
        cb.Props[PropKeys.Placeholder] = "الصنف (اختر للتبديل)";
        var box = C(ComponentType.SearchBox, "txtSearch", 310, 62, 400, 36);
        box.Props[PropKeys.TargetComponent] = "grid"; box.Props[PropKeys.Placeholder] = "ابحث بالنص...";
        s.Components.AddRange([cb, box]);
        s.Components.Add(Grid("grid", x[Items], null, 20, 150, 1160, 560, columns: "Code,Name,CategoryID,Unit,IsActive"));
        Z(s);
        return s;
    }

    private static ScreenDef SettingsScreen(Ctx x, FormDef form)
    {
        var s = ListScreen(x, Settings, form);
        var t = x[Settings];
        s.Components.Add(Title("إعدادات المخزون"));
        s.Components.Add(Btn("btnBackup", 20, 70, 150, "نسخ احتياطي", A(ActionType.Backup)));
        s.Components.Add(Btn("btnRestore", 180, 70, 150, "استعادة نسخة", A(ActionType.Confirm, ("Message", "ستستعيد آخر نسخة احتياطية وتحل محل البيانات الحالية. متابعة؟")), A(ActionType.RestoreBackup)));
        if (s.FindComponent("grid") is { } g) g.Props[PropKeys.Columns] = "AllowNegativeStock,QuantityDecimals,LowStockAlert,CurrencySymbol,Notes";
        Z(s);
        return s;
    }

    private static ScreenDef Dashboard(Ctx x)
    {
        var s = Screen(x, "InventoryDashboard", "الرئيسية", "📊", ScreenKind.Dashboard);
        var items = x[Items]; var mv = x[Movement];
        s.Components.Add(Title("لوحة إدارة المخزون"));
        ComponentDef Kpi(string name, double kx, double ky, string text, TableDef t, AggregateKind agg, string? valueField, ConditionNode? filter, string icon)
        {
            var k = C(ComponentType.Kpi, name, kx, ky, 280, 110, text);
            k.Props[PropKeys.TableId] = t.Id; k.Props[PropKeys.Aggregate] = agg.ToString(); k.Props[PropKeys.Icon] = icon;
            if (valueField is not null) k.Props[PropKeys.ValueFieldId] = t.Field(valueField)!.Id;
            if (filter is not null) k.Props[PropKeys.Filter] = Json.Serialize(filter, false);
            k.Props[PropKeys.Format] = "#,0.###";
            return k;
        }
        ConditionNode Type(string v) => ConditionNode.Compare("Type", CompareOp.Equals, v);
        var kItems = Kpi("kpiItems", 20, 110, "إجمالي الأصناف", items, AggregateKind.Count, null, ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "📦");
        var kIn = Kpi("kpiIn", 310, 110, "إجمالي الوارد", mv, AggregateKind.Sum, "Quantity", Type(TypeIn), "📥");
        var kOut = Kpi("kpiOut", 600, 110, "إجمالي الصادر", mv, AggregateKind.Sum, "Quantity", Type(TypeOut), "📤");
        var kNet = Kpi("kpiNet", 890, 110, "صافي الحركة", mv, AggregateKind.Sum, "BalanceEffect", null, "⇄");
        var kMov = Kpi("kpiMov", 20, 230, "إجمالي الحركات", mv, AggregateKind.Count, null, null, "↔");
        foreach (var k in new[] { kItems, kMov }) k.Props[PropKeys.Format] = "#,0";
        var byType = C(ComponentType.Chart, "chartType", 20, 360, 570, 300, "الكميات حسب نوع الحركة");
        byType.Props[PropKeys.TableId] = mv.Id; byType.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byType.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byType.Props[PropKeys.GroupFieldId] = mv.Field("Type")!.Id;
        byType.Props[PropKeys.ChartType] = "Bar";
        var byMonth = C(ComponentType.Chart, "chartMonth", 610, 360, 570, 300, "الكميات شهرياً");
        byMonth.Props[PropKeys.TableId] = mv.Id; byMonth.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum);
        byMonth.Props[PropKeys.ValueFieldId] = mv.Field("Quantity")!.Id; byMonth.Props[PropKeys.GroupFieldId] = mv.Field("MovementDate")!.Id;
        byMonth.Props[PropKeys.ChartType] = "Line"; byMonth.Props[PropKeys.Period] = "month";
        var recent = Grid("gridRecent", mv, null, 20, 680, 1160, 220, columns: "MovementNumber,MovementDate,Type,ItemID,Quantity,BalanceEffect", readOnly: true);
        s.Components.AddRange([kItems, kIn, kOut, kNet, kMov, byType, byMonth, recent]);
        s.Height = 920;
        Z(s);
        return s;
    }

    // ================================================================== reports (11)
    private static void Reports(Ctx x)
    {
        void R(string name, string title, string table, string columns, ConditionNode? filter = null, string? sort = null, string? group = null, bool landscape = false, params string[] totals)
        {
            var t = x[table];
            var r = new ReportDef { Name = name, Title = title, TableId = t.Id, Filter = filter, GroupBy = group, Landscape = landscape,
                Signatures = ["أمين المخزن", "المراجع", "المعتمد"], RightToLeft = true };
            foreach (var c in columns.Split(','))
                r.Columns.Add(new ReportColumn { Path = c, Header = t.Field(c)?.DisplayName ?? c, Aggregate = totals.Contains(c) ? AggregateKind.Sum : AggregateKind.None });
            if (sort is not null) foreach (var p in sort.Split(',')) r.Sort.Add(new SortSpec { Path = p.TrimStart('-'), Descending = p.StartsWith('-') });
            x.D.Reports.Add(r);
        }
        // 7 basic
        R("RptItems", "دليل الأصناف", Items, "Code,Name,CategoryID,Unit,ReorderLevel,MinStock,IsActive,Description", sort: "Code");
        R("RptInactiveItems", "الأصناف المعطّلة", Items, "Code,Name,CategoryID,Unit", ConditionNode.Compare("IsActive", CompareOp.Equals, "false"), "Code");
        R("RptInbound", "حركة الوارد", Movement, "MovementNumber,MovementDate,Type,ItemID.Name,Quantity,BalanceEffect,Notes", ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), "MovementDate", landscape: true, totals: "Quantity");
        R("RptOutbound", "حركة الصادر", Movement, "MovementNumber,MovementDate,Type,ItemID.Name,Quantity,BalanceEffect,Notes", ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), "MovementDate", landscape: true, totals: "Quantity");
        R("RptMovements", "سجل حركات المخزون", Movement, "MovementNumber,MovementDate,Type,ItemID.Name,Quantity,BalanceEffect,Notes", sort: "MovementDate", landscape: true, totals: "BalanceEffect");
        R("RptLowStock", "الأصناف منخفضة الكمية", Items, "Code,Name,CategoryID,Unit,ReorderLevel,MinStock", ConditionNode.Compare("ReorderLevel", CompareOp.GreaterThan, "0"), "Code");
        R("RptMovementsByItem", "حركات المخزون حسب الصنف", Movement, "MovementDate,MovementNumber,Type,Quantity,BalanceEffect", sort: "ItemID,MovementDate", group: "ItemID", landscape: true, totals: "BalanceEffect");
        // 4 enhanced
        R("RptBalances", "الأرصدة الحالية", Movement, "ItemID.Name,BalanceEffect", sort: "ItemID", group: "ItemID", landscape: true, totals: "BalanceEffect");
        R("RptNegativeBalances", "الأرصدة السالبة", Movement, "ItemID.Name,BalanceEffect", ConditionNode.Compare("BalanceEffect", CompareOp.LessThan, "0"), "ItemID", group: "ItemID", landscape: true, totals: "BalanceEffect");
        R("RptInboundMonthly", "الوارد حسب الشهر", Movement, "MovementDate,MovementNumber,ItemID.Name,Quantity", ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), "MovementDate", group: "MovementDate", landscape: true, totals: "Quantity");
        R("RptOutboundMonthly", "الصادر حسب الشهر", Movement, "MovementDate,MovementNumber,ItemID.Name,Quantity", ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), "MovementDate", group: "MovementDate", landscape: true, totals: "Quantity");
    }

    // ================================================================== queries (balance via SQL)
    private static void Queries(Ctx x)
    {
        var items = x[Items]; var mv = x[Movement];
        // Balance per item: base Items, join Movement, SUM(signed BalanceEffect), grouped by item.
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
                new QueryColumn { Alias = "t", Field = "Code", GroupBy = true, Caption = "رمز الصنف" },
                new QueryColumn { Alias = "t", Field = "Name", GroupBy = true, Caption = "اسم الصنف" },
                new QueryColumn { Alias = "t", Field = "Unit", GroupBy = true, Caption = "الوحدة" },
                new QueryColumn { Alias = "m", Field = "BalanceEffect", Aggregate = QueryAggregate.Sum, Caption = "الرصيد" }
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        };
        x.D.Queries.Add(bal);

        // Movement history with item name: base Movement, join Items for the display name.
        var hist = new QueryDef
        {
            Name = "حركة الصنف",
            TableId = mv.Id,
            Joins =
            [
                new QueryJoin { Alias = "i", TableId = items.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Movement}.ItemID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
            ],
            Columns =
            [
                new QueryColumn { Alias = "t", Field = "MovementNumber", Caption = "رقم الحركة" },
                new QueryColumn { Alias = "t", Field = "MovementDate", Caption = "التاريخ" },
                new QueryColumn { Alias = "t", Field = "Type", Caption = "النوع" },
                new QueryColumn { Alias = "i", Field = "Name", Caption = "الصنف" },
                new QueryColumn { Alias = "t", Field = "Quantity", Caption = "الكمية" },
                new QueryColumn { Alias = "t", Field = "BalanceEffect", Caption = "الأثر على الرصيد" }
            ],
            Sort = [new QuerySort { Alias = "t", Field = "MovementDate", Descending = true }],
            Limit = 5000
        };
        x.D.Queries.Add(hist);

        // ---- additional runnable queries (enrichment) ----
        TemplateEnrichment.AddQuery(x.D, mv, "حركات الوارد", "MovementNumber,MovementDate,ItemID,Quantity,BalanceEffect,Notes",
            ConditionNode.Compare("Type", CompareOp.Equals, TypeIn), "MovementDate");
        TemplateEnrichment.AddQuery(x.D, mv, "حركات الصادر", "MovementNumber,MovementDate,ItemID,Quantity,BalanceEffect,Notes",
            ConditionNode.Compare("Type", CompareOp.Equals, TypeOut), "MovementDate");
        TemplateEnrichment.AddQuery(x.D, mv, "حركات بأثر سالب", "MovementNumber,MovementDate,Type,ItemID,Quantity,BalanceEffect",
            ConditionNode.Compare("BalanceEffect", CompareOp.LessThan, "0"), "-MovementDate");
        TemplateEnrichment.AddQuery(x.D, items, "أصناف بحد إعادة طلب", "Code,Name,CategoryID,Unit,ReorderLevel,MinStock,IsActive",
            ConditionNode.Compare("ReorderLevel", CompareOp.GreaterThan, "0"), "Code");
        TemplateEnrichment.AddGroupQuery(x.D, mv, "الحركات حسب النوع", "Type", "Quantity", QueryAggregate.Sum, "إجمالي الكمية");
        TemplateEnrichment.AddGroupQuery(x.D, mv, "إجمالي الوارد حسب الصنف", "ItemID", "Quantity", QueryAggregate.Sum, "إجمالي الوارد",
            ConditionNode.Compare("Type", CompareOp.Equals, TypeIn));
        TemplateEnrichment.AddGroupQuery(x.D, mv, "إجمالي الصادر حسب الصنف", "ItemID", "Quantity", QueryAggregate.Sum, "إجمالي الصادر",
            ConditionNode.Compare("Type", CompareOp.Equals, TypeOut));
    }

    // ================================================================== rules (record-scoped)
    private static void Rules(Ctx x)
    {
        var mv = x[Movement]; var items = x[Items];
        // BalanceEffect is derived: signed effect of each movement (وارد +، صادر −).
        var bal = new RuleDef
        {
            Name = "حساب الأثر على الرصيد", TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Movement, "BalanceEffect").Id, Value = "=IF(Type=\"صادر\",-Quantity,Quantity)" }] }]
        };
        x.D.Rules.Add(bal);

        // Quantity must be positive.
        x.D.Rules.Add(new RuleDef
        {
            Name = "الكمية موجبة", TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 2,
            Branches = [new RuleBranch { Condition = ConditionNode.Compare("Quantity", CompareOp.LessOrEqual, "0"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الكمية يجب أن تكون أكبر من الصفر." }] }]
        });

        // Type is required.
        x.D.Rules.Add(new RuleDef
        {
            Name = "نوع الحركة مطلوب", TableId = mv.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 3,
            Branches = [new RuleBranch { Condition = ConditionNode.Compare("Type", CompareOp.IsEmpty, null),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "نوع الحركة مطلوب (وارد أو صادر)." }] }]
        });

        // Confirmation notification on save.
        x.D.Rules.Add(new RuleDef
        {
            Name = "تأكيد تسجيل الحركة", TableId = mv.Id, Triggers = [RuleTrigger.AfterSave], Priority = 5,
            Branches = [new RuleBranch { Condition = null,
                Effects = [new RuleEffect { Type = RuleEffectType.Notify, Message = "تم تسجيل حركة {Type} للصنف {ItemID} بكمية {Quantity}." }] }]
        });

        // Item code required at save.
        x.D.Rules.Add(new RuleDef
        {
            Name = "رمز الصنف مطلوب", TableId = items.Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch { Condition = ConditionNode.Compare("Code", CompareOp.IsEmpty, null),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "رمز الصنف مطلوب." }] }]
        });
    }

    // ================================================================== workflows
    private static void Workflows(Ctx x)
    {
        var mv = x[Movement];
        void Wf(string value, string name, string title, string body)
        {
            var wf = new WorkflowDef { Name = name, Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.StatusChanged, TableId = mv.Id, FieldId = mv.Field("Type")!.Id, Value = value } };
            wf.Steps.Add(new WorkflowStep { Name = "إشعار", Type = WorkflowStepType.Notify, Params = new Dictionary<string, string> { ["Title"] = title, ["Body"] = body } });
            x.D.Workflows.Add(wf);
        }
        Wf(TypeIn, "إشعار وارد", "حركة وارد مسجلة: {MovementNumber}", "للصنف {ItemID} بكمية {Quantity}");
        Wf(TypeOut, "إشعار صادر", "حركة صادر مسجلة: {MovementNumber}", "للصنف {ItemID} بكمية {Quantity}");
    }

    // ================================================================== navigation
    private static void Navigation(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var d = x.D;
        d.HomeScreenId = sc["dashboard"].Id;
        DesignOps.AddNav(d, "الرئيسية", NavTargetType.Screen, sc["dashboard"].Id, "📊");
        var stock = DesignOps.AddNav(d, "المخزون", NavTargetType.Group, null, "∑");
        DesignOps.AddNav(d, "الأصناف", NavTargetType.Screen, sc["items"].Id, "📦", stock);
        DesignOps.AddNav(d, "المخزون", NavTargetType.Screen, sc["stock"].Id, "∑", stock);
        var ops = DesignOps.AddNav(d, "الحركات", NavTargetType.Group, null, "↔");
        DesignOps.AddNav(d, "الوارد", NavTargetType.Screen, sc["in"].Id, "📥", ops);
        DesignOps.AddNav(d, "الصادر", NavTargetType.Screen, sc["out"].Id, "📤", ops);
        DesignOps.AddNav(d, "البحث", NavTargetType.Screen, sc["search"].Id, "🔍");
        DesignOps.AddNav(d, "الإعدادات", NavTargetType.Screen, sc["settings"].Id, "🛠");
        DesignOps.EnsureStandardNavigation(d); // reports group, tasks, unified search, notifications
        DesignOps.AddNav(d, "سجل التدقيق", NavTargetType.Audit, null, "🛡");
    }

    // ================================================================== roles
    private static List<RoleTemplate> Roles(Ctx x)
    {
        Dictionary<string, TablePermission> All(TablePermission p) => x.T.Keys.ToDictionary(k => k, _ => p);
        RoleTemplate Role(string name, string description, SystemPermission sys, Dictionary<string, TablePermission> tables, params string[] keys) =>
            new() { Name = name, Description = description, System = sys, TablesByName = tables, Actions = keys.ToDictionary(k => k, _ => true) };
        void Set(Dictionary<string, TablePermission> t, TablePermission p, params string[] names) { foreach (var n in names) t[n] = p; }

        var admin = All(Full);
        Set(admin, RO, Movement); // movements are view-only for admin except via full elsewhere
        var keeper = All(RO);
        Set(keeper, RWD, Items, Categories);
        Set(keeper, RWD, Movement);
        Set(keeper, RW, Settings, OperationLog);
        var inbound = All(RO);
        Set(inbound, RWD, Movement);
        Set(inbound, RW, Items, Categories);
        var outbound = All(RO);
        Set(outbound, RWD, Movement);
        Set(outbound, RW, Items, Categories);
        var reader = All(RO);

        return
        [
            Role("مدير النظام", "إدارة كل بيانات وإعدادات المخزون والنسخ الاحتياطي داخل هذا النظام فقط (الاستعادة لدى مدير المنصة فقط)؛ ليس مديراً للمنصة.",
                SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup | SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks | SystemPermission.DesignReports | SystemPermission.ManageReports,
                admin, "inventory:doc.in", "inventory:doc.out", "inventory:itemcard", "inventory:rebuild", "inventory:integrity"),
            Role("أمين المخزن", "إدارة الأصناف والتصنيفات وتسجيل كل حركات الوارد والصادر والإعدادات.",
                SystemPermission.Run | SystemPermission.ManageTasks, keeper, "inventory:doc.in", "inventory:doc.out", "inventory:itemcard"),
            Role("مسؤول الوارد", "تسجيل حركات الوارد والأصناف.",
                SystemPermission.Run, inbound, "inventory:doc.in", "inventory:itemcard"),
            Role("مسؤول الصادر", "تسجيل حركات الصادر والأصناف.",
                SystemPermission.Run, outbound, "inventory:doc.out", "inventory:itemcard"),
            Role("قراءة فقط", "عرض وطباعة وتصدير التقارير والاستعلامات دون أي تعديل.",
                SystemPermission.Run, reader, "inventory:itemcard"),
        ];
    }
}
