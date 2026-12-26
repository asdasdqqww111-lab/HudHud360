using System.Collections;
using System.Text;
using HudHud360.Core.Common;

namespace HudHud360.Core.Expressions;

/// <summary>Only data keys and bounded collections are traversable; never CLR members or arbitrary iterators.</summary>
internal static class ExpressionData
{
    internal const int MaxItems = 10_000;
    internal const int MaxText = 65_536;
    internal const int MaxPath = 8;

    internal static HudHudException Error(string message) => new(ErrorCategory.Expression, message);
    internal static string Text(string text) => text.Length <= MaxText ? text : throw Error("تجاوز النص الحد المسموح.");

    internal static string Join(IEnumerable<object?> items, string separator = "")
    {
        var result = new StringBuilder();
        var first = true;
        foreach (var item in items)
        {
            var text = Values.Text(item);
            if ((long)result.Length + text.Length + (first ? 0 : separator.Length) > MaxText)
                throw Error("تجاوز النص الحد المسموح.");
            if (!first) result.Append(separator);
            result.Append(text);
            first = false;
        }
        return result.ToString();
    }

    internal static bool IsList(object? value) => value is IList or IReadOnlyList<object?>;

    internal static int Count(object? value)
    {
        var count = value switch
        {
            Array { Rank: > 1 } => throw Error("قائمة متداخلة غير مدعومة."),
            IList list => list.Count,
            IReadOnlyList<object?> list => list.Count,
            _ => throw Error("القيمة ليست قائمة.")
        };
        return count is >= 0 and <= MaxItems ? count : throw Error("تجاوزت القائمة الحد المسموح.");
    }

    internal static IEnumerable<object?> Items(object? value)
    {
        var count = Count(value);
        var textBudget = MaxText;
        for (var i = 0; i < count; i++)
        {
            var item = value is IList l ? l[i] : ((IReadOnlyList<object?>)value!)[i];
            if (item is string s && (textBudget -= s.Length) < 0) throw Error("تجاوزت نصوص القائمة الحد المسموح.");
            yield return item is DBNull ? null : item;
        }
    }

    internal static IEnumerable<object?> Flatten(IReadOnlyList<object?> args)
    {
        var count = 0;
        foreach (var arg in args)
        {
            if (!IsList(arg))
            {
                if (arg is IEnumerable and not string) throw Error("قيمة تجميع غير صالحة.");
                yield return arg;
                continue;
            }
            foreach (var item in Items(arg))
            {
                if (++count > MaxItems || IsList(item)) throw Error("قائمة متداخلة أو طويلة جداً.");
                yield return item;
            }
        }
    }

    internal static object? Resolve(IExpressionScope scope, string name, ref int steps)
    {
        // A literal key takes precedence (including $user.attribute and existing dotted column names).
        if (scope.TryGet(name, out var value)) return value is DBNull ? null : value;
        var path = name.Split('.');
        if (path.Length is < 2 or > MaxPath || path.Any(string.IsNullOrWhiteSpace) || !scope.TryGet(path[0], out value))
            throw Error($"الحقل أو المتغير «{name}» غير موجود.");
        for (var i = 1; i < path.Length; i++)
        {
            if (!IsList(value)) { value = Field(value, path[i], ref steps); continue; }
            var projection = new List<object?>();
            var textBudget = MaxText;
            foreach (var row in Items(value))
            {
                var item = row;
                for (var j = i; j < path.Length; j++) item = Field(item, path[j], ref steps);
                if (IsList(item)) throw Error("قائمة متداخلة غير مدعومة.");
                if (item is string s && (textBudget -= s.Length) < 0) throw Error("تجاوزت نصوص القائمة الحد المسموح.");
                projection.Add(item);
            }
            return projection;
        }
        return value;
    }

    private static object? Field(object? row, string key, ref int steps)
    {
        ExpressionEvaluator.Step(ref steps);
        if (row is null or DBNull) return null;
        if (row is IReadOnlyDictionary<string, object?> map)
        {
            if (map.TryGetValue(key, out var exact)) return exact is DBNull ? null : exact;
            foreach (var pair in map)
            {
                ExpressionEvaluator.Step(ref steps);
                if (key.Equals(pair.Key, StringComparison.OrdinalIgnoreCase)) return pair.Value is DBNull ? null : pair.Value;
            }
        }
        else if (row is IDictionary dictionary)
        {
            if (dictionary.Contains(key))
            {
                var exact = dictionary[key];
                return exact is DBNull ? null : exact;
            }
            foreach (DictionaryEntry pair in dictionary)
            {
                ExpressionEvaluator.Step(ref steps);
                if (pair.Key is string k && key.Equals(k, StringComparison.OrdinalIgnoreCase)) return pair.Value is DBNull ? null : pair.Value;
            }
        }
        throw Error($"حقل القاموس «{key}» غير موجود.");
    }
}
