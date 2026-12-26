using System.Collections;
using System.Data;
using System.Globalization;
using System.Text.Json;
using HudHud360.Core.Common;
using HudHud360.Domain.Logic;

namespace HudHud360.Engines.Operations;

public sealed partial class ComplexOperationsEngine
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static HudHudException Invalid(string message) => new(ErrorCategory.Validation, message);
    private static HudHudException Limit() => new(ErrorCategory.Security, "تجاوزت العملية حدود حجم البيانات. قلّل الصفوف أو طول القيم.");
    private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);
    private static string[] Parts(string value) => value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static Dictionary<string, object?> ParseInputs(string json)
    {
        if (Blank(json)) return new(Names);
        if (json.Length > 2_000_000) throw Limit();
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                return (Dictionary<string, object?>)new ValueBudget(10_000).Copy(doc.RootElement)!;
        }
        catch (JsonException) { }
        throw Invalid("أدخل كائن JSON صالحاً بأسماء المدخلات وقيمها.");
    }

    // Only inert, bounded data enters the interpreter. In particular no reflection on CLR objects,
    // lazy iterators or references to the caller's mutable collections survive this boundary.
    private sealed class ValueBudget(int maxRows)
    {
        private int _cells = 250_000, _chars = 4_000_000;
        public object? Copy(object? value, int depth = 0)
        {
            if (depth > 16 || --_cells < 0) throw Limit();
            var map = new Dictionary<string, object?>(Names);
            void Add(string key, object? item)
            {
                if (Blank(key) || key.Length > 256 || map.Count >= 1024 || (_chars -= key.Length) < 0) throw Limit();
                if (!map.TryAdd(key, Copy(item, depth + 1))) throw Invalid("اسم مفتاح مكرر في البيانات.");
            }
            List<object?> List(int count, Func<int, object?> at)
            {
                if (count > maxRows) throw Limit();
                var items = new List<object?>(count);
                for (int i = 0; i < count; i++) items.Add(Copy(at(i), depth + 1));
                return items;
            }
            switch (value)
            {
                case JsonElement json:
                    switch (json.ValueKind)
                    {
                        case JsonValueKind.Object:
                            foreach (var p in json.EnumerateObject()) Add(p.Name, p.Value);
                            return map;
                        case JsonValueKind.Array: return List(json.GetArrayLength(), i => json[i]);
                        case JsonValueKind.Null: return null;
                        case JsonValueKind.True or JsonValueKind.False: return json.GetBoolean();
                        case JsonValueKind.String: return Copy(json.GetString(), depth);
                        case JsonValueKind.Number when json.TryGetDecimal(out var m): return m;
                        default: throw Invalid("قيمة غير صالحة أو خارج نطاق Decimal.");
                    }
                case IReadOnlyDictionary<string, object?> dict:
                    foreach (var (key, item) in dict) Add(key, item);
                    return map;
                case IDictionary dict:
                    foreach (DictionaryEntry p in dict) Add(p.Key as string ?? throw Invalid("المفاتيح نصية فقط."), p.Value);
                    return map;
                case IList l when value is not Array { Rank: > 1 }: return List(l.Count, i => l[i]);
                case IReadOnlyList<object?> l: return List(l.Count, i => l[i]);
                case DataTable table when table.Columns.Count <= 1024:
                    return List(table.Rows.Count, i => table.Columns.Cast<DataColumn>().ToDictionary(c => c.ColumnName, c => table.Rows[i][c]));
                case null or DBNull: return null;
                case string s: return s.Length <= 65_536 && (_chars -= s.Length) >= 0 ? s : throw Limit();
                case double d when double.IsFinite(d): return d;
                case float f when float.IsFinite(f): return (double)f;
                case byte or short or int or long or decimal or bool or DateOnly or DateTime or DateTimeOffset or Guid or TimeSpan: return value;
                default: throw Invalid("نوع بيانات غير مسموح به في العملية.");
            }
        }
    }

    private static Type SchemaType(OperationVariable v) => v.Type switch
    {
        OperationType.Integer => typeof(long), OperationType.Decimal => typeof(decimal), OperationType.Double => typeof(double),
        OperationType.String or OperationType.Enum => typeof(string), OperationType.Boolean => typeof(bool),
        OperationType.Date or OperationType.DateTime => typeof(DateTime), OperationType.Dictionary => typeof(Dictionary<string, object?>),
        OperationType.List or OperationType.DataTable => typeof(List<object?>), _ => typeof(object)
    };

    private static long Integer(object? value)
    {
        if (value is byte or short or int or long or decimal)
        {
            var n = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            if (n is >= long.MinValue and <= long.MaxValue && n == decimal.Truncate(n)) return (long)n;
        }
        throw Invalid("المطلوب عدد صحيح ضمن النطاق دون تقريب.");
    }

    private static object? Typed(OperationVariable v, object? value)
    {
        if (value is null && v.Nullable) return null;
        var inv = CultureInfo.InvariantCulture;
        switch (v.Type)
        {
            case OperationType.Object when value != null: return value;
            case OperationType.String when value is string: return value;
            case OperationType.Enum when value is string choice && Parts(v.Choices).Contains(choice): return choice;
            case OperationType.Boolean when value is bool: return value;
            case OperationType.Integer when value is byte or short or int or long or decimal: return Integer(value);
            case OperationType.Decimal when value is byte or short or int or long or decimal: return Convert.ToDecimal(value, inv);
            case OperationType.Double when value is byte or short or int or long or decimal or double: return Convert.ToDouble(value, inv);
            case OperationType.Date or OperationType.DateTime:
                DateTime date;
                if (value is DateOnly day) date = day.ToDateTime(TimeOnly.MinValue);
                else if (value is DateTime dt) date = dt;
                else if (value is DateTimeOffset offset) date = offset.UtcDateTime;
                else if (value is not string s || !DateTime.TryParseExact(s,
                    ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK", "yyyy-MM-ddTHH:mmK", "yyyy-MM-dd HH:mm:ss"],
                    inv, DateTimeStyles.RoundtripKind, out date)) break;
                if (v.Type == OperationType.DateTime || date.TimeOfDay == TimeSpan.Zero) return date;
                break;
            case OperationType.Guid when value is Guid: return value;
            case OperationType.Guid when value is string g && Guid.TryParse(g, out var guid): return guid;
            case OperationType.TimeSpan when value is TimeSpan: return value;
            case OperationType.TimeSpan when value is string t && TimeSpan.TryParseExact(t, "c", inv, out var time): return time;
            case OperationType.Dictionary when value is Dictionary<string, object?>: return value;
            case OperationType.List when value is IList: return value;
            case OperationType.DataTable when value is IList rows && rows.Cast<object?>().All(row => row is Dictionary<string, object?>): return value;
        }
        throw Invalid($"تحقق من قيمة «{v.Name}»؛ المطلوب {v.Type} {(v.Nullable ? "أو فراغ" : "غير فارغ")}.");
    }

    private static bool IsSensitive(string key) => new[] { "password", "secret", "token", "apikey", "api_key", "كلمة المرور", "سري" }
        .Any(word => key.Contains(word, StringComparison.OrdinalIgnoreCase)) || Names.Equals(key, "pin");

    // A debugger must not be able to mutate the execution state. Bound both per-frame and total trace storage.
    private sealed class DebugSnapshots
    {
        private int _remaining = 60_000;
        public Dictionary<string, object?> Capture(Dictionary<string, object?> vars)
        {
            int remaining = Math.Min(_remaining, 200);
            object? Visit(object? value, int depth)
            {
                if (depth > 4 || remaining-- <= 0 || _remaining-- <= 0) return "…";
                if (value is string text) return text.Length > 256 ? text[..256] + "…" : text;
                if (value is Dictionary<string, object?> map)
                {
                    var copy = new Dictionary<string, object?>(Names);
                    foreach (var (key, item) in map.Take(64))
                    {
                        if (remaining <= 0) break;
                        copy[key] = IsSensitive(key) ? "••••••" : Visit(item, depth + 1);
                    }
                    return copy;
                }
                if (value is IList list) return list.Cast<object?>().Take(16).Select(item => Visit(item, depth + 1)).ToList();
                return value;
            }
            return Visit(vars, 0) as Dictionary<string, object?> ?? new(Names);
        }
    }
}
