namespace HudHud360.Data.Schema;

public enum MigrationStepKind { DropIndex, RetireTable, RenameTable, CreateTable, RetireColumn, RenameColumn, AddColumn, RebuildTable, CreateIndex }

public sealed class MigrationStep
{
    public MigrationStepKind Kind { get; init; }
    public string? TableId { get; init; }
    public string Description { get; init; } = "";
    public List<string> Sql { get; init; } = [];
    public bool ChangesExistingData => Kind is MigrationStepKind.RebuildTable or MigrationStepKind.RetireColumn or MigrationStepKind.RetireTable;
}

/// <summary>Result of comparing the design with the physical database. Nothing is executed until <c>Apply</c>.</summary>
public sealed class MigrationPlan
{
    public List<MigrationStep> Steps { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<string> Errors { get; } = [];
    public bool HasChanges => Steps.Count > 0;
    public bool CanApply => Errors.Count == 0;
    /// <summary>True when existing data is restructured; the platform takes an automatic backup first.</summary>
    public bool RequiresBackup => Steps.Any(s => s.ChangesExistingData);
    public string SqlPreview => string.Join(";\n", Steps.SelectMany(s => s.Sql)) + (Steps.Count > 0 ? ";" : "");
    public string Summary => Steps.Count == 0 ? "لا توجد تغييرات على بنية قاعدة البيانات." : string.Join("\n", Steps.Select(s => "• " + s.Description));
}
