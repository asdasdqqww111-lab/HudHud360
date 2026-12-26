using HudHud360.Core.Common;

namespace HudHud360.Core.Expressions;

/// <summary>Interprets an AST. Pure, bounded, no reflection, no I/O, no SQL.</summary>
public static class ExpressionEvaluator
{
    private const int MaxSteps = 100_000;

    public static object? Evaluate(string expression, IExpressionScope scope) => Evaluate(ExpressionCache.Get(expression), scope);

    public static object? Evaluate(ExprNode node, IExpressionScope scope)
    {
        var steps = 0;
        try { return Eval(node, scope, ref steps); }
        catch (Exception ex) when (ex is FormatException or ArithmeticException or ArgumentException or InvalidCastException)
        {
            throw new HudHudException(ErrorCategory.Expression, "تعذر حساب قيمة المعادلة.", ex);
        }
    }

    public static bool EvaluateBool(string expression, IExpressionScope scope) => Values.Truthy(Evaluate(expression, scope));

    /// <summary>Returns the set of variable names referenced by an expression (used for dependency checks and validation).</summary>
    public static IReadOnlySet<string> Variables(ExprNode node)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(ExprNode n)
        {
            switch (n)
            {
                case VariableNode v: set.Add(v.Name); break;
                case UnaryNode u: Walk(u.Operand); break;
                case BinaryNode b: Walk(b.Left); Walk(b.Right); break;
                case CallNode c: foreach (var a in c.Args) Walk(a); break;
            }
        }
        Walk(node);
        return set;
    }

    internal static void Step(ref int steps, int amount = 1)
    {
        if (amount > MaxSteps - steps) throw ExpressionData.Error("تجاوزت المعادلة حد التنفيذ المسموح.");
        steps += amount;
    }

    private static object? Eval(ExprNode node, IExpressionScope scope, ref int steps)
    {
        Step(ref steps);
        var result = Execute(node, scope, ref steps);
        if (result is string text) ExpressionData.Text(text);
        if (ExpressionData.IsList(result)) Step(ref steps, ExpressionData.Count(result));
        return result;
    }

    private static object? Execute(ExprNode node, IExpressionScope scope, ref int steps)
    {
        switch (node)
        {
            case LiteralNode lit: return lit.Value;
            case VariableNode v: return ExpressionData.Resolve(scope, v.Name, ref steps);
            case UnaryNode u:
                var operand = Eval(u.Operand, scope, ref steps);
                if (u.Op == "not") return !Values.Truthy(operand);
                if (Values.IsEmpty(operand)) return null;
                return u.Op == "+" ? Values.Number(operand) : -Values.Number(operand);
            case CallNode c:
                ExpressionFunctions.Validate(c.Name, c.Args.Count);
                if (c.Name == "IF")
                    return Values.Truthy(Eval(c.Args[0], scope, ref steps)) ? Eval(c.Args[1], scope, ref steps) : Eval(c.Args[2], scope, ref steps);
                if (c.Name is "AND" or "OR")
                {
                    var stop = c.Name == "OR";
                    foreach (var arg in c.Args) if (Values.Truthy(Eval(arg, scope, ref steps)) == stop) return stop;
                    return !stop;
                }
                if (c.Name == "SWITCH")
                {
                    var key = Eval(c.Args[0], scope, ref steps);
                    for (var i = 1; i < c.Args.Count - 1; i += 2)
                        if (Values.Equals(key, Eval(c.Args[i], scope, ref steps))) return Eval(c.Args[i + 1], scope, ref steps);
                    return Eval(c.Args[^1], scope, ref steps);
                }
                if (c.Name == "COALESCE")
                {
                    foreach (var arg in c.Args)
                    {
                        var item = Eval(arg, scope, ref steps);
                        if (!Values.IsEmpty(item)) return item;
                    }
                    return null;
                }
                var args = new object?[c.Args.Count];
                for (var i = 0; i < args.Length; i++) args[i] = Eval(c.Args[i], scope, ref steps);
                return ExpressionFunctions.Invoke(c.Name, args, scope);
            case BinaryNode b:
                if (b.Op == "and") return Values.Truthy(Eval(b.Left, scope, ref steps)) && Values.Truthy(Eval(b.Right, scope, ref steps));
                if (b.Op == "or") return Values.Truthy(Eval(b.Left, scope, ref steps)) || Values.Truthy(Eval(b.Right, scope, ref steps));
                var l = Eval(b.Left, scope, ref steps);
                var r = Eval(b.Right, scope, ref steps);
                return Binary(b.Op, l, r);
            default:
                throw new HudHudException(ErrorCategory.Expression, "عقدة غير معروفة في المعادلة.");
        }
    }

    private static object? Binary(string op, object? l, object? r)
    {
        switch (op)
        {
            case "xor": return Values.Truthy(l) ^ Values.Truthy(r);
            case "=": return Values.Equals(l, r);
            case "!=": return !Values.Equals(l, r);
            case ">": return Values.Compare(l, r) > 0;
            case "<": return Values.Compare(l, r) < 0;
            case ">=": return Values.Compare(l, r) >= 0;
            case "<=": return Values.Compare(l, r) <= 0;
            case "&": return Values.Text(l) + Values.Text(r);
        }
        // date arithmetic: date + number (days), date - date (days)
        if (op is "+" or "-" && Values.TryDate(l, out var dl) && l is DateTime or DateTimeOffset or DateOnly or string { Length: >= 8 } && !Values.TryNumber(l, out _))
        {
            if (op == "-" && Values.TryDate(r, out var dr) && !Values.TryNumber(r, out _)) return (decimal)(dl - dr).Ticks / TimeSpan.TicksPerDay;
            if (Values.TryNumber(r, out var days)) return dl.AddDays((double)(op == "+" ? days : -days));
        }
        if (op == "+" && (l is string && !Values.TryNumber(l, out _) || r is string && !Values.TryNumber(r, out _)))
            return Values.Text(l) + Values.Text(r);
        if (Values.IsEmpty(l) && Values.IsEmpty(r)) return null;
        var a = Values.IsEmpty(l) ? 0 : Values.Number(l);
        var bb = Values.IsEmpty(r) ? 0 : Values.Number(r);
        try
        {
            return op switch
            {
                "+" => a + bb,
                "-" => a - bb,
                "^" => ExpressionFunctions.Power(a, bb),
                "*" => a * bb,
                "/" => bb == 0 ? throw new HudHudException(ErrorCategory.Expression, "قسمة على صفر.") : a / bb,
                "%" => bb == 0 ? throw new HudHudException(ErrorCategory.Expression, "قسمة على صفر.") : a % bb,
                _ => throw new HudHudException(ErrorCategory.Expression, $"عامل غير معروف {op}")
            };
        }
        catch (OverflowException ex) { throw new HudHudException(ErrorCategory.Expression, "تجاوز الناتج الحد المسموح للأرقام.", ex); }
    }
}

internal static class ExpressionCache
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ExprNode> Cache = new();
    public static ExprNode Get(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression) || expression.Length > ExpressionParser.MaxLength)
            return ExpressionParser.Parse(expression);
        if (Cache.TryGetValue(expression, out var n)) return n;
        n = ExpressionParser.Parse(expression);
        if (Cache.Count > 5000) Cache.Clear();
        Cache[expression] = n;
        return n;
    }
}
