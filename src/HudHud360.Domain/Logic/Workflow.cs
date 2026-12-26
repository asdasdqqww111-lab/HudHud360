namespace HudHud360.Domain.Logic;

public enum WorkflowTriggerType { RecordCreated, RecordUpdated, RecordDeleted, StatusChanged, ConditionMet, DateReached, Schedule, Manual, TaskCompleted, AttachmentAdded, Approved }
public enum WorkflowStepType { Action, Condition, Delay, Approval, CreateTask, Notify, SetField, End }

public sealed class WorkflowDef
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool Enabled { get; set; } = true;
    public WorkflowTrigger Trigger { get; set; } = new();
    public List<WorkflowStep> Steps { get; set; } = [];
    /// <summary>Same workflow+record+trigger is not started again within this window (prevents loops/duplicates).</summary>
    public int PreventDuplicateSeconds { get; set; } = 5;
    public override string ToString() => Name;
}

public sealed class WorkflowTrigger
{
    public WorkflowTriggerType Type { get; set; } = WorkflowTriggerType.RecordCreated;
    public string? TableId { get; set; }
    public string? FieldId { get; set; }
    public string? Value { get; set; }
    public ConditionNode? Condition { get; set; }
    public int IntervalMinutes { get; set; } = 60;
    public int OffsetMinutes { get; set; }
}

public sealed class WorkflowStep
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public WorkflowStepType Type { get; set; } = WorkflowStepType.Action;
    public Dictionary<string, string> Params { get; set; } = [];
    public List<ActionStep> Actions { get; set; } = [];
    public ConditionNode? Condition { get; set; }
    /// <summary>Next step (null = following step in list).</summary>
    public string? NextStepId { get; set; }
    public string? TrueStepId { get; set; }
    public string? FalseStepId { get; set; }
    public int RetryCount { get; set; }
    public string? P(string key) => Params.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
    public override string ToString() => Name;
}

public enum WorkflowRunStatus { Running, Waiting, Completed, Failed, Paused, Cancelled }
