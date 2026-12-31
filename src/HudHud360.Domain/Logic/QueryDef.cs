namespace HudHud360.Domain.Logic;

public enum JoinKind { Left, Inner }
public enum QueryAggregate { None, Count, CountDistinct, Sum, Avg, Min, Max }

/// <summary>A join between two tables of the query through a Relation field (no free-form ON clauses).</summary>
public sealed class QueryJoin
{
    /// <summary>Alias of the new table inside the query (letters/digits/_ only), e.g. "c".</summary>
    public string Alias { get; set; } = "";
    public string TableId { get; set; } = "";
    /// <summary>Alias of an already-joined table.</summary>
    public string FromAlias { get; set; } = "t";
    /// <summary>Relation field that links the two: on FromAlias's table (forward, many→one) or on the new table (reverse, one→many).</summary>
    public string RelationFieldId { get; set; } = "";
    public JoinKind Kind { get; set; } = JoinKind.Left;
}

public sealed class QueryColumn
{
    /// <summary>When set, this is a derived column evaluated after SQL, not a field reference.</summary>
    public OperationBinding? Operation { get; set; }
    public string Alias { get; set; } = "t";
    /// <summary>Field id/name or a system column (id, _created_at …).</summary>
    public string Field { get; set; } = "";
    public string? Caption { get; set; }
    public QueryAggregate Aggregate { get; set; }
    /// <summary>Group by this column (only meaningful when some column aggregates).</summary>
    public bool GroupBy { get; set; }
}

public sealed class QuerySort
{
    public string Alias { get; set; } = "t";
    public string Field { get; set; } = "";
    public bool Descending { get; set; }
}

/// <summary>A visual multi-table query: designed in Studio, compiled to parameterized SQL by QueryService.</summary>
public sealed class QueryDef
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    /// <summary>Base table; alias is always "t".</summary>
    public string TableId { get; set; } = "";
    public List<QueryJoin> Joins { get; set; } = [];
    public List<QueryColumn> Columns { get; set; } = [];
    /// <summary>Filters per alias (structured conditions only).</summary>
    public Dictionary<string, ConditionNode> Filters { get; set; } = [];
    public List<QuerySort> Sort { get; set; } = [];
    public int Limit { get; set; } = 1000;
    public bool IncludeArchived { get; set; }
    /// <summary>Return only distinct rows (DISTINCT). Only valid when no aggregates are used.</summary>
    public bool Distinct { get; set; }
    /// <summary>Filter on aggregated results (HAVING). Field references resolve to the query's output columns (c0, c1, …).</summary>
    public ConditionNode? Having { get; set; }
    public OperationBinding? FilterOperation { get; set; }
    // ---- Query-studio metadata (additive; older saved designs deserialize with defaults) ----
    /// <summary>Free-text description shown in the saved-queries list.</summary>
    public string? Description { get; set; }
    /// <summary>User category/folder name for grouping saved queries.</summary>
    public string? Category { get; set; }
    /// <summary>Search tags.</summary>
    public List<string> Tags { get; set; } = [];
    public bool Favorite { get; set; }
    /// <summary>Raw SQL text when this saved query runs in SQL mode instead of the visual builder.
    /// Null/empty means the visual definition above is used.</summary>
    public string? Sql { get; set; }
    /// <summary>Declared runtime parameters (@Name). Values are always bound as parameters, never inlined into SQL.</summary>
    public List<QueryParameterDef> Parameters { get; set; } = [];
}

/// <summary>A declared runtime parameter of a saved query, e.g. <c>@ItemName</c> used with LIKE in SQL mode
/// or as a whole filter value in visual mode. The studio renders an editor per <see cref="Type"/> and the
/// engine binds the chosen value as a real SQL parameter.</summary>
public sealed class QueryParameterDef
{
    /// <summary>Parameter name without '@' (letters/digits/underscore).</summary>
    public string Name { get; set; } = "";
    public string? Label { get; set; }
    /// <summary>text | number | date | choice | lookup</summary>
    public string Type { get; set; } = "text";
    public string? DefaultValue { get; set; }
    public bool Required { get; set; }
    /// <summary>choice: comma- or newline-separated allowed values.</summary>
    public string? Choices { get; set; }
    /// <summary>lookup: id of the table whose records can be picked; the record id is the value.</summary>
    public string? LookupTableId { get; set; }
    public string? Description { get; set; }
}
