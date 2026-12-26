using System.Collections;

namespace HudHud360.Core.Expressions;

/// <summary>HudHud Expression Language: checks and interprets the shared, allow-listed AST, never user code.</summary>
public static class HudHudExpressionLanguage
{
    /// <summary>Checks all branches, without reading data. A supplied schema is closed; object denotes a dynamic value.</summary>
    public static ExprNode Check(string expression, IReadOnlyDictionary<string, Type>? types = null)
    {
        var node = ExpressionCache.Get(expression);
        var schema = types == null ? null : new Dictionary<string, Type>(types, StringComparer.OrdinalIgnoreCase);
        new Checker(schema).Infer(node);
        return node;
    }

    public static object? Evaluate(string expression, IReadOnlyDictionary<string, object?> variables,
        string? userName = null, IReadOnlyCollection<string>? roles = null)
    {
        var node = Check(expression);
        return ExpressionEvaluator.Evaluate(node, new DictionaryScope(variables, userName: userName, roles: roles));
    }

    private enum Kind { Unknown, Null, Number, Text, Date, Boolean, List, Record }

    private sealed class Checker(Dictionary<string, Type>? schema)
    {
        public Kind Infer(ExprNode node) => node switch
        {
            LiteralNode { Value: null } => Kind.Null,
            LiteralNode literal => Classify(literal.Value!.GetType()),
            VariableNode variable => Variable(variable.Name),
            UnaryNode unary => Unary(unary.Op, Infer(unary.Operand)),
            BinaryNode binary => Binary(binary.Op, Infer(binary.Left), Infer(binary.Right)),
            CallNode call => Function(call),
            _ => throw ExpressionData.Error("عقدة غير معروفة في المعادلة.")
        };

        private static Kind Classify(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(object)) return Kind.Unknown;
            if (type == typeof(DateTimeOffset) || type == typeof(DateOnly)) return Kind.Date;
            if (typeof(IDictionary).IsAssignableFrom(type) || typeof(IReadOnlyDictionary<string, object?>).IsAssignableFrom(type)
                || typeof(IDictionary<string, object?>).IsAssignableFrom(type)) return Kind.Record;
            if (typeof(IList).IsAssignableFrom(type) || typeof(IReadOnlyList<object?>).IsAssignableFrom(type)
                || type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(IList<>) || type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)))
                return Kind.List;
            return Type.GetTypeCode(type) switch
            {
                TypeCode.DBNull => Kind.Null,
                TypeCode.Byte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 or TypeCode.Decimal or TypeCode.Double or TypeCode.Single => Kind.Number,
                TypeCode.Boolean => Kind.Boolean,
                TypeCode.String => Kind.Text,
                TypeCode.DateTime => Kind.Date,
                _ => throw ExpressionData.Error("نوع متغير غير مدعوم في المعادلة.")
            };
        }

        private Kind Variable(string name)
        {
            if (schema is not null && schema.TryGetValue(name, out var exact)) return Classify(exact);
            var path = name.Split('.');
            if (path.Length > ExpressionData.MaxPath || path.Any(string.IsNullOrWhiteSpace)) throw ExpressionData.Error("مسار حقل غير صالح.");
            if (schema == null) return Kind.Unknown;
            if (!schema.TryGetValue(path[0], out var root)) throw ExpressionData.Error($"المتغير «{name}» غير معرّف.");
            return Classify(root) switch
            {
                Kind.List => Kind.List,
                Kind.Unknown or Kind.Record => Kind.Unknown,
                _ => throw ExpressionData.Error($"لا يمكن قراءة مفتاح من «{path[0]}».")
            };
        }

        private static void Require(string context, Kind actual, params Kind[] allowed)
        {
            if (actual is not (Kind.Unknown or Kind.Null) && !allowed.Contains(actual))
                throw ExpressionData.Error($"نوع غير صالح في {context}: {actual}، المتوقع {string.Join(" / ", allowed)}.");
        }

        private static Kind Unary(string op, Kind value)
        {
            var expected = op == "not" ? Kind.Boolean : Kind.Number;
            Require(op, value, expected);
            return expected;
        }

        private static void Comparable(string op, Kind left, Kind right)
        {
            if (left is Kind.List or Kind.Record || right is Kind.List or Kind.Record)
                throw ExpressionData.Error($"المقارنة {op} تتطلب قيمتين مفردتين.");
            if (left is Kind.Unknown or Kind.Null || right is Kind.Unknown or Kind.Null) return;
            if (left == Kind.Date || right == Kind.Date)
                Require(op, left == Kind.Date ? right : left, Kind.Date, Kind.Text);
            else Require(op, right, left);
        }

        private static Kind Binary(string op, Kind left, Kind right)
        {
            switch (op)
            {
                case "and" or "or" or "xor":
                    Require(op, left, Kind.Boolean); Require(op, right, Kind.Boolean); return Kind.Boolean;
                case "=" or "!=" or "<" or "<=" or ">" or ">=":
                    Comparable(op, left, right); return Kind.Boolean;
                case "&": return Kind.Text;
                case "+" or "-" when left == Kind.Date:
                    if (op == "-" && right is Kind.Date or Kind.Text) return Kind.Number;
                    Require(op, right, Kind.Number);
                    return right == Kind.Unknown && op == "-" ? Kind.Unknown : Kind.Date;
                case "-" when left == Kind.Unknown && right == Kind.Date: return Kind.Number;
                case "+" when left == Kind.Text && right is Kind.Text or Kind.Unknown: return Kind.Text;
                case "+" when right == Kind.Text && left == Kind.Unknown: return Kind.Text;
                default:
                    Require(op, left, Kind.Number); Require(op, right, Kind.Number);
                    return left == Kind.Unknown && op is "+" or "-" ? Kind.Unknown : Kind.Number;
            }
        }

        private Kind Function(CallNode call)
        {
            var name = call.Name;
            ExpressionFunctions.Validate(name, call.Args.Count);
            var args = call.Args.Select(Infer).ToArray();
            void At(int index, params Kind[] kinds)
            {
                if (index < args.Length) Require($"{name} ({index + 1})", args[index], kinds);
            }
            void All(params Kind[] kinds)
            {
                for (var i = 0; i < args.Length; i++) At(i, kinds);
            }
            void DateAt(int i)
            {
                At(i, Kind.Date, Kind.Text);
                if (i < args.Length && call.Args[i] is LiteralNode { Value: string s } && !Values.TryDate(s, out _))
                    throw ExpressionData.Error($"تاريخ غير صالح في {name}.");
            }
            switch (name)
            {
                case "IF": At(0, Kind.Boolean); return Merge(args.Skip(1));
                case "COALESCE": return Merge(args);
                case "SWITCH":
                    for (var i = 1; i < args.Length - 1; i += 2) Comparable(name, args[0], args[i]);
                    return Merge(args.Where((_, i) => i > 0 && (i % 2 == 0 || i == args.Length - 1)));
                case "AND" or "OR" or "NOT" or "XOR": All(Kind.Boolean); return Kind.Boolean;
                case "BOOLEAN" or "ISEMPTY" or "ISNOTEMPTY": return Kind.Boolean;
                case "IN" or "COMPARE" or "BETWEEN" or "OUTSIDE":
                    foreach (var arg in args.Skip(1)) Comparable(name, args[0], arg);
                    return name == "COMPARE" ? Kind.Number : Kind.Boolean;
                case "HASROLE" or "REGEXMATCH" or "CONTAINS" or "STARTSWITH" or "ENDSWITH" or "ISEMAIL" or "ISPHONE":
                    All(Kind.Text); return Kind.Boolean;
                case "LOOKUP": All(Kind.Text); return Kind.Unknown;
                case "USER" or "TIME" or "CONCAT": return Kind.Text;
                case "LEN" or "FIND": All(Kind.Text); return Kind.Number;
                case "UPPER" or "LOWER" or "TRIM" or "REPLACE": All(Kind.Text); return Kind.Text;
                case "LEFT" or "RIGHT" or "SUBSTR": At(0, Kind.Text); At(1, Kind.Number); At(2, Kind.Number); return Kind.Text;
                case "SPLIT": All(Kind.Text); return Kind.List;
                case "JOIN": At(0, Kind.List); At(1, Kind.Text); return Kind.Text;
                case "TEXT" or "FORMAT": At(1, Kind.Text); return Kind.Text;
                case "NUMBER": All(Kind.Text, Kind.Number, Kind.Boolean); return Kind.Number;
                case "TODAY" or "NOW": return Kind.Date;
                case "DATE": All(Kind.Number); return Kind.Date;
                case "TODATE": DateAt(0); return Kind.Date;
                case "YEAR" or "MONTH" or "DAY" or "WEEKDAY" or "WEEK": DateAt(0); return Kind.Number;
                case "ADDDAYS" or "ADDMONTHS" or "ADDYEARS" or "DUEDATE" or "DATEADD":
                    DateAt(0); At(1, Kind.Number); At(2, Kind.Text); return Kind.Date;
                case "ISEXPIRED" or "WORKDAYS" or "DATEDIFF" or "DURATION":
                    DateAt(0); DateAt(1); At(2, Kind.Text); return name == "ISEXPIRED" ? Kind.Boolean : Kind.Number;
                case "CONVERT": At(0, Kind.Number); At(1, Kind.Text); At(2, Kind.Text); return Kind.Number;
                case "ROUND": At(0, Kind.Number); At(1, Kind.Number); At(2, Kind.Text); return Kind.Number;
                case "WEIGHTEDAVG": All(Kind.List); return Kind.Number;
                case "COUNT": return Kind.Number;
                case "SUM" or "AVG" or "AVERAGE" or "TOTAL" or "MIN" or "MAX" or "MEDIAN" or "STDEV" or "STDDEV" or "VARIANCE" or "CUMSUM":
                    All(Kind.List, Kind.Number); return name == "CUMSUM" ? Kind.List : Kind.Number;
                default: // Remaining allow-listed arithmetic and finance functions have numeric signatures.
                    All(Kind.Number); return Kind.Number;
            }
        }

        private static Kind Merge(IEnumerable<Kind> branches)
        {
            var kinds = branches.Where(k => k != Kind.Null).Distinct().ToArray();
            return kinds.Length == 1 ? kinds[0] : Kind.Unknown;
        }
    }
}
