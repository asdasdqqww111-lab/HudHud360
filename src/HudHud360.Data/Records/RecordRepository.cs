using System.Globalization;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using Microsoft.Data.Sqlite;
using static HudHud360.Core.Common.Identifiers;

namespace HudHud360.Data.Records;

/// <summary>
/// Low-level dynamic CRUD on real SQLite tables using Dapper with bound parameters only.
/// No authorization here – callers (RecordService) enforce permissions in the service layer.
/// </summary>
public sealed class RecordRepository(SqliteDb db, Func<SystemDesign> design)
{
    public const string DisplaySuffix = "__display";
    public SqliteDb Db => db;

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static Dictionary<string, object?> ToDict(object row) =>
        new(((IDictionary<string, object>)row).Select(kv => new KeyValuePair<string, object?>(kv.Key, kv.Value is DBNull ? null : kv.Value)), StringComparer.OrdinalIgnoreCase);

    private (string Select, string From, List<(FieldDef Field, string Alias, TableDef Target, FieldDef TargetDisplay)> Lookups) BuildSelect(TableDef t, bool lookups)
    {
        var cols = new List<string>(SystemColumns.All.Select(c => $"t.{Q(c)}"));
        cols.AddRange(t.Fields.Where(f => FieldTypeInfo.HasColumn(f.Type)).Select(f => $"t.{Q(f.Name)}"));
        var from = $"{Q(t.Name)} t";
        var list = new List<(FieldDef, string, TableDef, FieldDef)>();
        if (lookups)
        {
            var i = 0;
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Relation))
            {
                var target = design().Table(f.Settings.RelationTableId);
                var disp = target is null ? null : (f.Settings.RelationDisplayFieldId is { } did ? target.Field(did) : null) ?? target.DisplayField;
                if (target is null || disp is null || !FieldTypeInfo.HasColumn(disp.Type)) continue;
                var alias = $"j{i++}";
                from += $" LEFT JOIN {Q(target.Name)} {alias} ON {alias}.\"id\" = t.{Q(f.Name)}";
                cols.Add($"{alias}.{Q(disp.Name)} AS {Q(f.Name + DisplaySuffix)}");
                list.Add((f, alias, target, disp));
            }
        }
        return (string.Join(", ", cols), from, list);
    }

    private string Where(RecordQuery q, DynamicParameters p, UserRef? user, List<(FieldDef Field, string Alias, TableDef Target, FieldDef TargetDisplay)> lookups)
    {
        var parts = new List<string>();
        if (q.OnlyArchived) parts.Add("t.\"_archived\" = 1");
        else if (!q.IncludeArchived) parts.Add("t.\"_archived\" = 0");
        if (!q.IncludeDrafts) parts.Add("t.\"_draft\" = 0");
        var fb = new SqlFilterBuilder(q.Table, "t", p, user);
        if (q.Filter is not null) parts.Add(fb.Build(q.Filter));
        if (q.SecurityFilter is not null) parts.Add(new SqlFilterBuilder(q.Table, "t", p, user, "sec").Build(q.SecurityFilter));
        if (q.Ids is { Count: > 0 }) parts.Add($"t.\"id\" IN ({string.Join(",", q.Ids.Select(x => x.ToString(CultureInfo.InvariantCulture)))})");
        if (!string.IsNullOrWhiteSpace(q.SearchText))
        {
            var term = "%" + q.SearchText.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            p.Add("@search", term);
            var fields = q.Table.Fields.Where(f => !f.Settings.ExcludeSearch && FieldTypeInfo.HasColumn(f.Type) && f.Type != FieldType.Secret && f.Type != FieldType.Signature
                                                   && (q.SearchFieldIds is null || q.SearchFieldIds.Contains(f.Id)));
            var ors = fields.Select(f => $"CAST(t.{Q(f.Name)} AS TEXT) LIKE @search ESCAPE '\\'").ToList();
            ors.AddRange(lookups.Where(l => !l.Field.Settings.ExcludeSearch && !l.TargetDisplay.Settings.ExcludeSearch && (q.SearchFieldIds is null || q.SearchFieldIds.Contains(l.Field.Id))).Select(l => $"CAST({l.Alias}.{Q(l.TargetDisplay.Name)} AS TEXT) LIKE @search ESCAPE '\\'"));
            if (long.TryParse(q.SearchText.Trim(), out var idv)) { p.Add("@searchId", idv); ors.Add("t.\"id\" = @searchId"); }
            parts.Add(ors.Count == 0 ? "1=0" : "(" + string.Join(" OR ", ors) + ")");
        }
        return parts.Count == 0 ? "" : " WHERE " + string.Join(" AND ", parts);
    }

    private static string OrderBy(RecordQuery q)
    {
        if (q.Sort.Count == 0) return " ORDER BY t.\"id\" DESC";
        var parts = q.Sort.Select(s =>
        {
            var sys = SystemColumns.All.FirstOrDefault(c => string.Equals(c, s.Path, StringComparison.OrdinalIgnoreCase));
            var col = sys ?? q.Table.Field(s.Path)?.Name ?? throw new HudHudException(ErrorCategory.Validation, $"حقل الفرز «{s.Path}» غير موجود.");
            return $"t.{Q(col)}{(s.Descending ? " DESC" : " ASC")}";
        });
        return " ORDER BY " + string.Join(", ", parts) + ", t.\"id\" DESC";
    }

    public PagedResult Query(RecordQuery q, UserRef? user)
    {
        var (select, from, lookups) = BuildSelect(q.Table, q.IncludeLookups || !string.IsNullOrWhiteSpace(q.SearchText));
        var p = new DynamicParameters();
        var where = Where(q, p, user, lookups);
        using var c = db.Open();
        var total = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {from}{where}", p);
        var sql = $"SELECT {select} FROM {from}{where}{OrderBy(q)}";
        if (q.Limit is { } lim) sql += $" LIMIT {Math.Clamp(lim, 1, 1_000_000)} OFFSET {Math.Max(0, q.Offset)}";
        var rows = c.Query(sql, p).Select(ToDict).ToList();
        return new PagedResult { Rows = rows, Total = total };
    }

    public Dictionary<string, object?>? Get(TableDef t, long id)
    {
        var (select, from, _) = BuildSelect(t, true);
        using var c = db.Open();
        var row = c.QueryFirstOrDefault($"SELECT {select} FROM {from} WHERE t.\"id\" = @id", new { id });
        return row is null ? null : ToDict(row);
    }

    /// <summary>Reads a record using a caller-provided connection, so the read sees uncommitted writes of the current transaction.</summary>
    public Dictionary<string, object?>? Get(TableDef t, long id, SqliteConnection c)
    {
        var (select, from, _) = BuildSelect(t, true);
        var row = c.QueryFirstOrDefault($"SELECT {select} FROM {from} WHERE t.\"id\" = @id", new { id });
        return row is null ? null : ToDict(row);
    }

    public long Insert(TableDef t, IReadOnlyDictionary<string, object?> values, UserRef? user, SqliteConnection? conn = null, SqliteTransaction? tx = null)
    {
        var cols = new List<string>(); var p = new DynamicParameters(); var i = 0;
        foreach (var f in t.Fields.Where(f => FieldTypeInfo.HasColumn(f.Type)))
        {
            if (!values.TryGetValue(f.Name, out var v)) continue;
            cols.Add(Q(f.Name)); p.Add($"@p{i++}", v);
        }
        cols.AddRange([Q(SystemColumns.CreatedAt), Q(SystemColumns.CreatedBy), Q(SystemColumns.Draft), Q(SystemColumns.Version)]);
        p.Add($"@p{i++}", Now()); p.Add($"@p{i++}", user?.Id);
        p.Add($"@p{i++}", values.TryGetValue(SystemColumns.Draft, out var dr) && Core.Expressions.Values.Truthy(dr) ? 1 : 0);
        p.Add($"@p{i++}", 1);
        var sql = $"INSERT INTO {Q(t.Name)} ({string.Join(", ", cols)}) VALUES ({string.Join(", ", Enumerable.Range(0, i).Select(x => $"@p{x}"))}); SELECT last_insert_rowid();";
        return Exec(conn, tx, c => c.ExecuteScalar<long>(sql, p, tx));
    }

    public int Update(TableDef t, long id, IReadOnlyDictionary<string, object?> values, UserRef? user, SqliteConnection? conn = null, SqliteTransaction? tx = null, long? expectedVersion = null)
    {
        var sets = new List<string>(); var p = new DynamicParameters(); var i = 0;
        foreach (var f in t.Fields.Where(f => FieldTypeInfo.HasColumn(f.Type)))
        {
            if (!values.TryGetValue(f.Name, out var v)) continue;
            sets.Add($"{Q(f.Name)} = @p{i}"); p.Add($"@p{i++}", v);
        }
        if (values.TryGetValue(SystemColumns.Archived, out var arch)) { sets.Add($"\"_archived\" = @p{i}"); p.Add($"@p{i++}", Core.Expressions.Values.Truthy(arch) ? 1 : 0); }
        if (values.TryGetValue(SystemColumns.Draft, out var dr)) { sets.Add($"\"_draft\" = @p{i}"); p.Add($"@p{i++}", Core.Expressions.Values.Truthy(dr) ? 1 : 0); }
        sets.Add($"\"_updated_at\" = @p{i}"); p.Add($"@p{i++}", Now());
        sets.Add($"\"_updated_by\" = @p{i}"); p.Add($"@p{i++}", user?.Id);
        sets.Add($"\"_version\" = \"_version\" + 1");
        var where = "\"id\" = @id";
        if (expectedVersion is not null) { p.Add("@ver", expectedVersion.Value); where += $" AND \"_version\" = @ver"; }
        p.Add("@id", id);
        return Exec(conn, tx, c => c.Execute($"UPDATE {Q(t.Name)} SET {string.Join(", ", sets)} WHERE {where}", p, tx));
    }

    public int Delete(TableDef t, long id, SqliteConnection? conn = null, SqliteTransaction? tx = null) =>
        Exec(conn, tx, c => c.Execute($"DELETE FROM {Q(t.Name)} WHERE \"id\" = @id", new { id }, tx));

    public bool ExistsWithValue(TableDef t, FieldDef f, object? value, long? exceptId)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(t.Name)} WHERE {Q(f.Name)} = @v AND (@x IS NULL OR \"id\" <> @x)", new { v = value, x = exceptId }) > 0;
    }

    public long Count(TableDef t, ConditionNode? filter, ConditionNode? security, UserRef? user, bool includeArchived = false)
    {
        var p = new DynamicParameters();
        var where = Where(new RecordQuery { Table = t, Filter = filter, SecurityFilter = security, IncludeArchived = includeArchived }, p, user, []);
        using var c = db.Open();
        return c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(t.Name)} t{where}", p);
    }

    /// <summary>Counts child rows referencing a record (for delete impact analysis).</summary>
    public List<(TableDef Table, FieldDef Field, long Count)> References(long id, TableDef parent)
    {
        var result = new List<(TableDef, FieldDef, long)>();
        using var c = db.Open();
        foreach (var t in design().Tables)
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Relation && f.Settings.RelationTableId == parent.Id))
            {
                var n = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(t.Name)} WHERE {Q(f.Name)} = @id", new { id });
                if (n > 0) result.Add((t, f, n));
            }
        return result;
    }

    /// <summary>Next value of a named sequence (AutoNumber fields), atomic.</summary>
    public long NextSequence(string name, SqliteConnection? conn = null, SqliteTransaction? tx = null) =>
        Exec(conn, tx, c =>
        {
            c.Execute("INSERT INTO _hh_sequences(name, value) VALUES (@n, 0) ON CONFLICT(name) DO NOTHING", new { n = name }, tx);
            c.Execute("UPDATE _hh_sequences SET value = value + 1 WHERE name = @n", new { n = name }, tx);
            return c.ExecuteScalar<long>("SELECT value FROM _hh_sequences WHERE name = @n", new { n = name }, tx);
        });

    /// <summary>
    /// Aggregates a table, optionally grouped by a field (or date bucket of a field). Used by dashboards/KPIs.
    /// </summary>
    public List<GroupValue> Aggregate(TableDef t, AggregateKind agg, string? valueField, string? groupField, string? dateBucket,
        ConditionNode? filter, ConditionNode? security, UserRef? user, int maxGroups = 50)
    {
        var p = new DynamicParameters();
        var (_, from, lookups) = BuildSelect(t, true);
        var where = Where(new RecordQuery { Table = t, Filter = filter, SecurityFilter = security }, p, user, lookups);
        string valueExpr = "1";
        if (agg is not (AggregateKind.Count or AggregateKind.None))
        {
            var vf = t.Field(valueField ?? "") ?? throw new HudHudException(ErrorCategory.Validation, "حقل القيمة مطلوب لهذا النوع من التجميع.");
            valueExpr = $"t.{Q(vf.Name)}";
        }
        var aggSql = agg switch
        {
            AggregateKind.Sum => $"TOTAL({valueExpr})", AggregateKind.Average => $"AVG({valueExpr})",
            AggregateKind.Min => $"MIN({valueExpr})", AggregateKind.Max => $"MAX({valueExpr})",
            AggregateKind.CountDistinct => $"COUNT(DISTINCT {valueExpr})", _ => "COUNT(*)"
        };
        string? keyExpr = null;
        if (!string.IsNullOrWhiteSpace(groupField))
        {
            var sys = SystemColumns.All.FirstOrDefault(s => string.Equals(s, groupField, StringComparison.OrdinalIgnoreCase));
            var gf = sys is null ? t.Field(groupField) ?? throw new HudHudException(ErrorCategory.Validation, "حقل التجميع غير موجود.") : null;
            var col = sys is not null ? $"t.{Q(sys)}" : $"t.{Q(gf!.Name)}";
            var lk = gf is null ? default : lookups.FirstOrDefault(l => l.Field.Id == gf.Id);
            if (lk.Alias is not null) col = $"{lk.Alias}.{Q(lk.TargetDisplay.Name)}";
            keyExpr = dateBucket switch
            {
                "day" => $"strftime('%Y-%m-%d', {col})", "month" => $"strftime('%Y-%m', {col})", "year" => $"strftime('%Y', {col})",
                "week" => $"strftime('%Y-W%W', {col})", _ => gf?.Type == FieldType.Boolean ? $"CASE {col} WHEN 1 THEN 'نعم' WHEN 0 THEN 'لا' END" : $"CAST({col} AS TEXT)"
            };
        }
        using var c = db.Open();
        if (keyExpr is null)
        {
            var row = c.QueryFirst($"SELECT {aggSql} AS v, COUNT(*) AS n FROM {from}{where}", p);
            var d = (IDictionary<string, object>)row;
            return [new GroupValue(null, Core.Expressions.Values.TryNumber(d["v"], out var v) ? v : 0, Convert.ToInt64(d["n"]))];
        }
        var orderBy = dateBucket is null ? "v DESC" : "k ASC";
        return c.Query($"SELECT {keyExpr} AS k, {aggSql} AS v, COUNT(*) AS n FROM {from}{where} GROUP BY k ORDER BY {orderBy} LIMIT {Math.Clamp(maxGroups, 1, 1000)}", p)
            .Select(r => (IDictionary<string, object>)r)
            .Select(d => new GroupValue(d["k"] is null or DBNull ? null : Convert.ToString(d["k"], CultureInfo.InvariantCulture),
                Core.Expressions.Values.TryNumber(d["v"], out var v) ? v : 0, Convert.ToInt64(d["n"]))).ToList();
    }

    private T Exec<T>(SqliteConnection? conn, SqliteTransaction? tx, Func<SqliteConnection, T> action)
    {
        try
        {
            if (conn is not null) return action(conn);
            using var c = db.Open();
            return action(c);
        }
        catch (SqliteException ex) { throw Translate(ex); }
    }

    public static HudHudException Translate(SqliteException ex)
    {
        var msg = ex.Message;
        if (ex.SqliteErrorCode == 19)
        {
            if (msg.Contains("FOREIGN KEY", StringComparison.OrdinalIgnoreCase))
                return new HudHudException(ErrorCategory.Conflict, "لا يمكن تنفيذ العملية لأنها تخالف العلاقات بين الجداول (توجد سجلات مرتبطة أو مرجع غير موجود).", ex);
            if (msg.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
                return new HudHudException(ErrorCategory.Conflict, "القيمة المدخلة موجودة مسبقاً في حقل يجب أن يكون فريداً.", ex);
            if (msg.Contains("CHECK", StringComparison.OrdinalIgnoreCase))
                return new HudHudException(ErrorCategory.Validation, "قيمة غير مقبولة لأحد الحقول.", ex);
        }
        if (ex.SqliteErrorCode is 5 or 6) return new HudHudException(ErrorCategory.Conflict, "قاعدة البيانات مشغولة حالياً بعملية أخرى. حاول مرة أخرى.", ex);
        return new HudHudException(ErrorCategory.Unexpected, "حدث خطأ في قاعدة البيانات: " + msg, ex);
    }
}
