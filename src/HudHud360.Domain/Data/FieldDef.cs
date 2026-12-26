namespace HudHud360.Domain.Data;

/// <summary>Definition of a field. <see cref="Id"/> is stable; <see cref="Name"/> is the physical column name.</summary>
public sealed class FieldDef
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? DisplayNameEn { get; set; }
    public string? Description { get; set; }
    public FieldType Type { get; set; } = FieldType.ShortText;
    public bool Required { get; set; }
    public bool Unique { get; set; }
    public bool Indexed { get; set; }
    public bool ReadOnly { get; set; }
    public Logic.OperationBinding? BeforeSaveCalculation { get; set; }
    public bool HiddenInLists { get; set; }
    public string? DefaultValue { get; set; }
    public int Order { get; set; }
    public FieldSettings Settings { get; set; } = new();

    public FieldDef Clone() => new()
    {
        Id = Id, Name = Name, DisplayName = DisplayName, DisplayNameEn = DisplayNameEn, Description = Description, Type = Type,
        Required = Required, Unique = Unique, Indexed = Indexed, ReadOnly = ReadOnly, HiddenInLists = HiddenInLists,
        BeforeSaveCalculation = BeforeSaveCalculation?.Clone(),
        DefaultValue = DefaultValue, Order = Order, Settings = Settings.Clone()
    };

    public override string ToString() => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName;
}

/// <summary>Type-specific settings. Only the members relevant to a field's type are used.</summary>
public sealed class FieldSettings
{
    public int? PresetNumber { get; set; }
    public string? DisplayUnit { get; set; }
    public bool HideInForms { get; set; }
    public bool ExcludeSearch { get; set; }
    public bool ExcludeFilter { get; set; }
    public bool DisableListSort { get; set; }
    public bool OmitDefaultReport { get; set; }
    public int? MaxLength { get; set; }
    public int? MinLength { get; set; }
    public int? Decimals { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public string? Format { get; set; }
    public List<string> Choices { get; set; } = [];
    public List<string> AllowedExtensions { get; set; } = [];
    public double? MaxFileSizeMb { get; set; }
    public string? RegexPattern { get; set; }
    public string? ValidationMessage { get; set; }
    /// <summary>Safe expression evaluated as validation; must return true for valid values.</summary>
    public string? ValidationExpression { get; set; }
    public string? RelationTableId { get; set; }
    public string? RelationDisplayFieldId { get; set; }
    /// <summary>Expression for Calculated (stored) and Formula (read-time) fields.</summary>
    public string? Expression { get; set; }
    public string? AutoNumberPrefix { get; set; }
    public int AutoNumberPadding { get; set; } = 5;
    public int RatingMax { get; set; } = 5;
    public string? CurrencySymbol { get; set; }
    public string? ImageDisplay { get; set; }
    public string? Placeholder { get; set; }
    public string? HelpText { get; set; }
    /// <summary>For Relation fields with a target table: the relation that created this field.</summary>
    public string? RelationId { get; set; }

    public FieldSettings Clone() => new()
    {
        PresetNumber = PresetNumber, DisplayUnit = DisplayUnit, HideInForms = HideInForms,
        ExcludeSearch = ExcludeSearch, ExcludeFilter = ExcludeFilter, DisableListSort = DisableListSort, OmitDefaultReport = OmitDefaultReport,
        MaxLength = MaxLength, MinLength = MinLength, Decimals = Decimals, Min = Min, Max = Max, Format = Format,
        Choices = [.. Choices], AllowedExtensions = [.. AllowedExtensions], MaxFileSizeMb = MaxFileSizeMb,
        RegexPattern = RegexPattern, ValidationMessage = ValidationMessage, ValidationExpression = ValidationExpression,
        RelationTableId = RelationTableId, RelationDisplayFieldId = RelationDisplayFieldId, Expression = Expression,
        AutoNumberPrefix = AutoNumberPrefix, AutoNumberPadding = AutoNumberPadding, RatingMax = RatingMax,
        CurrencySymbol = CurrencySymbol, ImageDisplay = ImageDisplay, Placeholder = Placeholder, HelpText = HelpText,
        RelationId = RelationId
    };
}
