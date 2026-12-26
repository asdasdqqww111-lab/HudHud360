using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Operations;
using HudHud360.Security;
using static HudHud360.Core.Common.Identifiers;

namespace HudHud360.Engines.Records;

public sealed record QueryResult(List<string> Columns, List<string> Captions, List<object?[]> Rows, string Sql, bool Truncated);

/// <summary>
/// Compiles a visual <see cref="QueryDef"/> (joins through Relation fields, columns, aggregates, per-table filters, sort) into
/// parameterized SQL. Every referenced identifier is resolved through the design; values are always bound parameters.
/// Security (service layer): View permission on every table, record-level security filter of every table (in the ON clause
/// for LEFT joins so hidden rows become NULL instead of leaking), hidden and secret fields cannot be selected, filtered or sorted,
/// and the "query:run" action permission.
/// </summary>
public sealed partial class QueryService(System.SystemContext ctx, System.AuditService audit, ComplexOperationsEngine operations, RecordService records)
{
    public const int MaxRows = 100_000;
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,15}$")] private static partial Regex AliasRx();

    private sealed record Src(string Alias, TableDef Table);

    public void DemandOutput(UserSession s, QueryDef q, bool export)
    {
        s.DemandAction(UserSession.ActionKeys.QueryRun,"تشغيل الاستعلامات");
        foreach (var id in q.Joins.Select(j=>j.TableId).Prepend(q.TableId).Distinct())
        {
            var table = ctx.Design.Table(id) ?? throw new HudHudException(ErrorCategory.NotFound,"مصدر الاستعلام غير موجود.");
            Demand(s,table);
            s.Demand(table.Id,export ? TablePermission.Export : TablePermission.Print,table.ToString());
        }
    }

    public QueryResult Run(UserSession s, QueryDef q) => RunPage(s,q,0,MaxRows);

    public QueryResult RunPage(UserSession s, QueryDef q, int offset, int size) =>
        ctx.Invoke("queries",s,()=>RunPageCore(s,q,offset,size));
    private QueryResult RunPageCore(UserSession s, QueryDef q, int offset, int size)
    {
        if (offset < 0 || offset >= MaxRows || size < 1) throw new HudHudException(ErrorCategory.Validation,"حدود الصفحة غير صالحة.");
        s.DemandAction(UserSession.ActionKeys.QueryRun, "تشغيل الاستعلامات");
        var design = ctx.Design;
        var p = new DynamicParameters();
        var user = new UserRef(s.User.Id, s.UserName);
        var baseT = design.Table(q.TableId) ?? throw new HudHudException(ErrorCategory.NotFound, "الجدول الأساسي للاستعلام غير موجود.");
        var srcs = new Dictionary<string, Src>(StringComparer.Ordinal) { ["t"] = new("t", Demand(s, baseT)) };
        var from = $"{Q(baseT.Name)} t";
        var where = new List<string>();
        if (!q.IncludeArchived) where.Add("t.\"_archived\" = 0");
        where.Add("t.\"_draft\" = 0");
        if (Sec(s, srcs["t"], p, user) is { } baseSec) where.Add(baseSec);

        foreach (var j in q.Joins)
        {
            if (!AliasRx().IsMatch(j.Alias) || srcs.ContainsKey(j.Alias)) throw new HudHudException(ErrorCategory.Validation, $"الاسم المستعار «{j.Alias}» غير صالح أو مكرر.");
            if (!srcs.TryGetValue(j.FromAlias, out var left)) throw new HudHudException(ErrorCategory.Validation, $"الجدول «{j.FromAlias}» غير معرّف قبل الربط.");
            var right = new Src(j.Alias, Demand(s, design.Table(j.TableId) ?? throw new HudHudException(ErrorCategory.NotFound, "جدول الربط غير موجود.")));
            string on;
            if (left.Table.Field(j.RelationFieldId) is { Type: FieldType.Relation } fwd && fwd.Settings.RelationTableId == right.Table.Id)
            {
                RequireVisible(s, left.Table, fwd);
                on = $"{right.Alias}.\"id\" = {left.Alias}.{Q(fwd.Name)}";
            }
            else if (right.Table.Field(j.RelationFieldId) is { Type: FieldType.Relation } rev && rev.Settings.RelationTableId == left.Table.Id)
            {
                RequireVisible(s, right.Table, rev);
                on = $"{right.Alias}.{Q(rev.Name)} = {left.Alias}.\"id\"";
            }
            else throw new HudHudException(ErrorCategory.Validation, $"لا يوجد حقل علاقة يربط «{left.Table}» بـ«{right.Table}».");
            var extra = new List<string>();
            if (!q.IncludeArchived) extra.Add($"{right.Alias}.\"_archived\" = 0");
            extra.Add($"{right.Alias}.\"_draft\" = 0");
            if (Sec(s, right, p, user) is { } sec) extra.Add(sec);
            on += " AND " + string.Join(" AND ", extra);
            from += $" {(j.Kind == JoinKind.Inner ? "INNER" : "LEFT")} JOIN {Q(right.Table.Name)} {right.Alias} ON {on}";
            srcs[j.Alias] = right;
        }

        foreach (var (alias, cond) in q.Filters)
        {
            var src = Resolve(srcs, alias);
            CheckConditionFields(s, src.Table, cond);
            where.Add(new SqlFilterBuilder(src.Table, src.Alias, p, user, "q" + alias).Build(cond));
        }

        var calculated = q.Columns.Count(c => c.Operation != null);
        if (q.Columns.Count == calculated) throw new HudHudException(ErrorCategory.Validation, "اختر عمود بيانات واحداً على الأقل.");
        if (calculated > 8) throw new HudHudException(ErrorCategory.Validation, "الحد الأقصى ثمانية أعمدة عمليات.");
        var select = new List<string>(); var names = new List<string>(); var captions = new List<string>(); var groups = new List<string>();
        var aggregating = q.Columns.Any(c => c.Operation == null && c.Aggregate != QueryAggregate.None);
        var i = 0;
        // field reference → output column alias (cN), used to resolve HAVING conditions
        var havingAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in q.Columns)
        {
            if (c.Operation != null)
            {
                if (c.Aggregate != QueryAggregate.None) throw new HudHudException(ErrorCategory.Validation, "عمود العملية يُحسب بعد التجميع.");
                names.Add($"op{names.Count}");
                captions.Add(c.Caption ?? c.Operation.Output);
                continue;
            }
            var src = Resolve(srcs, c.Alias);
            var (col, field) = Column(s, src, c.Field);
            var expr = c.Aggregate switch
            {
                QueryAggregate.None => col,
                QueryAggregate.Count => $"COUNT({col})",
                QueryAggregate.CountDistinct => $"COUNT(DISTINCT {col})",
                QueryAggregate.Sum => $"SUM({col})",
                QueryAggregate.Avg => $"AVG({col})",
                QueryAggregate.Min => $"MIN({col})",
                QueryAggregate.Max => $"MAX({col})",
                _ => throw new HudHudException(ErrorCategory.Validation, "تجميع غير مدعوم.")
            };
            if (c.Aggregate is QueryAggregate.Sum or QueryAggregate.Avg && field is not null && !IsNumeric(field.Type))
                throw new HudHudException(ErrorCategory.Validation, $"لا يمكن جمع/حساب متوسط الحقل «{field}» لأنه ليس رقمياً.");
            var alias = $"c{i}";
            if (aggregating && c.Aggregate == QueryAggregate.None) groups.Add(col);
            select.Add($"{expr} AS {alias}");
            if (!havingAliases.TryAdd(c.Field,expr)) havingAliases[c.Field]="";
            names.Add($"{c.Alias}.{field?.Name ?? c.Field}");
            captions.Add(c.Caption ?? (field is null ? c.Field : $"{src.Table.DisplayName} - {field.DisplayName}"));
            i++;
        }

        var order = q.Sort.Select(o => { var (col, _) = Column(s, Resolve(srcs, o.Alias), o.Field); return col + (o.Descending ? " DESC" : " ASC"); }).ToList();
        var maximum = Math.Clamp(q.Limit <= 0 ? 1000 : q.Limit, 1, MaxRows);
        if (offset >= maximum) throw new HudHudException(ErrorCategory.Validation,"تجاوزت الصفحة الحد المحدد للاستعلام.");
        var limit = Math.Min(size,maximum-offset);
        if (q.Having != null && !aggregating) throw new HudHudException(ErrorCategory.Validation,"يتطلب HAVING عموداً تجميعياً.");
        if (size < maximum || offset > 0)
        {
            if (aggregating) order.AddRange(groups);
            else if (q.Distinct) order.AddRange(select.Select((_,idx)=>$"c{idx}"));
            else order.AddRange(srcs.Keys.Select(a=>$"{a}.\"id\""));
        }
        // Resolve only selected output fields (after joins, scopes, grouping, DISTINCT and HAVING).
        // An unqualified input maps to the base table; ambiguous aggregates must not pick a random column.
        var sources = names.Where(n => n.Contains('.')).ToArray();
        string? ResolveOutput(string key)
        {
            var name = key.Contains('.') ? key : "t." + key;
            var matches = sources.Where(n => string.Equals(name, n, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count > 1) throw new HudHudException(ErrorCategory.Validation, $"عمود العملية «{name}» مكرر.");
            return matches.FirstOrDefault();
        }
        if (q.FilterOperation != null)
            foreach (var src in srcs.Values) s.Demand(src.Table.Id, TablePermission.Filter, src.Table.ToString());
        var predicate = q.FilterOperation == null ? null : operations.BindProjection(s, q.FilterOperation, ResolveOutput);
        var projections = q.Columns.Select(c => c.Operation == null ? null : operations.BindProjection(s, c.Operation, ResolveOutput)).ToArray();
        // A predicate runs BEFORE the requested limit. Read one sentinel row, never silently
        // omit candidates when the operation's scan budget is exhausted.
        int scan = predicate?.MaxRows ?? Math.Min(limit, projections.OfType<ComplexOperationsEngine.Projection>().Select(x => x.MaxRows).DefaultIfEmpty(limit).Min());
        var having = q.Having is { } hv ? " HAVING " + BuildHaving(hv, havingAliases, p) : "";
        var sql = $"SELECT {(q.Distinct ? "DISTINCT " : "")}{string.Join(", ", select)} FROM {from}" +
                  (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") +
                  (groups.Count > 0 ? " GROUP BY " + string.Join(", ", groups) : "") +
                  having +
                  (order.Count > 0 ? " ORDER BY " + string.Join(", ", order) : "") +
                  $" LIMIT {(scan + 1).ToString(CultureInfo.InvariantCulture)}" + (offset>0 && predicate==null ? " OFFSET @pageStart" : "");
        if(offset>0 && predicate==null) p.Add("@pageStart",offset);

        List<object?[]> rows;
        using (var conn = ctx.Repository.Db.Open())
            rows = conn.Query(sql, p).Select(r => ((IDictionary<string, object>)r).Values.Select(v => v is DBNull ? null : (object?)v).ToArray()).ToList();
        var truncated = false;
        if (predicate != null || calculated > 0)
        {
            var candidates = rows;
            rows = [];
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            int skip = predicate == null ? 0 : offset;
            foreach (var row in candidates)
            {
                for (int k = 0; k < sources.Length; k++) values[sources[k]] = row[k];
                if (predicate != null)
                {
                    if (predicate.Evaluate(values) is not bool keep) throw new HudHudException(ErrorCategory.Validation, "يجب أن يعيد مرشح العملية قيمة منطقية.");
                    if (!keep) continue;
                }
                if (skip>0) { skip--; continue; }
                if (rows.Count == limit) { truncated = true; break; }
                var projected = new object?[names.Count];
                int source = 0;
                for (int k = 0; k < projections.Length; k++)
                    projected[k] = projections[k] is { } projection ? projection.Evaluate(values) : row[source++];
                rows.Add(projected);
            }
        }
        else if (rows.Count > limit) { truncated = true; rows.RemoveAt(rows.Count - 1); }
        audit.Write(s, "تشغيل استعلام", baseT.Id, baseT.Name, newValues: new { q.Name, tables = srcs.Values.Select(x => x.Table.Name).ToArray(), rows = rows.Count }, source: "منشئ الاستعلامات");
        return new QueryResult(names, captions, rows, sql, truncated);
    }

    private static bool IsNumeric(FieldType t) => FieldTypeInfo.IsNumeric(t) || t == FieldType.AutoNumber;

    private static TableDef Demand(UserSession s, TableDef t) { s.Demand(t.Id, TablePermission.View, t.ToString()); return t; }

    private string? Sec(UserSession s, Src src, DynamicParameters p, UserRef user)
    {
        var f = records.SecurityFilter(s, src.Table);
        return f is null ? null : new SqlFilterBuilder(src.Table, src.Alias, p, user, "s" + src.Alias).Build(f);
    }

    private static Src Resolve(Dictionary<string, Src> srcs, string alias) =>
        srcs.TryGetValue(alias, out var s) ? s : throw new HudHudException(ErrorCategory.Validation, $"الاسم المستعار «{alias}» غير معرّف في الاستعلام.");

    private static void RequireVisible(UserSession s, TableDef t, FieldDef f)
    {
        if (s.FieldAccessFor(t.Id, f.Id) == FieldAccess.Hidden) throw s.Deny($"ليست لديك صلاحية على الحقل «{f}».");
        if (f.Type is FieldType.Secret or FieldType.Signature)
            throw new HudHudException(ErrorCategory.Validation, $"لا يمكن استخدام الحقل «{f}» في الاستعلامات.");
    }

    private static (string Sql, FieldDef? Field) Column(UserSession s, Src src, string reference)
    {
        var sys = SystemColumns.All.FirstOrDefault(c => string.Equals(c, reference, StringComparison.OrdinalIgnoreCase));
        if (sys is not null) return ($"{src.Alias}.{Q(sys)}", null);
        var f = src.Table.Field(reference) ?? throw new HudHudException(ErrorCategory.Validation, $"الحقل «{reference}» غير موجود في «{src.Table}».");
        if (!FieldTypeInfo.HasColumn(f.Type)) throw new HudHudException(ErrorCategory.Validation, $"الحقل «{f}» معادلة غير مخزنة.");
        RequireVisible(s, src.Table, f);
        return ($"{src.Alias}.{Q(f.Name)}", f);
    }

    private static void CheckConditionFields(UserSession s, TableDef t, ConditionNode n)
    {
        if (n.Kind == ConditionKind.Group) { foreach (var c in n.Children) CheckConditionFields(s, t, c); return; }
        if (n.Field is { Length: > 0 } fr && t.Field(fr) is { } f) RequireVisible(s, t, f);
        if (n.RightKind == OperandKind.Field && n.Value is { } value && t.Field(value) is { } other) RequireVisible(s, t, other);
    }

    /// <summary>Compiles a HAVING condition against the query's output column aliases (c0, c1, …).
    /// Field references resolve to the matching output column; values are always bound parameters.</summary>
    private static string BuildHaving(ConditionNode node, Dictionary<string, string> aliases, DynamicParameters p)
    {
        var sql = node.Kind switch
        {
            ConditionKind.Group when node.Children.Count == 0 => "1=1",
            ConditionKind.Group => "(" + string.Join(node.Logic == LogicOp.And ? " AND " : " OR ", node.Children.Select(c => BuildHaving(c, aliases, p))) + ")",
            ConditionKind.Expression => Values.Truthy(ExpressionEvaluator.Evaluate(ExpressionParser.Parse(node.Expression ?? ""), new DictionaryScope())) ? "1=1" : "1=0",
            _ => HavingCompare(node, aliases, p)
        };
        return node.Negate ? $"NOT ({sql})" : sql;
    }

    private static string HavingCompare(ConditionNode n, Dictionary<string, string> aliases, DynamicParameters p)
    {
        if (string.IsNullOrWhiteSpace(n.Field)) throw new HudHudException(ErrorCategory.Validation, "شرط HAVING بدون حقل.");
        if (!aliases.TryGetValue(n.Field, out var alias))
            throw new HudHudException(ErrorCategory.Validation, $"الحقل «{n.Field}» غير موجود في أعمدة الناتج للاستعلام (استخدم اسم العمود المخرجة).");
        if (string.IsNullOrEmpty(alias)) throw new HudHudException(ErrorCategory.Validation,"تكرر الحقل في أعمدة الناتج. اختر عموداً غير ملتبس لشرط HAVING.");
        object? val(int idx) => n.RightKind switch
        {
            OperandKind.Today => DateTime.Today,
            OperandKind.Now => DateTime.Now,
            OperandKind.Expression => Values.IsEmpty(n.Value) ? null : ExpressionEvaluator.Evaluate(n.Value!, new DictionaryScope()),
            _ => n.Value
        };
        // normalize numeric-looking strings to double so numeric aggregates compare correctly
        // (SQLite compares by storage class; a decimal bound as text would never compare > a number)
        var prefix = "@having" + p.ParameterNames.Count().ToString(CultureInfo.InvariantCulture) + "_";
        var raw = val(0);
        var v = raw is string s && Values.TryNumber(s, out var num) ? (double)num : raw;
        switch (n.Operator)
        {
            case CompareOp.IsEmpty: return $"({alias} IS NULL OR {alias} = '' OR {alias} = 0)";
            case CompareOp.IsNotEmpty: return $"({alias} IS NOT NULL AND {alias} <> '' AND {alias} <> 0)";
            case CompareOp.Between:
                object? b1 = val(0); object? b2 = n.Value2;
                if (b1 is string s1 && Values.TryNumber(s1, out var n1)) b1 = (double)n1;
                if (b2 is string s2 && Values.TryNumber(s2, out var n2)) b2 = (double)n2;
                p.Add(prefix+"min", b1); p.Add(prefix+"max", b2);
                return $"{alias} BETWEEN {prefix}min AND {prefix}max";
            case CompareOp.In:
                var items = (n.Value ?? "").Split([',', '،', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (items.Length == 0) return "1=0";
                var names = items.Select((x, idx) => { var nm = $"{prefix}in{idx}"; object? iv = x; if (iv is string si && Values.TryNumber(si, out var ni)) iv = (double)ni; p.Add(nm, iv); return nm; });
                return $"{alias} IN ({string.Join(", ", names)})";
        }
        if (v is null)
            return n.Operator switch { CompareOp.Equals => $"({alias} IS NULL OR {alias} = 0)", CompareOp.NotEquals => $"({alias} IS NOT NULL AND {alias} <> 0)", _ => "1=0" };
        p.Add(prefix, v);
        return n.Operator switch
        {
            CompareOp.Equals => $"{alias} = {prefix}",
            CompareOp.NotEquals => $"{alias} <> {prefix}",
            CompareOp.GreaterThan => $"{alias} > {prefix}",
            CompareOp.GreaterOrEqual => $"{alias} >= {prefix}",
            CompareOp.LessThan => $"{alias} < {prefix}",
            CompareOp.LessOrEqual => $"{alias} <= {prefix}",
            _ => throw new HudHudException(ErrorCategory.Validation, "عامل HAVING غير مدعوم.")
        };
    }
}
