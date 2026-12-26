using HudHud360.Core.Common;
using HudHud360.Domain.Logic;

namespace HudHud360.Core.Expressions;

/// <summary>Evaluates structured <see cref="ConditionNode"/> trees in memory (rules, workflows, tests).</summary>
public static class ConditionEvaluator
{
    public static bool Evaluate(ConditionNode? node, IExpressionScope scope)
    {
        if (node is null) return true;
        var result = node.Kind switch
        {
            ConditionKind.Group => node.Children.Count == 0 || (node.Logic == LogicOp.And
                ? node.Children.All(c => Evaluate(c, scope))
                : node.Children.Any(c => Evaluate(c, scope))),
            ConditionKind.Expression => string.IsNullOrWhiteSpace(node.Expression) || ExpressionEvaluator.EvaluateBool(node.Expression, scope),
            _ => Compare(node, scope)
        };
        return node.Negate ? !result : result;
    }

    public static object? ResolveOperand(OperandKind kind, string? raw, IExpressionScope scope) => kind switch
    {
        OperandKind.Field => raw is not null && scope.TryGet(raw, out var v) ? v : null,
        OperandKind.Expression => string.IsNullOrWhiteSpace(raw) ? null : ExpressionEvaluator.Evaluate(raw, scope),
        OperandKind.CurrentUser => scope.UserName,
        OperandKind.Today => DateTime.Today,
        OperandKind.Now => DateTime.Now,
        _ => raw
    };

    private static bool Compare(ConditionNode n, IExpressionScope scope)
    {
        if (string.IsNullOrWhiteSpace(n.Field)) throw new HudHudException(ErrorCategory.Validation, "شرط بدون حقل.");
        scope.TryGet(n.Field, out var left);
        var right = ResolveOperand(n.RightKind, n.Value, scope);
        var lt = Values.Text(left);
        var rt = Values.Text(right);
        // Ordering comparisons with an empty side are false (same semantics as SQL NULL, so in-memory rules match SQL filters).
        if (n.Operator is CompareOp.GreaterThan or CompareOp.GreaterOrEqual or CompareOp.LessThan or CompareOp.LessOrEqual or CompareOp.Between
            && (Values.IsEmpty(left) || Values.IsEmpty(right))) return false;
        return n.Operator switch
        {
            CompareOp.Equals => Values.Equals(left, right),
            CompareOp.NotEquals => !Values.Equals(left, right),
            CompareOp.GreaterThan => Values.Compare(left, right) > 0,
            CompareOp.GreaterOrEqual => Values.Compare(left, right) >= 0,
            CompareOp.LessThan => Values.Compare(left, right) < 0,
            CompareOp.LessOrEqual => Values.Compare(left, right) <= 0,
            CompareOp.Contains => lt.Contains(rt, StringComparison.CurrentCultureIgnoreCase),
            CompareOp.NotContains => !lt.Contains(rt, StringComparison.CurrentCultureIgnoreCase),
            CompareOp.StartsWith => lt.StartsWith(rt, StringComparison.CurrentCultureIgnoreCase),
            CompareOp.EndsWith => lt.EndsWith(rt, StringComparison.CurrentCultureIgnoreCase),
            CompareOp.IsEmpty => Values.IsEmpty(left),
            CompareOp.IsNotEmpty => !Values.IsEmpty(left),
            CompareOp.Between => Values.Compare(left, right) >= 0 && Values.Compare(left, ResolveOperand(n.RightKind == OperandKind.Field ? OperandKind.Field : OperandKind.Value, n.Value2, scope)) <= 0,
            CompareOp.In => rt.Split([',', '،', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(x => Values.Equals(left, x)),
            _ => false
        };
    }

    /// <summary>Human-readable Arabic description of a condition (used in designers and logs).</summary>
    public static string Describe(ConditionNode? node, Func<string, string>? fieldName = null)
    {
        if (node is null) return "دائماً";
        fieldName ??= f => f;
        string s = node.Kind switch
        {
            ConditionKind.Expression => node.Expression ?? "",
            ConditionKind.Group when node.Children.Count == 0 => "دائماً",
            ConditionKind.Group => "(" + string.Join(node.Logic == LogicOp.And ? " و " : " أو ", node.Children.Select(c => Describe(c, fieldName))) + ")",
            _ => $"{fieldName(node.Field ?? "")} {ConditionNode.ArabicOps[node.Operator]}" + node.Operator switch
            {
                CompareOp.IsEmpty or CompareOp.IsNotEmpty => "",
                CompareOp.Between => $" {node.Value} و {node.Value2}",
                _ => node.RightKind switch
                {
                    OperandKind.Field => $" الحقل {fieldName(node.Value ?? "")}",
                    OperandKind.CurrentUser => " المستخدم الحالي",
                    OperandKind.Today => " تاريخ اليوم",
                    OperandKind.Now => " الوقت الحالي",
                    OperandKind.Expression => $" ={node.Value}",
                    _ => $" «{node.Value}»"
                }
            }
        };
        return node.Negate ? "ليس " + s : s;
    }
}
