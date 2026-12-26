namespace HudHud360.Domain.Logic;

public enum OperationStatus { Draft, Published, Archived }
public enum OperationType { String, Integer, Decimal, Double, Boolean, Date, DateTime, TimeSpan, Guid, Enum, Object, List, Dictionary, DataTable }
public enum OperationScope { Input, Output, Local, Temporary, Group, Shared, Field }
public enum OperationKind
{
    Start, End, Return, Stop, Continue, Break, Set, If, Switch, Validate,
    Repeat, ForEach, While, DoWhile, Call, Parallel, Wait, Rules,
    Read, Query, Create, Update, Delete, Filter, Sort, Group, Merge, Map,
    Begin, Commit, Rollback, Comment,
    // Office file generation (HH-010): appended at the end so previously stored numeric kinds keep their meaning.
    ExportExcel, CreateWord, CreatePresentation
}

public sealed class OperationVariable
{
    public string Name { get; set; } = "";
    public OperationType Type { get; set; } = OperationType.Decimal;
    public OperationScope Scope { get; set; } = OperationScope.Input;
    public bool Nullable { get; set; }
    public string Default { get; set; } = ""; // expression, not executable code
    public string Choices { get; set; } = ""; // enum members separated by |
    public string Group { get; set; } = "";
}

public sealed class OperationNode
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public OperationKind Kind { get; set; }
    public double X { get; set; } = 40;
    public double Y { get; set; } = 40;
    public string Group { get; set; } = "";
    public string Comment { get; set; } = "";
    public bool Breakpoint { get; set; }
    public string Expression { get; set; } = "";
    public string Target { get; set; } = ""; // result variable or loop item
    public string Reference { get; set; } = ""; // table, query or operation id / second dataset
    public Dictionary<string,string> Bindings { get; set; } = []; // field or parameter -> expression; Parallel: result -> expression
    public Dictionary<string,string> ParallelOperations { get; set; } = []; // Parallel only: result variable -> published operation id (instead of Bindings)
    public string AwaitBranch { get; set; } = ""; // empty: join all operations; otherwise publish only this branch
    public string Next { get; set; } = "";
    public string Alternate { get; set; } = ""; // false / exit loop / default
    public Dictionary<string,string> Cases { get; set; } = [];
    public string OnError { get; set; } = "";
    public int Retries { get; set; }
    public bool Optional { get; set; }
    public int TimeoutMs { get; set; }
    public override string ToString() => string.IsNullOrEmpty(Name) ? Kind.ToString() : Name;
}

public sealed class ComplexOperation
{
    public string OperationId { get; set; } = Ids.New();
    public string SystemId { get; set; } = "";
    public string Name { get; set; } = "عملية جديدة";
    public string EnglishName { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "عام";
    public OperationStatus Status { get; set; }
    public bool Favorite { get; set; }
    public bool Shared { get; set; }
    public int Version { get; set; } = 1;
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public int MaxSteps { get; set; } = 5000;
    public int TimeoutMs { get; set; } = 30000;
    public int MaxRows { get; set; } = 1000;
    public string AllowedRoles { get; set; } = ""; // | separated, additional to platform permissions
    public string IdempotencyKey { get; set; } = ""; // optional expression required on writes
    public List<OperationVariable> Variables { get; set; } = [];
    public List<OperationNode> Nodes { get; set; } = [];
    public override string ToString() => Name;
}
