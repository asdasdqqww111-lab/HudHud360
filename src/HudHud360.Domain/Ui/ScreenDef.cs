using HudHud360.Domain.Logic;

namespace HudHud360.Domain.Ui;

public enum ScreenKind { Page, Dialog, Dashboard }

public sealed class ScreenDef
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public ScreenKind Kind { get; set; } = ScreenKind.Page;
    public string? Icon { get; set; }
    public double Width { get; set; } = 1200;
    public double Height { get; set; } = 760;
    public LayoutMode Layout { get; set; } = LayoutMode.Absolute;
    /// <summary>Row/column tracks when <see cref="Layout"/> is Grid (e.g. "auto,*,2*,200").</summary>
    public string? GridRows { get; set; }
    public string? GridColumns { get; set; }
    public string? Background { get; set; }
    public List<ComponentDef> Components { get; set; } = [];
    /// <summary>Actions executed when the screen opens.</summary>
    public List<ActionStep> OnLoad { get; set; } = [];

    public IEnumerable<ComponentDef> AllComponents() => Components.SelectMany(c => c.SelfAndDescendants());
    public ComponentDef? FindComponent(string idOrName) => AllComponents().FirstOrDefault(c => c.Id == idOrName || c.Name == idOrName);
    public override string ToString() => string.IsNullOrWhiteSpace(Title) ? Name : Title;
}

/// <summary>A visual component placed on a screen. Generic properties live in <see cref="Props"/>.</summary>
public sealed class ComponentDef
{
    public string Id { get; set; } = Ids.New();
    public ComponentType Type { get; set; }
    public OperationBinding? KpiOperation { get; set; }
    public string Name { get; set; } = "";
    public string? Text { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 200;
    public double Height { get; set; } = 40;
    public int ZIndex { get; set; }
    public bool Visible { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public bool Locked { get; set; }
    public string? GroupId { get; set; }
    /// <summary>Layout used for children when this component is a container.</summary>
    public LayoutMode Layout { get; set; } = LayoutMode.Absolute;
    public List<ComponentDef> Children { get; set; } = [];
    public Dictionary<string, string> Props { get; set; } = [];
    /// <summary>Event name (Click, Load, Change, RowDoubleClick, Select) → ordered action sequence.</summary>
    public Dictionary<string, List<ActionStep>> Events { get; set; } = [];
    public string? VisibleWhen { get; set; }
    public string? EnabledWhen { get; set; }
    public string? RequiredRole { get; set; }

    public string? Prop(string key) => Props.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
    public double PropDouble(string key, double fallback) => double.TryParse(Prop(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : fallback;
    public bool PropBool(string key, bool fallback = false) => Prop(key) is { } s ? s is "true" or "True" or "1" : fallback;

    public IEnumerable<ComponentDef> SelfAndDescendants()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var d in c.SelfAndDescendants())
                yield return d;
    }

    public override string ToString() => $"{ComponentInfo.ArabicNames.GetValueOrDefault(Type, Type.ToString())} — {Name}";
}

/// <summary>Well-known keys for <see cref="ComponentDef.Props"/>.</summary>
public static class PropKeys
{
    public const string QueryId = "QueryId", Layer = "StudioLayer";
    public const string Foreground = "Foreground", Background = "Background", FontSize = "FontSize", FontWeight = "FontWeight",
        FontFamily = "FontFamily", BorderColor = "BorderColor", BorderThickness = "BorderThickness", CornerRadius = "CornerRadius",
        Padding = "Padding", Shadow = "Shadow", TextAlign = "TextAlign", Icon = "Icon", Tooltip = "Tooltip",
        TableId = "TableId", FieldId = "FieldId", FormId = "FormId", ReportId = "ReportId", ScreenId = "ScreenId",
        Variable = "Variable", SourceComponent = "SourceComponent", TargetComponent = "TargetComponent",
        ChartType = "ChartType", Aggregate = "Aggregate", ValueFieldId = "ValueFieldId", GroupFieldId = "GroupFieldId",
        DateFieldId = "DateFieldId", EndDateFieldId = "EndDateFieldId", Period = "Period", Filter = "Filter", PageSize = "PageSize",
        Columns = "Columns", Choices = "Choices", Value = "Value", Tab = "Tab", Dock = "Dock", GridRow = "GridRow", GridColumn = "GridColumn",
        RowSpan = "RowSpan", ColumnSpan = "ColumnSpan", Orientation = "Orientation", Placeholder = "Placeholder", ImagePath = "ImagePath",
        TitleFieldId = "TitleFieldId", ParentFieldId = "ParentFieldId", StatusFieldId = "StatusFieldId", Expression = "Expression",
        Format = "Format", ShowToolbar = "ShowToolbar", AllowAdd = "AllowAdd", AllowEdit = "AllowEdit", AllowDelete = "AllowDelete",
        Minimum = "Minimum", Maximum = "Maximum", HoverBackground = "HoverBackground", Margin = "Margin", ComparePrevious = "ComparePrevious",
        Tabs = "Tabs", GridRows = "GridRows", GridColumns = "GridColumns";
}
