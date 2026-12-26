namespace HudHud360.Domain.Logic;

public enum RuleTrigger
{
    FormLoad, FieldChange, BeforeSave, AfterSave, Display,
    /// <summary>Fires before a record is deleted; a rule with BlockSave effects refuses the delete.</summary>
    BeforeDelete,
    /// <summary>Fires after a record is deleted (notifications / actions only — the record is gone).</summary>
    AfterDelete,
    /// <summary>Fires when a record is archived or restored (status transition).</summary>
    StatusChange,
    /// <summary>Fires once after a transactional operation commits (rules may notify / run actions).</summary>
    TransactionCompletion,
    /// <summary>Fires when one or more relation fields on a record change (post-commit).</summary>
    RelationChange,
    /// <summary>Fires when a user explicitly triggers an action/rule on a record (e.g. from a button or command).</summary>
    UserAction,
    /// <summary>Fires on workflow lifecycle events (step completed, approval, run finished, …).</summary>
    WorkflowEvent,
    /// <summary>Fires on a recurring schedule (driven by the local scheduler tick).</summary>
    Schedule
}
public enum RuleEffectType { Hide, Show, Disable, Enable, SetValue, SetRequired, ShowMessage, BlockSave, Notify, RunActions }

public sealed class RuleDef
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool Enabled { get; set; } = true;
    public string TableId { get; set; } = "";
    public List<RuleTrigger> Triggers { get; set; } = [RuleTrigger.FormLoad, RuleTrigger.FieldChange, RuleTrigger.BeforeSave];
    public int Priority { get; set; }
    /// <summary>IF / ELSE IF branches in order; a branch with null Condition is the ELSE branch.</summary>
    public List<RuleBranch> Branches { get; set; } = [];
    public override string ToString() => Name;
}

public sealed class RuleBranch
{
    public ConditionNode? Condition { get; set; }
    public List<RuleEffect> Effects { get; set; } = [];
}

public sealed class RuleEffect
{
    public RuleEffectType Type { get; set; }
    /// <summary>Field id, component name or action target depending on the effect.</summary>
    public string? Target { get; set; }
    /// <summary>Value or safe expression (prefix '=' means expression) for SetValue.</summary>
    public string? Value { get; set; }
    public string? Message { get; set; }
    public List<ActionStep> Actions { get; set; } = [];
}
