namespace HudHud360.Domain.Data;

public sealed class TableDef
{
    public string Id { get; set; } = Ids.New();
    /// <summary>Physical table name (English identifier, stable unless the designer renames it explicitly).</summary>
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? DisplayNameEn { get; set; }
    public string? Description { get; set; }
    public string? Icon { get; set; }
    public List<FieldDef> Fields { get; set; } = [];
    public List<IndexDef> Indexes { get; set; } = [];
    /// <summary>Field shown when a record of this table is referenced elsewhere.</summary>
    public string? DisplayFieldId { get; set; }
    public bool IsJunction { get; set; }
    // Optional design metadata only; does not change the physical table.
    public double? DiagramX { get; set; }
    public double? DiagramY { get; set; }
    /// <summary>ERD card expanded state (Phase 4 EntityCard persistence; view-only, additive).</summary>
    public bool DiagramExpanded { get; set; }
    public Logic.OperationBinding? BeforeSaveValidation { get; set; }

    public FieldDef? Field(string idOrName) =>
        Fields.FirstOrDefault(f => f.Id == idOrName) ?? Fields.FirstOrDefault(f => string.Equals(f.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    public FieldDef? DisplayField => (DisplayFieldId is null ? null : Field(DisplayFieldId))
        ?? Fields.FirstOrDefault(f => f.Type is FieldType.ShortText or FieldType.AutoNumber);

    public IEnumerable<FieldDef> OrderedFields => Fields.OrderBy(f => f.Order);

    public override string ToString() => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName;
}

public sealed class IndexDef
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public List<string> FieldIds { get; set; } = [];
    public bool Unique { get; set; }
}

public enum RelationType { OneToOne, OneToMany, ManyToMany }
public enum ReferentialAction { Restrict, Cascade, SetNull, NoAction }

/// <summary>
/// Relationship between two tables. For 1:1 / 1:N the child (<see cref="ToTableId"/>) holds a Relation field
/// (<see cref="ForeignKeyFieldId"/>) referencing the parent (<see cref="FromTableId"/>). For N:N a junction table is used.
/// </summary>
public sealed class RelationDef
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public RelationType Type { get; set; } = RelationType.OneToMany;
    public string FromTableId { get; set; } = "";
    public string ToTableId { get; set; } = "";
    public string? ForeignKeyFieldId { get; set; }
    public string? JunctionTableId { get; set; }
    public ReferentialAction OnDelete { get; set; } = ReferentialAction.Restrict;
    public ReferentialAction OnUpdate { get; set; } = ReferentialAction.Cascade;
}

/// <summary>Reserved system columns present in every user table.</summary>
public static class SystemColumns
{
    public const string Id = "id";
    public const string CreatedAt = "_created_at";
    public const string CreatedBy = "_created_by";
    public const string UpdatedAt = "_updated_at";
    public const string UpdatedBy = "_updated_by";
    public const string Archived = "_archived";
    public const string Draft = "_draft";
    /// <summary>Monotonic row version for optimistic concurrency (bumped on every update).</summary>
    public const string Version = "_version";
    public static readonly string[] All = [Id, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy, Archived, Draft, Version];
}
