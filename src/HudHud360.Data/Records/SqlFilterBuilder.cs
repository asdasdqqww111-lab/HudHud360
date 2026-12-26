using System.Globalization;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Core.Validation;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using static HudHud360.Core.Common.Identifiers;

namespace HudHud360.Data.Records;

/// <summary>
/// Compiles a structured <see cref="ConditionNode"/> into a parameterized SQL WHERE fragment.
/// Field references are resolved strictly through the table definition; values are always bound parameters.
/// </summary>
public sealed class SqlFilterBuilder(TableDef table, string alias, DynamicParameters parameters, UserRef? user, string prefix = "f")
{
    private int _p;
    private string Param(object? value)
    {
        var name = $"@{prefix}{alias}{_p++}";
        parameters.Add(name, value);
        return name;
    }

    public string Build(ConditionNode? node)
    {
        if (node is null) return "1=1";
        var sql = node.Kind switch
        {
            ConditionKind.Group when node.Children.Count == 0 => "1=1",
            ConditionKind.Group => "(" + string.Join(node.Logic == LogicOp.And ? " AND " : " OR ", node.Children.Select(Build)) + ")",
            ConditionKind.Expression => ConstantExpression(node.Expression),
            _ => Comparison(node)
        };
        return node.Negate ? $"NOT ({sql})" : sql;
    }

    private static string ConstantExpression(string? expr)
    {
        if (string.IsNullOrWhiteSpace(expr)) return "1=1";
        var ast = ExpressionParser.Parse(expr);
        if (ExpressionEvaluator.Variables(ast).Count > 0)
            throw new HudHudException(ErrorCategory.Validation, "لا يمكن استخدام معادلة تشير إلى حقول في تصفية قاعدة البيانات؛ استخدم شروط المقارنة المرئية.");
        return Values.Truthy(ExpressionEvaluator.Evaluate(ast, new DictionaryScope())) ? "1=1" : "1=0";
    }

    /// <summary>Resolves a field reference (id, name, or system column) to a quoted column expression.</summary>
    public (string Sql, FieldDef? Field) Column(string reference)
    {
        var sys = SystemColumns.All.FirstOrDefault(s => string.Equals(s, reference, StringComparison.OrdinalIgnoreCase));
        if (sys is not null) return ($"{alias}.{Q(sys)}", null);
        var f = table.Field(reference) ?? throw new HudHudException(ErrorCategory.Validation, $"الحقل «{reference}» غير موجود في الجدول «{table}».");
        if (!FieldTypeInfo.HasColumn(f.Type)) throw new HudHudException(ErrorCategory.Validation, $"لا يمكن التصفية بالحقل «{f}» لأنه معادلة غير مخزنة.");
        return ($"{alias}.{Q(f.Name)}", f);
    }

    private object? Operand(ConditionNode n, FieldDef? f, string? raw, bool forLike = false)
    {
        object? v = n.RightKind switch
        {
            OperandKind.CurrentUser => f is null ? user?.Id : user?.UserName,
            OperandKind.Today => DateTime.Today,
            OperandKind.Now => DateTime.Now,
            OperandKind.Expression => string.IsNullOrWhiteSpace(raw) ? null : ExpressionEvaluator.Evaluate(raw, new DictionaryScope(userName: user?.UserName)),
            _ => raw
        };
        if (forLike || f is null || v is null) return v is DateTime d ? d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : v;
        if (f.Type is FieldType.MultiChoice or FieldType.Calculated) return Values.Text(v);
        if (f.Type == FieldType.Date && v is DateTime dd) return dd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var norm = FieldValues.Normalize(f, v, out var err);
        return err is null ? norm : v;
    }

    private string Comparison(ConditionNode n)
    {
        if (string.IsNullOrWhiteSpace(n.Field)) throw new HudHudException(ErrorCategory.Validation, "شرط تصفية بدون حقل.");
        var (col, f) = Column(n.Field);
        // secret values are stored encrypted with a random nonce: comparing them in SQL would silently match nothing
        // (or leak information through the ciphertext), so only emptiness checks are allowed
        if (f?.Type == FieldType.Secret && n.Operator is not (CompareOp.IsEmpty or CompareOp.IsNotEmpty))
            throw new HudHudException(ErrorCategory.Validation, $"لا يمكن التصفية حسب قيمة الحقل السري «{f.DisplayName}»؛ المسموح فقط: فارغ / غير فارغ.");
        if (n.RightKind == OperandKind.Field && n.Operator is not (CompareOp.IsEmpty or CompareOp.IsNotEmpty))
        {
            var (other, _) = Column(n.Value ?? throw new HudHudException(ErrorCategory.Validation, "حقل المقارنة مفقود."));
            return n.Operator switch
            {
                CompareOp.Equals => $"{col} = {other}", CompareOp.NotEquals => $"{col} IS NOT {other}",
                CompareOp.GreaterThan => $"{col} > {other}", CompareOp.GreaterOrEqual => $"{col} >= {other}",
                CompareOp.LessThan => $"{col} < {other}", CompareOp.LessOrEqual => $"{col} <= {other}",
                CompareOp.Contains => $"instr({col}, {other}) > 0", CompareOp.NotContains => $"instr({col}, {other}) = 0",
                CompareOp.StartsWith => $"substr({col}, 1, length({other})) = {other}",
                CompareOp.EndsWith => $"substr({col}, -length({other})) = {other}",
                _ => throw new HudHudException(ErrorCategory.Validation, "عامل غير مدعوم في مقارنة حقل بحقل.")
            };
        }
        string Like(string pattern) => $"{col} LIKE {Param(pattern)} ESCAPE '\\'";
        var text = Values.Text(Operand(n, f, n.Value, forLike: true));
        var escaped = text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        switch (n.Operator)
        {
            case CompareOp.IsEmpty: return $"({col} IS NULL OR {col} = '' OR {col} = '[]')";
            case CompareOp.IsNotEmpty: return $"({col} IS NOT NULL AND {col} <> '' AND {col} <> '[]')";
            case CompareOp.Contains when f?.Type == FieldType.MultiChoice: return Like($"%\"{escaped}\"%");
            case CompareOp.Contains: return Like($"%{escaped}%");
            case CompareOp.NotContains: return $"({col} IS NULL OR NOT ({Like($"%{escaped}%")}))";
            case CompareOp.StartsWith: return Like($"{escaped}%");
            case CompareOp.EndsWith: return Like($"%{escaped}");
            case CompareOp.Between:
                return $"{col} BETWEEN {Param(Operand(n, f, n.Value))} AND {Param(Operand(n, f, n.Value2))}";
            case CompareOp.In:
                var items = (n.Value ?? "").Split([',', '،', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (items.Length == 0) return "1=0";
                return $"{col} IN ({string.Join(", ", items.Select(i => Param(Operand(n, f, i))))})";
        }
        var value = Operand(n, f, n.Value);
        if (value is null)
            return n.Operator switch { CompareOp.Equals => $"({col} IS NULL OR {col} = '')", CompareOp.NotEquals => $"({col} IS NOT NULL AND {col} <> '')", _ => "1=0" };
        if (f?.Type == FieldType.MultiChoice && n.Operator is CompareOp.Equals or CompareOp.NotEquals)
        {
            var like = Like($"%\"{Values.Text(value).Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}\"%");
            return n.Operator == CompareOp.Equals ? like : $"({col} IS NULL OR NOT ({like}))";
        }
        var p = Param(value);
        var textual = f is not null && FieldTypeInfo.IsTextual(f.Type);
        var collate = textual ? " COLLATE NOCASE" : "";
        return n.Operator switch
        {
            CompareOp.Equals => $"{col} = {p}{collate}",
            CompareOp.NotEquals => $"({col} IS NULL OR {col} <> {p}{collate})",
            CompareOp.GreaterThan => $"{col} > {p}",
            CompareOp.GreaterOrEqual => $"{col} >= {p}",
            CompareOp.LessThan => $"{col} < {p}",
            CompareOp.LessOrEqual => $"{col} <= {p}",
            _ => throw new HudHudException(ErrorCategory.Validation, "عامل غير مدعوم.")
        };
    }
}
