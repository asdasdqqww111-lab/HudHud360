using HudHud360.Core.Common;
using HudHud360.Domain;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Design;

/// <summary>High-level, validated design operations used by the Studio, templates, block builder and AI builder.</summary>
public static class DesignOps
{
    public static TableDef AddTable(SystemDesign d, string displayName, string? name = null, bool withNameField = true)
    {
        if (string.IsNullOrWhiteSpace(displayName)) throw new HudHudException(ErrorCategory.Validation, "اسم الجدول مطلوب.");
        var t = new TableDef
        {
            DisplayName = displayName.Trim(),
            Name = name is not null && Identifiers.IsValid(name) && d.Tables.All(x => !string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                ? name : Identifiers.Suggest(name ?? displayName, d.Tables.Select(x => x.Name), "Table")
        };
        d.Tables.Add(t);
        if (withNameField)
        {
            var f = AddField(d, t, "الاسم", FieldType.ShortText, required: true, name: "Name");
            t.DisplayFieldId = f.Id;
        }
        return t;
    }

    public static FieldDef AddField(SystemDesign d, TableDef t, string displayName, FieldType type, bool required = false, string? name = null, IEnumerable<string>? choices = null)
    {
        var f = new FieldDef
        {
            DisplayName = displayName.Trim(), Type = type, Required = required,
            Name = name is not null && Identifiers.IsValid(name) && t.Fields.All(x => !string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                ? name : Identifiers.Suggest(name ?? displayName, t.Fields.Select(x => x.Name), "Field"),
            Order = t.Fields.Count == 0 ? 0 : t.Fields.Max(x => x.Order) + 1
        };
        if (choices is not null) f.Settings.Choices = [.. choices];
        ApplyTypeDefaults(f);
        t.Fields.Add(f);
        return f;
    }

    public static void ApplyTypeDefaults(FieldDef f)
    {
        var s = f.Settings;
        switch (f.Type)
        {
            case FieldType.ShortText: s.MaxLength ??= 255; break;
            case FieldType.Money: s.Decimals ??= 2; break;
            case FieldType.Decimal: s.Decimals ??= 2; break;
            case FieldType.Percent: s.Decimals ??= 2; s.Min ??= 0; s.Max ??= 100; break;
            case FieldType.Rating: if (s.RatingMax <= 0) s.RatingMax = 5; break;
            case FieldType.AutoNumber: s.AutoNumberPrefix ??= ""; break;
            case FieldType.Image: if (s.AllowedExtensions.Count == 0) s.AllowedExtensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"]; break;
            case FieldType.SingleChoice or FieldType.MultiChoice: if (s.Choices.Count == 0) s.Choices = ["خيار 1", "خيار 2"]; break;
        }
    }

    public static RelationDef AddRelation(SystemDesign d, TableDef parent, TableDef child, RelationType type, ReferentialAction onDelete = ReferentialAction.Restrict, string? displayName = null)
    {
        var rel = new RelationDef { Type = type, FromTableId = parent.Id, ToTableId = child.Id, OnDelete = onDelete };
        rel.DisplayName = displayName ?? (type == RelationType.ManyToMany ? $"{parent} ⟷ {child}" : $"{parent} ← {child}");
        rel.Name = Identifiers.Suggest($"{parent.Name}_{child.Name}", d.Relations.Select(r => r.Name), "Rel");
        if (type == RelationType.ManyToMany)
        {
            var j = AddTable(d, $"{parent.DisplayName} - {child.DisplayName}", $"{parent.Name}_{child.Name}", withNameField: false);
            j.IsJunction = true;
            var a = AddField(d, j, parent.DisplayName, FieldType.Relation, true, parent.Name + "Id");
            a.Settings.RelationTableId = parent.Id; a.Settings.RelationId = rel.Id;
            var b = AddField(d, j, child.DisplayName, FieldType.Relation, true, (child.Id == parent.Id ? "Related" : child.Name) + "Id");
            b.Settings.RelationTableId = child.Id; b.Settings.RelationId = rel.Id;
            j.Indexes.Add(new IndexDef { Name = "pair", FieldIds = [a.Id, b.Id], Unique = true });
            rel.JunctionTableId = j.Id;
            rel.OnDelete = ReferentialAction.Cascade;
        }
        else
        {
            var fname = child.Id == parent.Id ? "Parent" + parent.Name : parent.Name;
            var f = AddField(d, child, child.Id == parent.Id ? $"{parent.DisplayName} (الأب)" : parent.DisplayName, FieldType.Relation, false, fname + "Id");
            f.Settings.RelationTableId = parent.Id; f.Settings.RelationId = rel.Id;
            f.Unique = type == RelationType.OneToOne;
            rel.ForeignKeyFieldId = f.Id;
            if (onDelete == ReferentialAction.SetNull) f.Required = false;
        }
        d.Relations.Add(rel);
        return rel;
    }

    /// <summary>Removes a relation definition. The FK field is kept unless <paramref name="removeField"/> (its data is then retired, not dropped).</summary>
    public static void RemoveRelation(SystemDesign d, RelationDef rel, bool removeField)
    {
        d.Relations.Remove(rel);
        if (!removeField) return;
        if (rel.ForeignKeyFieldId is not null && d.Table(rel.ToTableId) is { } child)
            child.Fields.RemoveAll(f => f.Id == rel.ForeignKeyFieldId);
        if (rel.JunctionTableId is not null) d.Tables.RemoveAll(t => t.Id == rel.JunctionTableId);
    }

    /// <summary>Lists design elements that reference a field (impact analysis before deletion).</summary>
    public static List<string> FieldUsages(SystemDesign d, TableDef t, FieldDef f)
    {
        var u = new List<string>();
        foreach (var form in d.Forms.Where(x => x.TableId == t.Id && x.AllFields.Any(ff => ff.FieldId == f.Id))) u.Add($"النموذج «{form}»");
        foreach (var r in d.Reports.Where(x => x.TableId == t.Id && (x.Columns.Any(c => c.Path == f.Name || c.Path.StartsWith(f.Name + ".")) || x.GroupBy == f.Name))) u.Add($"التقرير «{r}»");
        foreach (var r in d.Rules.Where(x => x.TableId == t.Id && Core.Common.Json.Serialize(x, false).Contains(f.Id) || x.TableId == t.Id && Core.Common.Json.Serialize(x, false).Contains($"\"{f.Name}\""))) u.Add($"القاعدة «{r.Name}»");
        foreach (var w in d.Workflows.Where(x => x.Trigger.TableId == t.Id && (x.Trigger.FieldId == f.Id || Core.Common.Json.Serialize(x, false).Contains(f.Id)))) u.Add($"سير العمل «{w.Name}»");
        foreach (var rel in d.Relations.Where(r => r.ForeignKeyFieldId == f.Id)) u.Add($"العلاقة «{rel.DisplayName}»");
        foreach (var s in d.Screens) foreach (var c in s.AllComponents().Where(c => c.Props.Values.Contains(f.Id))) u.Add($"العنصر «{c.Name}» في الشاشة «{s}»");
        foreach (var other in d.Tables) foreach (var of in other.Fields.Where(x => x.Type is FieldType.Calculated or FieldType.Formula && other.Id == t.Id && (x.Settings.Expression ?? "").Contains(f.Name))) u.Add($"معادلة الحقل «{of}»");
        return u.Distinct().ToList();
    }

    public static List<string> TableUsages(SystemDesign d, TableDef t)
    {
        var u = new List<string>();
        foreach (var r in d.Relations.Where(r => r.FromTableId == t.Id || r.ToTableId == t.Id)) u.Add($"العلاقة «{r.DisplayName}»");
        foreach (var f in d.Forms.Where(f => f.TableId == t.Id)) u.Add($"النموذج «{f}»");
        foreach (var r in d.Reports.Where(r => r.TableId == t.Id)) u.Add($"التقرير «{r}»");
        foreach (var r in d.Rules.Where(r => r.TableId == t.Id)) u.Add($"القاعدة «{r.Name}»");
        foreach (var w in d.Workflows.Where(w => w.Trigger.TableId == t.Id)) u.Add($"سير العمل «{w.Name}»");
        foreach (var s in d.Screens.Where(s => s.AllComponents().Any(c => c.Prop(PropKeys.TableId) == t.Id))) u.Add($"الشاشة «{s}»");
        return u;
    }

    /// <summary>Deletes a table and all design artifacts bound to it (physical data is retired, not dropped).</summary>
    public static void RemoveTable(SystemDesign d, TableDef t)
    {
        foreach (var rel in d.Relations.Where(r => r.FromTableId == t.Id || r.ToTableId == t.Id).ToList()) RemoveRelation(d, rel, removeField: true);
        foreach (var other in d.Tables) other.Fields.RemoveAll(f => f.Type == FieldType.Relation && f.Settings.RelationTableId == t.Id);
        var formIds = d.Forms.Where(f => f.TableId == t.Id).Select(f => f.Id).ToHashSet();
        d.Forms.RemoveAll(f => f.TableId == t.Id);
        d.Reports.RemoveAll(r => r.TableId == t.Id);
        d.Rules.RemoveAll(r => r.TableId == t.Id);
        d.Workflows.RemoveAll(w => w.Trigger.TableId == t.Id);
        foreach (var s in d.Screens)
            foreach (var c in s.AllComponents().Where(c => c.Prop(PropKeys.TableId) == t.Id || formIds.Contains(c.Prop(PropKeys.FormId) ?? "")).ToList())
                RemoveComponent(s, c.Id);
        d.Tables.Remove(t);
    }

    public static bool RemoveComponent(ScreenDef s, string componentId)
    {
        bool Remove(List<ComponentDef> list)
        {
            if (list.RemoveAll(c => c.Id == componentId) > 0) return true;
            return list.Any(c => Remove(c.Children));
        }
        return Remove(s.Components);
    }

    // ------------------------------------------------------------------ scaffolding

    public static FormDef GenerateForm(SystemDesign d, TableDef t, FormPresentation presentation = FormPresentation.Dialog)
    {
        var form = new FormDef { Name = $"{t.Name}Form", Title = $"بيانات {t.DisplayName}", TableId = t.Id, Presentation = presentation };
        var main = new FormSection { Title = "البيانات الأساسية", Columns = 2 };
        var extra = new FormSection { Title = "تفاصيل إضافية", Columns = 2 };
        foreach (var f in t.OrderedFields.Where(x=>!x.Settings.HideInForms))
        {
            var ff = new FormFieldDef { FieldId = f.Id, ReadOnly = f.Type is FieldType.AutoNumber or FieldType.Calculated or FieldType.Formula, ColumnSpan = f.Type is FieldType.LongText or FieldType.RichText or FieldType.Signature or FieldType.MultiChoice ? 2 : 1 };
            (f.Type is FieldType.LongText or FieldType.RichText or FieldType.Signature or FieldType.Image or FieldType.File ? extra : main).Fields.Add(ff);
        }
        form.Sections.Add(main);
        if (extra.Fields.Count > 0) form.Sections.Add(extra);
        form.ChildRelationIds = d.Relations.Where(r => r.FromTableId == t.Id && r.Type != RelationType.ManyToMany).Select(r => r.Id).ToList();
        d.Forms.Add(form);
        return form;
    }

    private static ComponentDef Comp(ComponentType type, string name, double x, double y, double w, double h, string? text = null) =>
        new() { Type = type, Name = name, X = x, Y = y, Width = w, Height = h, Text = text };

    private static ActionStep Step(ActionType type, params (string K, string V)[] p) => new() { Type = type, Params = p.ToDictionary(x => x.K, x => x.V) };

    public static ScreenDef GenerateListScreen(SystemDesign d, TableDef t, FormDef? form)
    {
        var s = new ScreenDef { Name = Identifiers.Suggest(t.Name + "Screen", d.Screens.Select(x => x.Name), "Screen"), Title = t.DisplayName, Icon = t.Icon ?? "▦" };
        var title = Comp(ComponentType.Label, "lblTitle", 20, 16, 600, 40, t.DisplayName);
        title.Props[PropKeys.FontSize] = "22"; title.Props[PropKeys.FontWeight] = "Bold";
        var search = Comp(ComponentType.SearchBox, "txtSearch", 20, 70, 320, 36);
        search.Props[PropKeys.TargetComponent] = "grid"; search.Props[PropKeys.Placeholder] = $"ابحث في {t.DisplayName}...";
        var grid = Comp(ComponentType.DataGrid, "grid", 20, 120, 1160, 600);
        grid.Props[PropKeys.TableId] = t.Id; grid.Props[PropKeys.PageSize] = "50";
        if (form is not null) grid.Props[PropKeys.FormId] = form.Id;
        grid.Props[PropKeys.ShowToolbar] = "compact"; // the screen supplies add/edit/delete/search; the grid adds filter/archive/bulk/import/print
        if (form is not null) grid.Events["RowDoubleClick"] = [Step(ActionType.OpenRecord, ("FormId", form.Id), ("TableId", t.Id))];
        var btnAdd = Comp(ComponentType.Button, "btnAdd", 360, 70, 120, 36, "إضافة");
        btnAdd.Props[PropKeys.Icon] = "+";
        btnAdd.Events["Click"] = [form is null ? Step(ActionType.Add, ("TableId", t.Id)) : Step(ActionType.Add, ("TableId", t.Id), ("FormId", form.Id)), Step(ActionType.Refresh, ("Target", "grid"))];
        var btnEdit = Comp(ComponentType.Button, "btnEdit", 490, 70, 120, 36, "تعديل");
        btnEdit.Events["Click"] = [Step(ActionType.OpenRecord, ("TableId", t.Id), ("FormId", form?.Id ?? "")), Step(ActionType.Refresh, ("Target", "grid"))];
        var btnDelete = Comp(ComponentType.Button, "btnDelete", 620, 70, 120, 36, "حذف");
        btnDelete.Events["Click"] = [Step(ActionType.Delete, ("TableId", t.Id)), Step(ActionType.Refresh, ("Target", "grid"))];
        var btnExport = Comp(ComponentType.Button, "btnExport", 750, 70, 140, 36, "تصدير Excel");
        btnExport.Events["Click"] = [Step(ActionType.ExportXlsx, ("TableId", t.Id))];
        var btnAttach = Comp(ComponentType.Button, "btnAttach", 900, 70, 120, 36, "إرفاق ملف");
        btnAttach.Events["Click"] = [Step(ActionType.AttachFile, ("TableId", t.Id))];
        s.Components.AddRange([title, search, btnAdd, btnEdit, btnDelete, btnExport, btnAttach, grid]);
        for (var i = 0; i < s.Components.Count; i++) s.Components[i].ZIndex = i;
        d.Screens.Add(s);
        return s;
    }

    public static ReportDef GenerateReport(SystemDesign d, TableDef t)
    {
        var r = new ReportDef { Name = Identifiers.Suggest(t.Name + "Report", d.Reports.Select(x => x.Name), "Report"), Title = $"تقرير {t.DisplayName}", TableId = t.Id };
        foreach (var f in t.OrderedFields.Where(f => !f.Settings.OmitDefaultReport && f.Type is not (FieldType.Secret or FieldType.Signature or FieldType.Image or FieldType.File or FieldType.RichText or FieldType.LongText)).Take(8))
            r.Columns.Add(new ReportColumn { Path = f.Name, Header = f.DisplayName, Aggregate = f.Type is FieldType.Money ? AggregateKind.Sum : AggregateKind.None });
        r.Signatures = ["المُعِد", "المعتمد"];
        d.Reports.Add(r);
        return r;
    }

    public static ScreenDef GenerateDashboard(SystemDesign d, IEnumerable<TableDef> tables, string title = "لوحة المعلومات")
    {
        var list = tables.Where(t => !t.IsJunction).ToList();
        var s = new ScreenDef { Name = Identifiers.Suggest("Dashboard", d.Screens.Select(x => x.Name), "Dashboard"), Title = title, Kind = ScreenKind.Dashboard, Icon = "📊" };
        var x = 20.0;
        foreach (var t in list.Take(4))
        {
            var kpi = Comp(ComponentType.Kpi, $"kpi{t.Name}", x, 20, 270, 120, $"عدد {t.DisplayName}");
            kpi.Props[PropKeys.TableId] = t.Id; kpi.Props[PropKeys.Aggregate] = nameof(AggregateKind.Count); kpi.Props[PropKeys.ComparePrevious] = "true";
            kpi.Events["Click"] = [];
            s.Components.Add(kpi); x += 290;
        }
        var first = list.FirstOrDefault();
        if (first is not null)
        {
            var groupField = first.Fields.FirstOrDefault(f => f.Type is FieldType.SingleChoice or FieldType.Relation or FieldType.Boolean);
            var bar = Comp(ComponentType.Chart, "chartDistribution", 20, 160, 570, 320, groupField is null ? $"{first.DisplayName} حسب الشهر" : $"{first.DisplayName} حسب {groupField.DisplayName}");
            bar.Props[PropKeys.TableId] = first.Id; bar.Props[PropKeys.Aggregate] = nameof(AggregateKind.Count);
            bar.Props[PropKeys.ChartType] = groupField is null ? "Bar" : "Donut";
            if (groupField is not null) bar.Props[PropKeys.GroupFieldId] = groupField.Id; else { bar.Props[PropKeys.GroupFieldId] = SystemColumns.CreatedAt; bar.Props[PropKeys.Period] = "month"; }
            var line = Comp(ComponentType.Chart, "chartTrend", 610, 160, 570, 320, $"اتجاه إضافة {first.DisplayName} شهرياً");
            line.Props[PropKeys.TableId] = first.Id; line.Props[PropKeys.Aggregate] = nameof(AggregateKind.Count); line.Props[PropKeys.ChartType] = "Line";
            line.Props[PropKeys.GroupFieldId] = SystemColumns.CreatedAt; line.Props[PropKeys.Period] = "month";
            var money = first.Fields.FirstOrDefault(f => f.Type == FieldType.Money);
            s.Components.AddRange([bar, line]);
            if (money is not null)
            {
                var kpiSum = Comp(ComponentType.Kpi, "kpiTotal", 20, 500, 370, 120, $"إجمالي {money.DisplayName}");
                kpiSum.Props[PropKeys.TableId] = first.Id; kpiSum.Props[PropKeys.Aggregate] = nameof(AggregateKind.Sum); kpiSum.Props[PropKeys.ValueFieldId] = money.Id;
                s.Components.Add(kpiSum);
            }
        }
        d.Screens.Add(s);
        return s;
    }

    public static NavItem AddNav(SystemDesign d, string title, NavTargetType type, string? targetId, string? icon = null, NavItem? parent = null)
    {
        var item = new NavItem { Title = title, TargetType = type, TargetId = targetId, Icon = icon };
        (parent?.Children ?? d.Navigation).Add(item);
        return item;
    }

    /// <summary>Creates form, list screen, report and navigation entry for a table.</summary>
    public static (FormDef Form, ScreenDef Screen, ReportDef Report) Scaffold(SystemDesign d, TableDef t, NavItem? navParent = null)
    {
        var form = GenerateForm(d, t);
        var screen = GenerateListScreen(d, t, form);
        var report = GenerateReport(d, t);
        AddNav(d, t.DisplayName, NavTargetType.Screen, screen.Id, t.Icon ?? "▦", navParent);
        return (form, screen, report);
    }

    /// <summary>Ensures standard navigation entries (home dashboard, tasks, notifications, search) exist.</summary>
    public static void EnsureStandardNavigation(SystemDesign d)
    {
        var all = d.Navigation.SelectMany(n => n.SelfAndDescendants()).ToList();
        if (d.HomeScreenId is null && d.Screens.FirstOrDefault(s => s.Kind == ScreenKind.Dashboard) is { } dash)
        {
            d.HomeScreenId = dash.Id;
            if (all.All(n => n.TargetId != dash.Id)) d.Navigation.Insert(0, new NavItem { Title = dash.Title, TargetType = NavTargetType.Screen, TargetId = dash.Id, Icon = "📊" });
        }
        var reportsGroup = all.FirstOrDefault(n => n.TargetType == NavTargetType.Group && n.Title == "التقارير");
        if (d.Reports.Count > 0 && reportsGroup is null)
        {
            reportsGroup = new NavItem { Title = "التقارير", TargetType = NavTargetType.Group, Icon = "📑" };
            foreach (var r in d.Reports) reportsGroup.Children.Add(new NavItem { Title = r.Title, TargetType = NavTargetType.Report, TargetId = r.Id, Icon = "📄" });
            d.Navigation.Add(reportsGroup);
        }
        if (all.All(n => n.TargetType != NavTargetType.Tasks)) d.Navigation.Add(new NavItem { Title = "المهام والموافقات", TargetType = NavTargetType.Tasks, Icon = "☑" });
        if (all.All(n => n.TargetType != NavTargetType.Search)) d.Navigation.Add(new NavItem { Title = "البحث المتقدم", TargetType = NavTargetType.Search, Icon = "🔍" });
        if (all.All(n => n.TargetType != NavTargetType.Notifications)) d.Navigation.Add(new NavItem { Title = "الإشعارات", TargetType = NavTargetType.Notifications, Icon = "🔔" });
    }

    /// <summary>Merges a fragment into a design, renaming conflicting internal names (ids are kept – fragments are always freshly generated).</summary>
    public static void ApplyFragment(SystemDesign d, SystemFragment f)
    {
        var fresh = Core.Common.Json.DeepClone(f);
        foreach (var t in fresh.Tables)
        {
            if (d.Tables.Any(x => x.Id == t.Id)) throw new HudHudException(ErrorCategory.Conflict, "الوحدة مطبقة مسبقاً على هذا النظام.");
            if (d.Tables.Any(x => string.Equals(x.Name, t.Name, StringComparison.OrdinalIgnoreCase)))
                t.Name = Identifiers.Suggest(t.Name, d.Tables.Select(x => x.Name).Concat(fresh.Tables.Where(o => o != t).Select(o => o.Name)), "Table");
            d.Tables.Add(t);
        }
        d.Relations.AddRange(fresh.Relations);
        d.Forms.AddRange(fresh.Forms);
        foreach (var s in fresh.Screens)
        {
            if (d.Screens.Any(x => x.Name == s.Name)) s.Name = Identifiers.Suggest(s.Name, d.Screens.Select(x => x.Name), "Screen");
            d.Screens.Add(s);
        }
        foreach (var r in fresh.Reports)
        {
            if (d.Reports.Any(x => x.Name == r.Name)) r.Name = Identifiers.Suggest(r.Name, d.Reports.Select(x => x.Name), "Report");
            d.Reports.Add(r);
        }
        d.Rules.AddRange(fresh.Rules);
        d.Workflows.AddRange(fresh.Workflows);
        d.Navigation.AddRange(fresh.Navigation);
    }

    /// <summary>Creates a fresh copy of a fragment with new ids everywhere (so the same module can be applied twice).</summary>
    public static SystemFragment Reidentify(SystemFragment f)
    {
        var json = Core.Common.Json.Serialize(f, false);
        var ids = new HashSet<string>();
        void Collect(string? id) { if (!string.IsNullOrEmpty(id) && id.Length == 32) ids.Add(id); }
        foreach (var t in f.Tables) { Collect(t.Id); foreach (var x in t.Fields) Collect(x.Id); foreach (var x in t.Indexes) Collect(x.Id); }
        foreach (var x in f.Relations) Collect(x.Id);
        foreach (var x in f.Forms) { Collect(x.Id); foreach (var s in x.Sections) Collect(s.Id); }
        foreach (var x in f.Screens) { Collect(x.Id); foreach (var c in x.AllComponents()) Collect(c.Id); }
        foreach (var x in f.Reports) Collect(x.Id);
        foreach (var x in f.Rules) Collect(x.Id);
        foreach (var x in f.Workflows) { Collect(x.Id); foreach (var s in x.Steps) Collect(s.Id); }
        foreach (var x in f.Navigation.SelectMany(n => n.SelfAndDescendants())) Collect(x.Id);
        foreach (var id in ids) json = json.Replace($"\"{id}\"", $"\"{Ids.New()}\"");
        return Core.Common.Json.Deserialize<SystemFragment>(json);
    }
}
