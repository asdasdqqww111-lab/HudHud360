namespace HudHud360.Domain.Logic;

public enum ConditionKind { Group, Comparison, Expression }
public enum LogicOp { And, Or }
public enum CompareOp { Equals, NotEquals, GreaterThan, GreaterOrEqual, LessThan, LessOrEqual, Contains, NotContains, StartsWith, EndsWith, IsEmpty, IsNotEmpty, Between, In }
public enum OperandKind { Value, Field, Expression, CurrentUser, Today, Now }

/// <summary>Structured, visually editable condition tree (never compiled to raw SQL from user strings).</summary>
public sealed class ConditionNode
{
    public ConditionKind Kind { get; set; } = ConditionKind.Group;
    public LogicOp Logic { get; set; } = LogicOp.And;
    public bool Negate { get; set; }
    public List<ConditionNode> Children { get; set; } = [];
    public string? Field { get; set; }
    public CompareOp Operator { get; set; } = CompareOp.Equals;
    public OperandKind RightKind { get; set; } = OperandKind.Value;
    public string? Value { get; set; }
    public string? Value2 { get; set; }
    public string? Expression { get; set; }

    public static ConditionNode Compare(string field, CompareOp op, string? value, string? value2 = null) =>
        new() { Kind = ConditionKind.Comparison, Field = field, Operator = op, Value = value, Value2 = value2 };
    public static ConditionNode All(params ConditionNode[] nodes) => new() { Kind = ConditionKind.Group, Logic = LogicOp.And, Children = [.. nodes] };
    public static ConditionNode Any(params ConditionNode[] nodes) => new() { Kind = ConditionKind.Group, Logic = LogicOp.Or, Children = [.. nodes] };
    public static ConditionNode Expr(string expression) => new() { Kind = ConditionKind.Expression, Expression = expression };

    public bool IsEmptyGroup => Kind == ConditionKind.Group && Children.Count == 0;

    public static readonly IReadOnlyDictionary<CompareOp, string> ArabicOps = new Dictionary<CompareOp, string>
    {
        [CompareOp.Equals] = "يساوي", [CompareOp.NotEquals] = "لا يساوي", [CompareOp.GreaterThan] = "أكبر من",
        [CompareOp.GreaterOrEqual] = "أكبر من أو يساوي", [CompareOp.LessThan] = "أصغر من", [CompareOp.LessOrEqual] = "أصغر من أو يساوي",
        [CompareOp.Contains] = "يحتوي على", [CompareOp.NotContains] = "لا يحتوي على", [CompareOp.StartsWith] = "يبدأ بـ",
        [CompareOp.EndsWith] = "ينتهي بـ", [CompareOp.IsEmpty] = "فارغ", [CompareOp.IsNotEmpty] = "غير فارغ",
        [CompareOp.Between] = "بين قيمتين", [CompareOp.In] = "ضمن القائمة",
    };
}
