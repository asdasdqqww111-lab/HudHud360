namespace HudHud360.Domain.Logic;

public enum AggregateKind { None, Count, Sum, Average, Min, Max, CountDistinct }

public sealed class ReportDef
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Subtitle { get; set; }
    public string TableId { get; set; } = "";
    public string? QueryId { get; set; }
    public List<ReportColumn> Columns { get; set; } = [];
    public ConditionNode? Filter { get; set; }
    public List<SortSpec> Sort { get; set; } = [];
    /// <summary>Column path used to group rows (optional).</summary>
    public string? GroupBy { get; set; }
    public bool ShowGrandTotals { get; set; } = true;
    public bool IncludeArchived { get; set; }
    public string? HeaderText { get; set; }
    public string? FooterText { get; set; }
    public bool ShowLogo { get; set; } = true;
    public bool ShowPageNumbers { get; set; } = true;
    public bool ShowPrintDate { get; set; } = true;
    public bool Landscape { get; set; }
    public List<string> Signatures { get; set; } = [];
    public bool RightToLeft { get; set; } = true;
    public override string ToString() => string.IsNullOrWhiteSpace(Title) ? Name : Title;
}

/// <summary>Column of a report or query. <see cref="Path"/> is a field name or "RelationField.TargetField" (one-level lookup), or "=expr".</summary>
public sealed class ReportColumn
{
    public OperationBinding? Operation { get; set; }
    public string Path { get; set; } = "";
    public string? Header { get; set; }
    public AggregateKind Aggregate { get; set; } = AggregateKind.None;
    public string? Format { get; set; }
    public double Width { get; set; } = 1;
}

public sealed class SortSpec
{
    public string Path { get; set; } = "";
    public bool Descending { get; set; }
}
