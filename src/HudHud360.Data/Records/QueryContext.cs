using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;

namespace HudHud360.Data.Records;

/// <summary>Parameters of a record listing query. All names are resolved against the TableDef – never concatenated from user input.</summary>
public sealed class RecordQuery
{
    public required TableDef Table { get; init; }
    public ConditionNode? Filter { get; set; }
    /// <summary>Record-level security filter (applied in the service layer).</summary>
    public ConditionNode? SecurityFilter { get; set; }
    /// <summary>Ad-hoc filter built by the user at run time (needs the Filter right and may not touch hidden fields); designed filters go in <see cref="Filter"/>.</summary>
    public ConditionNode? UserFilter { get; set; }
    public string? SearchText { get; set; }
    /// <summary>Restrict text search to these field ids (null = all searchable fields).</summary>
    public List<string>? SearchFieldIds { get; set; }
    public List<SortSpec> Sort { get; set; } = [];
    public int? Limit { get; set; }
    public int Offset { get; set; }
    public bool IncludeArchived { get; set; }
    public bool OnlyArchived { get; set; }
    public bool IncludeDrafts { get; set; } = true;
    public bool IncludeLookups { get; set; } = true;
    public IReadOnlyCollection<long>? Ids { get; set; }
}

/// <summary>Identity used when building filters (CurrentUser operand) and stamping records.</summary>
public sealed record UserRef(string Id, string UserName);

public sealed class PagedResult
{
    public List<Dictionary<string, object?>> Rows { get; init; } = [];
    public long Total { get; init; }
}

public sealed record GroupValue(string? Key, decimal Value, long Count);
