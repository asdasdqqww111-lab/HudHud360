using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using S = HudHud360.Domain.Platform.WarehouseSchema;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Native template «هدهد مخزن» (HudHud Warehouse): a single-warehouse inventory system. Real tables, a real
/// relation (SQLite foreign key), forms, screens bound to the atomic warehouse engine, reports, dashboards and
/// fine-grained roles. Structure only — no demo or operational data is inserted. The engine owns movements and
/// the stored balance; every save/update/cancel is atomic (movement + balance + audit in one transaction).
/// </summary>
public static class HudHudWarehouseTemplate
{
    public const string Id = S.TemplateId;
    public const string Name = "هدهد مخزن";
    public const string SystemName = S.SystemName;

    private const TablePermission RO = TablePermission.View | TablePermission.Print | TablePermission.Export | TablePermission.Search | TablePermission.Filter;
    private const TablePermission RW = RO | TablePermission.Add | TablePermission.Edit | TablePermission.Attach;
    private const TablePermission RWD = RW | TablePermission.Delete;
    private const TablePermission Full = RWD | TablePermission.Archive | TablePermission.Restore | TablePermission.Import;

    private sealed class Ctx
    {
        public readonly SystemDesign D = new();
        public readonly Dictionary<string, TableDef> T = [];
        public TableDef this[string name] => T[name];
        public FieldDef F(string table, string field) => T[table].Field(field) ?? throw new InvalidOperationException($"{table}.{field}");
    }

    public static TemplateResult Build()
    {
        var x = new Ctx();
        var d = x.D;
        d.Warehouse = new WarehouseModuleDef { Enabled = true };
        d.Theme = new ThemeDef
        {
            Name = "هدهد مخزن", IsDark = true, Primary = "#F5A623", Accent = "#F5A623", Background = "#0C0E12", Surface = "#16181D", Text = "#F5F5F5",
            MutedText = "#A7A9AD", Border = "#454A55", InputBackground = "#20232A", InputBorder = "#454A55"
        };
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
    private static void Tables(Ctx x)
    {
        var items = DesignOps.AddTable(x.D, "الأصناف", S.Items, withNameField: false);
        items.Icon = "📦";
        items.Description = "معرّف الصنف = رقم السجل (id). لا يُحذف صنف له حركات؛ يُعطَّل بدلاً من ذلك. الرصيد مخزّن ومُحدَّث ذرياً عند كل حركة.";
        FieldSpec.AddFields(x.D, items, "Name|اسم الصنف|text*!;ItemType|نوع الصنف|text;Unit|الوحدة|text;IsActive|نشط|bool;Notes|ملاحظه|long;Balance|الرصيد|dec");
        x.T[S.Items] = items;

        var mvt = DesignOps.AddTable(x.D, "حركات_المخزون", S.StockMovements, withNameField: false);
        mvt.Icon = "↔";
        mvt.Description = "سجل الوارد والصادر. يكتبه محرك المخزون عند الحفظ/التعديل/الإلغاء فقط وذرياً مع تحديث الرصيد. الرصيد السالب مسموح.";
        FieldSpec.AddFields(x.D, mvt,
            "MovementDate|تاريخ الحركه|date*;ItemType|نوع الصنف|text;Unit|الوحده|text;InboundQty|الكميه الوارده|dec;OutboundQty|الكميه الصادره|dec;" +
            "MovementType|نوع الحركة|choice(وارد/صادر)*;Supplier|المورد|text;Recipient|الجهة المستلمه|text;ReceivedBy|المستلم|text;ReceiptRef|سند الاستلام|text;Notes|ملاحظه|long;Status|الحالة|choice(ساري/ملغي)");
        x.T[S.StockMovements] = mvt;
    }

    // ================================================================== relations
    private static void Relations(Ctx x)
    {
        var rel = DesignOps.AddRelation(x.D, x[S.Items], x[S.StockMovements], RelationType.OneToMany, ReferentialAction.Restrict, "الأصناف ← حركات_المخزون (اسم الصنف)");
        var f = x[S.StockMovements].Field(rel.ForeignKeyFieldId!)!;
        f.Name = "ItemID"; f.DisplayName = "اسم الصنف"; f.Required = true;
        rel.Name = "StockMovements_ItemID";
    }

    // ================================================================== tuning
    private static void Tune(Ctx x)
    {
        foreach (var t in x.T.Values)
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Decimal)) f.Settings.Decimals = null;
        foreach (var t in x.T.Values)
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Boolean && f.Name == "IsActive")) f.DefaultValue = "true";
        x.F(S.Items, "Balance").DefaultValue = "0";
        x.F(S.StockMovements, "MovementDate").DefaultValue = "=TODAY()";
        x.F(S.StockMovements, "Status").DefaultValue = S.StatusActive;
        x.F(S.StockMovements, "InboundQty").DefaultValue = "0";
        x.F(S.StockMovements, "OutboundQty").DefaultValue = "0";
        x.F(S.StockMovements, "InboundQty").Settings.Min = 0;
        x.F(S.StockMovements, "OutboundQty").Settings.Min = 0;
        x.F(S.StockMovements, "ItemID").HiddenInLists = true;
        x.F(S.StockMovements, "ItemType").HiddenInLists = false;
        x.F(S.StockMovements, "Unit").HiddenInLists = false;

        // indexes for search/performance
        x[S.StockMovements].Indexes.Add(new IndexDef { Name = "ix_mvt_item_date", Unique = false, FieldIds = [x.F(S.StockMovements, "ItemID").Id, x.F(S.StockMovements, "MovementDate").Id] });
        x[S.StockMovements].Indexes.Add(new IndexDef { Name = "ix_mvt_type_date", Unique = false, FieldIds = [x.F(S.StockMovements, "MovementType").Id, x.F(S.StockMovements, "MovementDate").Id] });
        x[S.StockMovements].Indexes.Add(new IndexDef { Name = "ix_mvt_supplier", Unique = false, FieldIds = [x.F(S.StockMovements, "Supplier").Id] });
        x[S.StockMovements].Indexes.Add(new IndexDef { Name = "ix_mvt_recipient", Unique = false, FieldIds = [x.F(S.StockMovements, "Recipient").Id] });
        x[S.Items].Indexes.Add(new IndexDef { Name = "ix_items_name", Unique = false, FieldIds = [x.F(S.Items, "Name").Id] });
        x.F(S.StockMovements, "MovementDate").Indexed = true;

        x[S.Items].DisplayFieldId = x.F(S.Items, "Name").Id;
        x[S.StockMovements].DisplayFieldId = x.F(S.StockMovements, "MovementDate").Id;
    }

    // ================================================================== forms
    private static FormFieldDef FF(Ctx x, string table, string field, string? label = null, bool ro = false, bool hidden = false, string? def = null, int span = 1, bool? required = null) =>
        new() { FieldId = x.F(table, field).Id, Label = label, ReadOnly = ro || x.F(table, field).ReadOnly, Hidden = hidden, DefaultValue = def, ColumnSpan = span, Required = required };

    private sealed record FormsSet(FormDef In, FormDef Out, FormDef Items);

    private static FormsSet Forms(Ctx x)
    {
        var items = x[S.Items];
        var mvt = x[S.StockMovements];

        var fin = new FormDef { Name = "InboundForm", Title = "حركة واردة", TableId = mvt.Id, Width = 820, AllowDrafts = false };
        var sIn = new FormSection { Title = "حركة واردة", Columns = 2 };
        sIn.Fields.Add(FF(x, S.StockMovements, "MovementDate", "تاريخ الحركه", required: true));
        sIn.Fields.Add(FF(x, S.StockMovements, "ItemID", "اسم الصنف", required: true));
        sIn.Fields.Add(FF(x, S.StockMovements, "ItemType", "نوع الصنف", ro: true));
        sIn.Fields.Add(FF(x, S.StockMovements, "Unit", "الوحده", ro: true));
        sIn.Fields.Add(FF(x, S.StockMovements, "InboundQty", "الكميه الوارده", required: true));
        sIn.Fields.Add(FF(x, S.StockMovements, "Supplier", "المورد"));
        sIn.Fields.Add(FF(x, S.StockMovements, "ReceivedBy", "المستلم"));
        sIn.Fields.Add(FF(x, S.StockMovements, "ReceiptRef", "سند الاستلام"));
        sIn.Fields.Add(FF(x, S.StockMovements, "Notes", "ملاحظه", span: 2));
        fin.Sections.Add(sIn);
        x.D.Forms.Add(fin);

        var fout = new FormDef { Name = "OutboundForm", Title = "حركة صادرة", TableId = mvt.Id, Width = 820, AllowDrafts = false };
        var sOut = new FormSection { Title = "حركة صادرة", Columns = 2 };
        sOut.Fields.Add(FF(x, S.StockMovements, "MovementDate", "تاريخ الحركه", required: true));
        sOut.Fields.Add(FF(x, S.StockMovements, "ItemID", "اسم الصنف", required: true));
        sOut.Fields.Add(FF(x, S.StockMovements, "ItemType", "نوع الصنف", ro: true));
        sOut.Fields.Add(FF(x, S.StockMovements, "Unit", "الوحده", ro: true));
        sOut.Fields.Add(FF(x, S.StockMovements, "OutboundQty", "الكميه الصادره", required: true));
        sOut.Fields.Add(FF(x, S.StockMovements, "Recipient", "الجهة المستلمه"));
        sOut.Fields.Add(FF(x, S.StockMovements, "ReceivedBy", "المستلم"));
        sOut.Fields.Add(FF(x, S.StockMovements, "ReceiptRef", "سند الاستلام"));
        sOut.Fields.Add(FF(x, S.StockMovements, "Notes", "ملاحظه", span: 2));
        fout.Sections.Add(sOut);
        x.D.Forms.Add(fout);

        var fItems = DesignOps.GenerateForm(x.D, items);
        fItems.ChildRelationIds = [];
        fItems.Width = 820;
        foreach (var n in new[] { "Balance" }) if (fItems.Sections.SelectMany(s => s.Fields).FirstOrDefault(f => f.FieldId == items.Field(n)?.Id) is { } ff) ff.ReadOnly = true;
        x.D.Forms.Add(fItems);

        return new FormsSet(fin, fout, fItems);
    }

    // ================================================================== screens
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
        var l = C(ComponentType.Label, "lblTitle", 20, 12, 900, 40, text);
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
    private static string Vals(params (string K, string C)[] p) => "{" + string.Join(",", p.Select(x => $"\"{x.K}\":\"{x.C}\"")) + "}";

    private static Dictionary<string, ScreenDef> Screens(Ctx x, FormsSet forms)
    {
        var sc = new Dictionary<string, ScreenDef>();
        sc["dashboard"] = Dashboard(x, forms);
        sc["in"] = MovementEntry(x, forms, "in", "حركة واردة", "📥", S.TypeIn, "الكميه الوارده", "المورد", "Supplier");
        sc["out"] = MovementEntry(x, forms, "out", "حركة صادرة", "📤", S.TypeOut, "الكميه الصادره", "الجهة المستلمه", "Recipient");
        sc["movements"] = MovementsList(x, forms);
        sc["stock"] = StockPanel(x, forms);
        sc["items"] = ItemsScreen(x, forms);
        sc["detail"] = ItemDetail(x, forms);
        sc["count"] = CountScreen(x, forms);
        sc["reports"] = ReportsScreen(x);
        sc["maintenance"] = MaintenanceScreen(x);
        return sc;
    }

    // ------------------------------------------------------------------ movement entry (وارد / صادر)
    private static ScreenDef MovementEntry(Ctx x, FormsSet forms, string key, string title, string icon, string type, string qtyLabel, string recLabel, string recField)
    {
        var mvt = x[S.StockMovements];
        var items = x[S.Items];
        var s = Screen(x, key + "Screen", title, icon);
        var refresh = A(ActionType.Refresh, ("Target", "grid"));

        var cmbItem = C(ComponentType.ComboBox, "cmbItem", 20, 70, 280, 36);
        cmbItem.Props[PropKeys.TableId] = items.Id; cmbItem.Props[PropKeys.Placeholder] = "اختر الصنف";
        var dtDate = C(ComponentType.DatePicker, "dtDate", 310, 70, 180, 36);
        var txtQty = C(ComponentType.NumberBox, "txtQty", 500, 70, 160, 36);
        txtQty.Props[PropKeys.Placeholder] = qtyLabel;
        var lblType = C(ComponentType.Label, "lblType", 670, 70, 160, 30, "نوع الصنف");
        lblType.Props[PropKeys.SourceComponent] = "cmbItem"; lblType.Props[PropKeys.FieldId] = items.Field("ItemType")!.Id;
        var lblUnit = C(ComponentType.Label, "lblUnit", 670, 100, 160, 30, "الوحده");
        lblUnit.Props[PropKeys.SourceComponent] = "cmbItem"; lblUnit.Props[PropKeys.FieldId] = items.Field("Unit")!.Id;
        var txtRec = C(ComponentType.TextBox, recField == "Supplier" ? "txtSupplier" : "txtRecipient", 20, 110, 280, 34);
        txtRec.Props[PropKeys.Placeholder] = recLabel;
        var txtReceived = C(ComponentType.TextBox, "txtReceived", 310, 110, 180, 34);
        txtReceived.Props[PropKeys.Placeholder] = "المستلم";
        var txtReceipt = C(ComponentType.TextBox, "txtReceipt", 500, 110, 160, 34);
        txtReceipt.Props[PropKeys.Placeholder] = "سند الاستلام";
        var txtNotes = C(ComponentType.TextBox, "txtNotes", 20, 150, 640, 60);
        txtNotes.Props[PropKeys.Placeholder] = "ملاحظه";
        txtNotes.Props[PropKeys.ColumnSpan] = "2";

        var save = type == S.TypeIn ? ActionType.WarehouseInbound : ActionType.WarehouseOutbound;
        var saveSteps = new List<ActionStep> { A(save, ("Values", Vals(("MovementDate", "=[dtDate]"), ("ItemID", "=[cmbItem]"), (qtyLabel == "الكميه الوارده" ? "InboundQty" : "OutboundQty", "=[txtQty]"), (recField, "=[txtSupplier]"), ("ReceivedBy", "=[txtReceived]"), ("ReceiptRef", "=[txtReceipt]"), ("Notes", "=[txtNotes]")))) };
        if (key == "in") saveSteps.Add(A(ActionType.ShowMessage, ("Title", "تم الحفظ"), ("Message", "حُفظت حركة الوارد وتم تحديث الرصيد."), ("IsError", "false")));
        else saveSteps.Add(A(ActionType.ShowMessage, ("Title", "تم الحفظ"), ("Message", "حُفظت حركة الصادر وتم تحديث الرصيد (السالب مسموح)."), ("IsError", "false")));
        saveSteps.Add(refresh);

        var filter = ConditionNode.Compare("MovementType", CompareOp.Equals, type);
        var grid = Grid("grid", mvt, null, 20, 220, 1160, 540, filter, "MovementDate,ItemID,ItemType,Unit,InboundQty,OutboundQty,Supplier,Recipient,ReceivedBy,ReceiptRef,Status", readOnly: true);
        grid.Events["RowDoubleClick"] = [A(ActionType.OpenRecord, ("TableId", mvt.Id), ("FormId", key == "in" ? forms.In.Id : forms.Out.Id))];

        s.Components.AddRange([Title(title), cmbItem, dtDate, txtQty, lblType, lblUnit, txtRec, txtReceived, txtReceipt, txtNotes,
            Btn("btnSave", 670, 110, 160, "حفظ الحركة", saveSteps.ToArray()),
            Btn("btnClear", 670, 150, 160, "إلغاء", A(ActionType.ShowMessage, ("Title", "تم الإلغاء"), ("Message", "تم مسح الحقول."))),
            grid]);
        Z(s);
        return s;
    }

    // ------------------------------------------------------------------ all movements list
    private static ScreenDef MovementsList(Ctx x, FormsSet forms)
    {
        var mvt = x[S.StockMovements];
        var s = Screen(x, "MovementsListScreen", "سجل جميع الحركات", "↔");
        var refresh = A(ActionType.Refresh, ("Target", "grid"));
        var search = C(ComponentType.SearchBox, "txtSearch", 20, 62, 300, 34);
        search.Props[PropKeys.TargetComponent] = "grid"; search.Props[PropKeys.Placeholder] = "ابحث في الحركات...";
        s.Components.AddRange([Title("سجل جميع الحركات"), search,
            Btn("btnIn", 340, 62, 130, "حركة واردة", A(ActionType.OpenScreen, ("ScreenId", "in"))),
            Btn("btnOut", 480, 62, 130, "حركة صادرة", A(ActionType.OpenScreen, ("ScreenId", "out"))),
            Btn("btnPdf", 620, 62, 110, "طباعة PDF", A(ActionType.Print, ("ReportId", "RptAllMovements"))),
            Btn("btnXlsx", 740, 62, 110, "Excel", A(ActionType.ExportXlsx, ("ReportId", "RptAllMovements"))),
            Btn("btnCsv", 860, 62, 110, "CSV", A(ActionType.ExportCsv, ("ReportId", "RptAllMovements")))]);
        var grid = Grid("grid", mvt, null, 20, 110, 1160, 600, columns: "MovementDate,MovementType,ItemID,ItemType,Unit,InboundQty,OutboundQty,Supplier,Recipient,ReceivedBy,ReceiptRef,Status", readOnly: true);
        grid.Events["RowDoubleClick"] = [A(ActionType.OpenRecord, ("TableId", mvt.Id), ("FormId", forms.In.Id))];
        s.Components.Add(grid);
        Z(s);
        return s;
    }

    // ------------------------------------------------------------------ stock panel (المخزون والإحصائيات)
    private static ScreenDef StockPanel(Ctx x, FormsSet forms)
    {
        var items = x[S.Items];
        var mvt = x[S.StockMovements];
        var s = Screen(x, "StockPanelScreen", "المخزون والإحصائيات", "∑", ScreenKind.Dashboard);
        s.Components.Add(Title("المخزون والإحصائيات"));

        ComponentDef Kpi(string name, double kx, double ky, string text, TableDef t, AggregateKind agg, string? valueField, ConditionNode? filter, string icon, string format)
        {
            var k = C(ComponentType.Kpi, name, kx, ky, 280, 100, text);
            k.Props[PropKeys.TableId] = t.Id; k.Props[PropKeys.Aggregate] = agg.ToString(); k.Props[PropKeys.Icon] = icon;
            if (valueField is not null) k.Props[PropKeys.ValueFieldId] = t.Field(valueField)!.Id;
            if (filter is not null) k.Props[PropKeys.Filter] = Json.Serialize(filter, false);
            k.Props[PropKeys.Format] = format;
            return k;
        }
        ConditionNode Type(string t) => ConditionNode.Compare("MovementType", CompareOp.Equals, t);
        s.Components.AddRange([
            Kpi("kpiInCount", 20, 62, "عدد حركات الوارد", mvt, AggregateKind.Count, null, Type(S.TypeIn), "📥", "#,0"),
            Kpi("kpiOutCount", 310, 62, "عدد حركات الصادر", mvt, AggregateKind.Count, null, Type(S.TypeOut), "📤", "#,0"),
            Kpi("kpiItems", 600, 62, "عدد الأصناف", items, AggregateKind.Count, null, null, "📦", "#,0"),
            Kpi("kpiPos", 890, 62, "أصناف موجبة الرصيد", items, AggregateKind.Count, null, ConditionNode.Compare("Balance", CompareOp.GreaterThan, "0"), "🟢", "#,0"),
            Kpi("kpiZero", 20, 172, "أصناف صفرية الرصيد", items, AggregateKind.Count, null, ConditionNode.Compare("Balance", CompareOp.Equals, "0"), "⚪", "#,0"),
            Kpi("kpiNeg", 310, 172, "أصناف سالبة الرصيد", items, AggregateKind.Count, null, ConditionNode.Compare("Balance", CompareOp.LessThan, "0"), "🔴", "#,0"),
            Kpi("kpiInQty", 600, 172, "إجمالي الكميات الواردة", mvt, AggregateKind.Sum, "InboundQty", Type(S.TypeIn), "📥", "#,0.###"),
            Kpi("kpiOutQty", 890, 172, "إجمالي الكميات الصادرة", mvt, AggregateKind.Sum, "OutboundQty", Type(S.TypeOut), "📤", "#,0.###")]);

        var grid = Grid("grid", items, null, 20, 282, 1160, 440, columns: "Name,ItemType,Unit,Balance,Notes", readOnly: true);
        grid.Events["RowDoubleClick"] = [A(ActionType.OpenScreen, ("ScreenId", "detail"))];
        grid.Events["CellClick"] = [A(ActionType.OpenScreen, ("ScreenId", "detail"))];
        s.Components.AddRange([grid,
            Btn("btnBalancesPdf", 20, 730, 180, "أرصدة مفصّل (PDF)", A(ActionType.WarehouseExportBalances, ("Format", "pdf"))),
            Btn("btnBalancesXlsx", 210, 730, 180, "أرصدة مفصّل (Excel)", A(ActionType.WarehouseExportBalances, ("Format", "xlsx"))),
            Btn("btnBalancesCsv", 400, 730, 180, "أرصدة مفصّل (CSV)", A(ActionType.WarehouseExportBalances, ("Format", "csv"))),
            Btn("btnReport", 600, 730, 180, "تقرير المخزن", A(ActionType.Print, ("ReportId", "RptBalances")))]);
        Z(s);
        s.Height = 780;
        return s;
    }

    // ------------------------------------------------------------------ items (إدارة الأصناف)
    private static ScreenDef ItemsScreen(Ctx x, FormsSet forms)
    {
        var items = x[S.Items];
        var s = DesignOps.GenerateListScreen(x.D, items, forms.Items);
        s.Title = "إضافة الأصناف";
        if (s.FindComponent("lblTitle") is { } l) l.Text = "إضافة الأصناف";
        s.Components.RemoveAll(c => c.Name is "btnDelete");
        if (s.FindComponent("grid") is { } g)
        {
            g.Props[PropKeys.Columns] = "Name,ItemType,Unit,IsActive,Balance,Notes";
            g.Props[PropKeys.AllowDelete] = "false";
        }
        var refresh = A(ActionType.Refresh, ("Target", "grid"));
        s.Components.Add(Btn("btnDeactivate", 1000, 62, 180, "تعطيل الصنف", A(ActionType.SetField, ("TableId", items.Id), ("Field", "IsActive"), ("Value", "false")), refresh));
        s.Components.Add(Btn("btnDetail", 20, 730, 200, "بطاقة الصنف", A(ActionType.OpenScreen, ("ScreenId", "detail"))));
        Z(s);
        return s;
    }

    // ------------------------------------------------------------------ item detail (بطاقة تفاصيل الصنف)
    private static ScreenDef ItemDetail(Ctx x, FormsSet forms)
    {
        var items = x[S.Items];
        var mvt = x[S.StockMovements];
        var s = Screen(x, "ItemDetailScreen", "بطاقة تفاصيل الصنف", "🪪");
        s.Components.Add(Title("بطاقة تفاصيل الصنف"));
        var hint = C(ComponentType.Label, "lblHint", 20, 104, 1160, 28, "اختر الصنف من القائمة لعرض إجمالياته وسجل حركاته. الرصيد = اجمالي الوارد - اجمالي الصادر.");
        hint.Props[PropKeys.FontSize] = "13";
        s.Components.Add(hint);

        var cmbItem = C(ComponentType.ComboBox, "cmbItem", 20, 62, 320, 36);
        cmbItem.Props[PropKeys.TableId] = items.Id; cmbItem.Props[PropKeys.Placeholder] = "اختر الصنف";
        var dtFrom = C(ComponentType.DatePicker, "dtFrom", 350, 62, 160, 36);
        var dtTo = C(ComponentType.DatePicker, "dtTo", 520, 62, 160, 36);
        var search = C(ComponentType.SearchBox, "txtSearch", 690, 62, 200, 36);
        search.Props[PropKeys.TargetComponent] = "grid";

        var grid = Grid("grid", mvt, null, 20, 140, 1160, 470, columns: "MovementDate,MovementType,InboundQty,OutboundQty,ReceiptRef,ReceivedBy,Notes,Status", readOnly: true);
        // filter the grid to the selected item
        grid.Props[PropKeys.Filter] = Json.Serialize(ConditionNode.Compare("ItemID", CompareOp.Equals, "=[cmbItem]"), false);

        s.Components.AddRange([cmbItem, dtFrom, dtTo, search,
            Btn("btnPdf", 900, 62, 130, "طباعة (PDF)", A(ActionType.WarehouseItemCard, ("ItemId", "=[cmbItem]"), ("From", "=[dtFrom]"), ("To", "=[dtTo]"), ("Format", "pdf"))),
            Btn("btnXlsx", 1040, 62, 120, "Excel", A(ActionType.WarehouseItemCard, ("ItemId", "=[cmbItem]"), ("From", "=[dtFrom]"), ("To", "=[dtTo]"), ("Format", "xlsx"))),
            Btn("btnCsv", 20, 720, 130, "CSV", A(ActionType.WarehouseItemCard, ("ItemId", "=[cmbItem]"), ("From", "=[dtFrom]"), ("To", "=[dtTo]"), ("Format", "csv"))),
            grid]);
        Z(s);
        s.Height = 770;
        return s;
    }

    // ------------------------------------------------------------------ count (الجرد) — viewing/reporting only, no storage
    private static ScreenDef CountScreen(Ctx x, FormsSet forms)
    {
        var items = x[S.Items];
        var s = Screen(x, "CountScreen", "الجرد", "📋");
        s.Components.Add(Title("الجرد"));
        var hint = C(ComponentType.Label, "lblHint", 20, 104, 1160, 50,
            "يُعرض رصيد النظام (الرصيد الدفتري) لكل صنف. أدخل الكمية الفعلية يدوياً على تقرير الجرد المطبوع وقارنها بالرصيد لإظهار الفرق (عجز/زيادة). الجرد لا يغيّر الأرصدة تلقائياً؛ أي تسوية تُنفذ عبر حركة معتمدة.");
        hint.Props[PropKeys.FontSize] = "13";
        s.Components.Add(hint);
        var grid = Grid("grid", items, null, 20, 160, 1160, 470, columns: "Name,ItemType,Unit,Balance,Notes", readOnly: true);
        s.Components.AddRange([grid,
            Btn("btnPdf", 20, 640, 180, "تقرير جرد (PDF)", A(ActionType.Print, ("ReportId", "RptBalances"))),
            Btn("btnXlsx", 210, 640, 180, "تقرير جرد (Excel)", A(ActionType.ExportXlsx, ("ReportId", "RptBalances")))]);
        Z(s);
        s.Height = 710;
        return s;
    }

    // ------------------------------------------------------------------ reports center
    private static ScreenDef ReportsScreen(Ctx x)
    {
        var s = Screen(x, "ReportsScreen", "التقارير", "📊");
        s.Components.Add(Title("مركز التقارير"));
        var hint = C(ComponentType.Label, "lblHint", 20, 100, 1160, 28, "اختر التقرير ثم اختر الطباعة أو التصدير. جميع التقارير تحافظ على أسماء الحقول والأعمدة وتدعم RTL.");
        hint.Props[PropKeys.FontSize] = "13";
        s.Components.Add(hint);
        int rx = 20, ry = 130;
        void R(string name, string reportId)
        {
            s.Components.Add(Btn(name, rx, ry, 220, reportId, A(ActionType.Print, ("ReportId", reportId))));
            rx += 230;
            if (rx > 900) { rx = 20; ry += 46; }
        }
        foreach (var (n, id) in new[] { ("تقرير الوارد", "RptInbound"), ("تقرير الصادر", "RptOutbound"), ("تقرير جميع الحركات", "RptAllMovements"), ("تقرير الحركات خلال فترة", "RptMovementsPeriod"),
                ("تقرير الموردين", "RptSuppliers"), ("تقرير الجهات المستلمة", "RptRecipients"), ("تقرير المخزن", "RptBalances"), ("تقرير صنف محدد", "RptItems"),
                ("تقرير الأرصدة السالبة", "RptNegativeBalances"), ("تقرير الأرصدة الصفرية", "RptZeroBalances"), ("تقرير الأصناف الموجبة", "RptPositiveBalances"),
                ("أكثر الأصناف صرفاً", "RptTopOutbound"), ("أكثر الأصناف وروداً", "RptTopInbound") })
            R(n, id);
        Z(s);
        return s;
    }

    // ------------------------------------------------------------------ maintenance (backup / recompute / audit)
    private static ScreenDef MaintenanceScreen(Ctx x)
    {
        var s = Screen(x, "MaintenanceScreen", "النسخ الاحتياطي والصيانة", "🧰");
        s.Components.Add(Title("النسخ الاحتياطي والصيانة"));
        var hint = C(ComponentType.Label, "lblHint", 20, 110, 1160, 70,
            "النسخ الاحتياطي والاستعادة تستخدم آلية SQLite Backup الآمنة عبر المنصة. إعادة احتساب الأرصدة تصحّح الأرصدة المخزّنة لتطابق الحركات (مصدر الحقيقة) وتُسجّل في التدقيق. سجل التدقيق سجّل append-only مرتبط بسلسلة SHA-256.");
        hint.Props[PropKeys.FontSize] = "13";
        s.Components.Add(hint);
        s.Components.AddRange([
            Btn("btnBackup", 20, 62, 200, "نسخ احتياطي", A(ActionType.Backup)),
            Btn("btnRestore", 230, 62, 200, "استعادة نسخة", A(ActionType.RestoreBackup)),
            Btn("btnRecompute", 440, 62, 220, "إعادة احتساب الأرصدة", A(ActionType.Confirm, ("Message", "ستُصحَّح الأرصدة المخزّنة لتطابق الحركات. متابعة؟")), A(ActionType.WarehouseExportBalances, ("Format", "pdf"))),
            Btn("btnAudit", 670, 62, 180, "سجل التدقيق", A(ActionType.OpenScreen, ("ScreenId", "audit")))]);
        Z(s);
        return s;
    }

    // ------------------------------------------------------------------ dashboard (لوحة التحكم — الحركات اليومية)
    private static ScreenDef Dashboard(Ctx x, FormsSet forms)
    {
        var items = x[S.Items];
        var mvt = x[S.StockMovements];
        var s = Screen(x, "WarehouseDashboard", "لوحة التحكم", "📊", ScreenKind.Dashboard);
        s.Components.Add(Title("لوحة التحكم — الحركات اليومية"));
        ConditionNode Type(string t) => ConditionNode.Compare("MovementType", CompareOp.Equals, t);
        ComponentDef Kpi(string name, double kx, double ky, string text, TableDef t, AggregateKind agg, string? valueField, ConditionNode? filter, string icon, string format)
        {
            var k = C(ComponentType.Kpi, name, kx, ky, 280, 100, text);
            k.Props[PropKeys.TableId] = t.Id; k.Props[PropKeys.Aggregate] = agg.ToString(); k.Props[PropKeys.Icon] = icon;
            if (valueField is not null) k.Props[PropKeys.ValueFieldId] = t.Field(valueField)!.Id;
            if (filter is not null) k.Props[PropKeys.Filter] = Json.Serialize(filter, false);
            k.Props[PropKeys.Format] = format;
            return k;
        }
        s.Components.AddRange([
            Kpi("kpiInCount", 20, 62, "عدد حركات الوارد", mvt, AggregateKind.Count, null, Type(S.TypeIn), "📥", "#,0"),
            Kpi("kpiOutCount", 310, 62, "عدد حركات الصادر", mvt, AggregateKind.Count, null, Type(S.TypeOut), "📤", "#,0"),
            Kpi("kpiItems", 600, 62, "عدد الأصناف", items, AggregateKind.Count, null, null, "📦", "#,0")]);

        s.Components.AddRange([
            Btn("btnInNew", 20, 172, 150, "إضافة حركة واردة", A(ActionType.OpenScreen, ("ScreenId", "in"))),
            Btn("btnOutNew", 180, 172, 150, "إضافة حركة صادرة", A(ActionType.OpenScreen, ("ScreenId", "out"))),
            Btn("btnItems", 340, 172, 150, "إضافة الأصناف", A(ActionType.OpenScreen, ("ScreenId", "items"))),
            Btn("btnInView", 500, 172, 120, "عرض الوارد", A(ActionType.OpenScreen, ("ScreenId", "in"))),
            Btn("btnOutView", 630, 172, 120, "عرض الصادر", A(ActionType.OpenScreen, ("ScreenId", "out"))),
            Btn("btnAll", 760, 172, 140, "عرض جميع الحركات", A(ActionType.OpenScreen, ("ScreenId", "movements"))),
            Btn("btnReports", 910, 172, 130, "التقارير", A(ActionType.OpenScreen, ("ScreenId", "reports")))]);

        var grid = Grid("grid", mvt, null, 20, 220, 1160, 540, columns: "MovementDate,MovementType,ItemID,ItemType,Unit,InboundQty,OutboundQty,Supplier,Recipient,ReceivedBy,Status", readOnly: true);
        grid.Events["RowDoubleClick"] = [A(ActionType.OpenRecord, ("TableId", mvt.Id), ("FormId", forms.In.Id))];
        s.Components.Add(grid);
        Z(s);
        s.Height = 790;
        return s;
    }

    // ================================================================== reports
    private static void Reports(Ctx x)
    {
        void R(string name, string title, TableDef t, string columns, ConditionNode? filter = null, string? sort = null, string? group = null, bool landscape = false, params string[] totals)
        {
            var r = new ReportDef { Name = name, Title = title, TableId = t.Id, Filter = filter, GroupBy = group, Landscape = landscape, Signatures = ["أمين المخزن", "المراجع", "المعتمد"] };
            foreach (var c in columns.Split(','))
                r.Columns.Add(new ReportColumn { Path = c, Header = t.Field(c)?.DisplayName ?? c, Aggregate = totals.Contains(c) ? AggregateKind.Sum : AggregateKind.None });
            if (sort is not null) foreach (var p in sort.Split(',')) r.Sort.Add(new SortSpec { Path = p.TrimStart('-'), Descending = p.StartsWith('-') });
            x.D.Reports.Add(r);
        }
        var mvt = x[S.StockMovements];
        var items = x[S.Items];
        ConditionNode Type(string t) => ConditionNode.Compare("MovementType", CompareOp.Equals, t);
        var mv = "MovementDate,ItemID,ItemType,Unit,InboundQty,OutboundQty,Supplier,Recipient,ReceivedBy,ReceiptRef,Status";

        R("RptInbound", "تقرير الوارد", mvt, mv, Type(S.TypeIn), "MovementDate", landscape: true, totals: "InboundQty");
        R("RptOutbound", "تقرير الصادر", mvt, mv, Type(S.TypeOut), "MovementDate", landscape: true, totals: "OutboundQty");
        R("RptAllMovements", "تقرير جميع الحركات", mvt, mv, null, "-MovementDate", landscape: true, totals: ["InboundQty", "OutboundQty"]);
        R("RptMovementsPeriod", "تقرير الحركات خلال فترة", mvt, mv, null, "MovementDate", landscape: true);
        R("RptSuppliers", "تقرير الموردين", mvt, "Supplier,InboundQty", null, null, "Supplier", landscape: true, totals: "InboundQty");
        R("RptRecipients", "تقرير الجهات المستلمة", mvt, "Recipient,OutboundQty", null, null, "Recipient", landscape: true, totals: "OutboundQty");
        R("RptBalances", "تقرير المخزن", mvt, "ItemID,ItemType,Unit,InboundQty,OutboundQty", null, "ItemID", "ItemID", landscape: true, totals: ["InboundQty", "OutboundQty"]);
        R("RptItems", "تقرير صنف محدد / دليل الأصناف", items, "Name,ItemType,Unit,IsActive,Balance,Notes", null, "Name");
        R("RptNegativeBalances", "تقرير الأرصدة السالبة", items, "Name,ItemType,Unit,Balance,Notes", ConditionNode.Compare("Balance", CompareOp.LessThan, "0"), "Name");
        R("RptZeroBalances", "تقرير الأرصدة الصفرية", items, "Name,ItemType,Unit,Balance,Notes", ConditionNode.Compare("Balance", CompareOp.Equals, "0"), "Name");
        R("RptPositiveBalances", "تقرير الأصناف الموجبة", items, "Name,ItemType,Unit,Balance,Notes", ConditionNode.Compare("Balance", CompareOp.GreaterThan, "0"), "Name");
        R("RptTopOutbound", "أكثر الأصناف صرفاً", mvt, "ItemID,ItemType,Unit,OutboundQty", Type(S.TypeOut), "-OutboundQty", "ItemID", landscape: true, totals: "OutboundQty");
        R("RptTopInbound", "أكثر الأصناف وروداً", mvt, "ItemID,ItemType,Unit,InboundQty", Type(S.TypeIn), "-InboundQty", "ItemID", landscape: true, totals: "InboundQty");
    }

    // ================================================================== queries (visual, runnable)
    private static void Queries(Ctx x)
    {
        var items = x[S.Items]; var mv = x[S.StockMovements];
        TemplateEnrichment.AddQuery(x.D, items, "أرصدة الأصناف الحالية", "Name,ItemType,Unit,Balance,IsActive", sort: "Name");
        TemplateEnrichment.AddQuery(x.D, items, "أصناف برصيد سالب", "Name,ItemType,Unit,Balance,Notes",
            ConditionNode.Compare("Balance", CompareOp.LessThan, "0"), "Name");
        TemplateEnrichment.AddQuery(x.D, items, "أصناف برصيد صفري", "Name,ItemType,Unit,Balance,Notes",
            ConditionNode.Compare("Balance", CompareOp.Equals, "0"), "Name");
        TemplateEnrichment.AddQuery(x.D, items, "أصناف نشطة", "Name,ItemType,Unit,Balance",
            ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "Name");
        TemplateEnrichment.AddQuery(x.D, mv, "سجل الحركات", "MovementDate,MovementType,ItemID,ItemType,Unit,InboundQty,OutboundQty,Supplier,Recipient,ReceivedBy,Status",
            sort: "-MovementDate");
        TemplateEnrichment.AddQuery(x.D, mv, "حركات الوارد", "MovementDate,ItemID,ItemType,InboundQty,Supplier,ReceiptRef,Status",
            ConditionNode.Compare("MovementType", CompareOp.Equals, S.TypeIn), "-MovementDate");
        TemplateEnrichment.AddQuery(x.D, mv, "حركات الصادر", "MovementDate,ItemID,ItemType,OutboundQty,Recipient,ReceivedBy,Status",
            ConditionNode.Compare("MovementType", CompareOp.Equals, S.TypeOut), "-MovementDate");
        TemplateEnrichment.AddGroupQuery(x.D, mv, "الوارد حسب المورد", "Supplier", "InboundQty", QueryAggregate.Sum, "إجمالي الوارد",
            ConditionNode.Compare("MovementType", CompareOp.Equals, S.TypeIn));
        TemplateEnrichment.AddGroupQuery(x.D, mv, "الصادر حسب الجهة المستلمة", "Recipient", "OutboundQty", QueryAggregate.Sum, "إجمالي الصادر",
            ConditionNode.Compare("MovementType", CompareOp.Equals, S.TypeOut));
        // movement log joined to the item catalogue (item name resolved from the relation)
        var joined = TemplateEnrichment.AddQuery(x.D, mv, "الحركات مع اسم الصنف",
            "t.MovementDate:تاريخ الحركة,i.Name:اسم الصنف,t.MovementType:نوع الحركة,t.InboundQty:الكمية الواردة,t.OutboundQty:الكمية الصادرة,t.Supplier:المورد,t.Recipient:الجهة المستلمة,t.Status:الحالة",
            sort: "-t.MovementDate");
        joined.Joins.Add(new QueryJoin { Alias = "i", TableId = items.Id, FromAlias = "t", RelationFieldId = x.F(S.StockMovements, "ItemID").Id, Kind = JoinKind.Left });
    }

    // ================================================================== rules
    private static void Rules(Ctx x)
    {
        TemplateEnrichment.AddNotifyRule(x.D, x[S.Items], "تنبيه رصيد سالب",
            ConditionNode.Compare("Balance", CompareOp.LessThan, "0"),
            "تنبيه: رصيد الصنف «{Name}» سالب ({Balance}).");
        TemplateEnrichment.AddNotifyRule(x.D, x[S.StockMovements], "تنبيه إلغاء حركة",
            ConditionNode.Compare("Status", CompareOp.Equals, S.StatusCancelled),
            "أُلغيت حركة للصنف {ItemID} بتاريخ {MovementDate}.");
        TemplateEnrichment.AddBlockRule(x.D, x[S.StockMovements], "منع كمية واردة سالبة",
            ConditionNode.Compare("InboundQty", CompareOp.LessThan, "0"),
            "الكمية الواردة لا يمكن أن تكون سالبة.");
        TemplateEnrichment.AddBlockRule(x.D, x[S.StockMovements], "منع كمية صادرة سالبة",
            ConditionNode.Compare("OutboundQty", CompareOp.LessThan, "0"),
            "الكمية الصادرة لا يمكن أن تكون سالبة.");
    }

    // ================================================================== workflows
    private static void Workflows(Ctx x)
    {
        TemplateEnrichment.AddStatusWorkflow(x.D, x[S.StockMovements], "Status", S.StatusCancelled,
            "إشعار إلغاء حركة", "أُلغيت حركة للصنف {ItemID} بتاريخ {MovementDate}");
        TemplateEnrichment.AddCreatedWorkflow(x.D, x[S.StockMovements],
            "إشعار حركة جديدة", "سُجلت حركة {MovementType} للصنف {ItemID}: وارد {InboundQty} / صادر {OutboundQty}");
    }

    // ================================================================== navigation
    private static void Navigation(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var d = x.D;
        d.HomeScreenId = sc["dashboard"].Id;
        DesignOps.AddNav(d, "لوحة التحكم", NavTargetType.Screen, sc["dashboard"].Id, "📊");
        var ops = DesignOps.AddNav(d, "الحركات", NavTargetType.Group, null, "↔");
        DesignOps.AddNav(d, "حركة واردة", NavTargetType.Screen, sc["in"].Id, "📥", ops);
        DesignOps.AddNav(d, "حركة صادرة", NavTargetType.Screen, sc["out"].Id, "📤", ops);
        DesignOps.AddNav(d, "سجل جميع الحركات", NavTargetType.Screen, sc["movements"].Id, "↔", ops);
        var stock = DesignOps.AddNav(d, "المخزون", NavTargetType.Group, null, "∑");
        DesignOps.AddNav(d, "المخزون والإحصائيات", NavTargetType.Screen, sc["stock"].Id, "∑", stock);
        DesignOps.AddNav(d, "إدارة الأصناف", NavTargetType.Screen, sc["items"].Id, "📦", stock);
        DesignOps.AddNav(d, "بطاقة الصنف", NavTargetType.Screen, sc["detail"].Id, "🪪", stock);
        DesignOps.AddNav(d, "الجرد", NavTargetType.Screen, sc["count"].Id, "📋", stock);
        DesignOps.AddNav(d, "التقارير", NavTargetType.Screen, sc["reports"].Id, "📊");
        DesignOps.AddNav(d, "النسخ الاحتياطي والصيانة", NavTargetType.Screen, sc["maintenance"].Id, "🧰");
        DesignOps.EnsureStandardNavigation(d);   // reports group, tasks, unified search, notifications, audit
    }

    // ================================================================== roles
    private static List<RoleTemplate> Roles(Ctx x)
    {
        Dictionary<string, TablePermission> All(TablePermission p) => x.T.Keys.ToDictionary(k => k, _ => p);
        RoleTemplate Role(string name, string description, SystemPermission sys, Dictionary<string, TablePermission> tables, params string[] keys) =>
            new() { Name = name, Description = description, System = sys, TablesByName = tables, Actions = keys.ToDictionary(k => k, _ => true) };
        void Set(Dictionary<string, TablePermission> t, TablePermission p, params string[] names) { foreach (var n in names) t[n] = p; }

        var admin = All(Full);
        Set(admin, Full, S.Items, S.StockMovements);

        var manager = All(RO);
        Set(manager, RW, S.Items);
        Set(manager, RW, S.StockMovements);   // manager edits/cancels movements

        var inbound = All(RO);
        Set(inbound, RW, S.Items);
        Set(inbound, RW, S.StockMovements);

        var outbound = All(RO);
        Set(outbound, RW, S.Items);
        Set(outbound, RW, S.StockMovements);

        var counter = All(RO);
        Set(counter, RW, S.Items);

        var reporter = All(RO);

        return
        [
            Role("مدير_المخزن", "يدير الأصناف والحركات والجرد والتقارير والنسخ الاحتياطي داخل هذا النظام.",
                SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup | SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks | SystemPermission.DesignReports | SystemPermission.ManageReports,
                admin, S.Keys.DocIn, S.Keys.DocOut, S.Keys.EditMovement, S.Keys.CancelMovement, S.Keys.ItemCard, S.Keys.Count),
            Role("موظف_الوارد", "تسجيل حركات الوارد وتعديلها وإلغاؤها.", SystemPermission.Run | SystemPermission.ManageTasks,
                inbound, S.Keys.DocIn, S.Keys.EditMovement, S.Keys.CancelMovement, S.Keys.ItemCard),
            Role("موظف_الصادر", "تسجيل حركات الصادر وتعديلها وإلغاؤها (السالب مسموح).", SystemPermission.Run | SystemPermission.ManageTasks,
                outbound, S.Keys.DocOut, S.Keys.EditMovement, S.Keys.CancelMovement, S.Keys.ItemCard),
            Role("مسؤول_الجرد", "عرض الأرصدة وإعداد تقرير الجرد وطباعته.", SystemPermission.Run,
                counter, S.Keys.Count, S.Keys.ItemCard),
            Role("مستخدم_التقارير", "عرض وطباعة وتصدير التقارير والأرصدة دون تعديل.", SystemPermission.Run,
                reporter, S.Keys.ItemCard),
        ];
    }
}
