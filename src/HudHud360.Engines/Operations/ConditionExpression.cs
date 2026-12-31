using System.Globalization;
using HudHud360.Domain.Logic;

namespace HudHud360.Engines.Operations;

/// <summary>Converts the visual condition tree into a safe expression of the shared expression language. Values are always emitted as literals (quoted/escaped), never concatenated raw SQL or code.</summary>
public static class ConditionExpression
{
    public static string? ToExpression(ConditionNode? node)
    {
        if (node is null) return null;
        switch (node.Kind)
        {
            case ConditionKind.Group:
            {
                if (node.Children.Count == 0) return "TRUE";
                if (node.Children.Count == 1 && !node.Negate) return ToExpression(node.Children[0]);
                var op = node.Logic == LogicOp.Or ? "OR" : "AND";
                var inner = string.Join(", ", node.Children.Select(ToExpression).Where(e => !string.IsNullOrWhiteSpace(e)));
                if (string.IsNullOrWhiteSpace(inner)) return "TRUE";
                var combined = node.Children.Count > 1 ? $"{op}({inner})" : inner;
                return node.Negate ? $"NOT({combined})" : combined;
            }
            case ConditionKind.Expression:
                return string.IsNullOrWhiteSpace(node.Expression) ? null : node.Expression!.Trim();
            default:
                return Comparison(node);
        }
    }

    private static string? Comparison(ConditionNode node)
    {
        if (string.IsNullOrWhiteSpace(node.Field)) return null;
        var left = FieldRef(node.Field!);
        var op = node.Operator;
        string Right(string? raw) => node.RightKind switch
        {
            OperandKind.Field => string.IsNullOrWhiteSpace(raw) ? "NULL" : FieldRef(raw!),
            OperandKind.Expression => string.IsNullOrWhiteSpace(raw) ? "NULL" : raw!.Trim(),
            OperandKind.CurrentUser => "USER()",
            OperandKind.Today => "TODAY()",
            OperandKind.Now => "NOW()",
            _ => Literal(raw)
        };
        string expr = op switch
        {
            CompareOp.Equals => $"{left} = {Right(node.Value)}",
            CompareOp.NotEquals => $"{left} != {Right(node.Value)}",
            CompareOp.GreaterThan => $"{left} > {Right(node.Value)}",
            CompareOp.GreaterOrEqual => $"{left} >= {Right(node.Value)}",
            CompareOp.LessThan => $"{left} < {Right(node.Value)}",
            CompareOp.LessOrEqual => $"{left} <= {Right(node.Value)}",
            CompareOp.Contains => $"CONTAINS({left}, {Right(node.Value)})",
            CompareOp.NotContains => $"NOT(CONTAINS({left}, {Right(node.Value)}))",
            CompareOp.StartsWith => $"STARTSWITH({left}, {Right(node.Value)})",
            CompareOp.EndsWith => $"ENDSWITH({left}, {Right(node.Value)})",
            CompareOp.IsEmpty => $"ISEMPTY({left})",
            CompareOp.IsNotEmpty => $"ISNOTEMPTY({left})",
            CompareOp.Between => $"BETWEEN({left}, {Literal(node.Value)}, {Literal(node.Value2)})",
            CompareOp.In => InList(left, node),
            _ => $"{left} = {Right(node.Value)}"
        };
        return node.Negate ? $"NOT({expr})" : expr;
    }

    private static string InList(string left, ConditionNode node)
    {
        var parts = (node.Value ?? "").Split([',', '،', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return "IN(" + left + (parts.Length == 0 ? "" : ", " + string.Join(", ", parts.Select(Literal))) + ")";
    }

    public static string FieldRef(string field)
    {
        var name = field.Trim();
        if (name.StartsWith('[') && name.EndsWith(']')) return name;
        return "[" + name.Replace("]", "") + "]";
    }

    /// <summary>Emits a safe literal: numbers and TRUE/FALSE stay raw, everything else becomes a quoted string with escaped quotes.</summary>
    public static string Literal(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "NULL";
        var text = raw.Trim();
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return number.ToString(CultureInfo.InvariantCulture);
        if (string.Equals(text, "TRUE", StringComparison.OrdinalIgnoreCase) || string.Equals(text, "FALSE", StringComparison.OrdinalIgnoreCase))
            return text.ToUpperInvariant();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"') return text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>Readable Arabic description of a condition (for summaries and help panels).</summary>
    public static string Describe(ConditionNode? node, Func<string, string>? fieldName = null) =>
        HudHud360.Core.Expressions.ConditionEvaluator.Describe(node, fieldName);
}
