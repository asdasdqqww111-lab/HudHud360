using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using static HudHud360.Core.Common.Identifiers;

namespace HudHud360.Data.Schema;

/// <summary>
/// Turns the design (TableDef/FieldDef/RelationDef) into real SQLite tables, columns, foreign keys and indexes.
/// Changes are planned first, then applied atomically inside one transaction. Data is never dropped silently:
/// removed fields/tables are retired (renamed) and can be purged explicitly later.
/// </summary>
public sealed class SchemaEngine(SqliteDb db, ILogger? logger = null)
{
    private sealed record AppliedColumn(string FieldId, string Column, string SqlType, string? FkTableId, string? OnDelete);
    private sealed record AppliedTable(string TableId, string Name, Dictionary<string, AppliedColumn> Columns);
    private sealed record DesiredColumn(FieldDef Field, string Column, string SqlType, string? FkTableId, string? FkTableName, string? OnDelete);

    public const string RetiredPrefix = "_retired_";

    public MigrationPlan Plan(SystemDesign design)
    {
        var plan = new MigrationPlan();
        plan.Errors.AddRange(DesignValidator.Validate(design));
        if (plan.Errors.Count > 0) return plan;

        using var c = db.Open();
        var applied = LoadApplied(c);
        var appliedIndexes = c.Query<(string Name, string TableId, string Definition)>("SELECT index_name, table_id, definition FROM _hh_schema_indexes").ToList();
        var physicalTables = c.Query<string>("SELECT name FROM sqlite_master WHERE type='table'").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
        var desiredIndexes = design.Tables.SelectMany(t => DesiredIndexes(t)).ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        var rebuilt = new HashSet<string>();

        // 1. Retire tables removed from the design (data kept).
        var retiringNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var at in applied.Values.Where(a => design.Tables.All(t => t.Id != a.TableId)))
        {
            var retired = $"{RetiredPrefix}{at.Name}_{stamp}";
            retiringNames.Add(at.Name);
            plan.Steps.Add(new MigrationStep
            {
                Kind = MigrationStepKind.RetireTable, TableId = at.TableId,
                Description = $"إيقاف الجدول «{at.Name}» (حُذف من التصميم) مع الاحتفاظ ببياناته باسم {retired}",
                Sql = [$"ALTER TABLE {Q(at.Name)} RENAME TO {Q(retired)}"]
            });
            plan.Warnings.Add($"الجدول «{at.Name}» حُذف من التصميم. بياناته محفوظة في {retired} ويمكن حذفها نهائياً لاحقاً من أدوات الصيانة.");
        }

        // 2. Rename tables.
        foreach (var t in design.Tables)
        {
            if (applied.TryGetValue(t.Id, out var at) && !string.Equals(at.Name, t.Name, StringComparison.Ordinal))
            {
                if (physicalTables.Contains(t.Name) && !string.Equals(at.Name, t.Name, StringComparison.OrdinalIgnoreCase))
                { plan.Errors.Add($"لا يمكن إعادة تسمية الجدول إلى «{t.Name}» لوجود جدول آخر بنفس الاسم."); continue; }
                plan.Steps.Add(new MigrationStep { Kind = MigrationStepKind.RenameTable, TableId = t.Id, Description = $"إعادة تسمية الجدول «{at.Name}» إلى «{t.Name}»", Sql = [$"ALTER TABLE {Q(at.Name)} RENAME TO {Q(t.Name)}"] });
            }
        }

        foreach (var t in design.Tables)
        {
            var desired = DesiredColumns(design, t);
            if (!applied.TryGetValue(t.Id, out var at))
            {
                if (physicalTables.Contains(t.Name) && !retiringNames.Contains(t.Name)) { plan.Errors.Add($"يوجد جدول فعلي بالاسم «{t.Name}» غير مسجل في التصميم. اختر اسماً آخر."); continue; }
                plan.Steps.Add(new MigrationStep { Kind = MigrationStepKind.CreateTable, TableId = t.Id, Description = $"إنشاء الجدول «{t}» ({desired.Count} حقلاً)", Sql = [CreateTableSql(t.Name, desired, [])] });
                continue;
            }

            var needsRebuild = false;
            var reasons = new List<string>();
            var retireCols = new List<(AppliedColumn Col, string NewName)>();
            var renameCols = new List<(AppliedColumn Col, string NewName)>();
            var addCols = new List<DesiredColumn>();

            foreach (var d in desired)
            {
                if (!at.Columns.TryGetValue(d.Field.Id, out var ac)) { addCols.Add(d); continue; }
                if (!string.Equals(ac.SqlType, d.SqlType, StringComparison.OrdinalIgnoreCase))
                {
                    needsRebuild = true; reasons.Add($"تغيير نوع «{d.Field}»");
                    var bad = CountNonConvertible(c, at.Name, ac.Column, d.SqlType);
                    if (bad > 0) plan.Warnings.Add($"الحقل «{t}.{d.Field}»: {bad} قيمة لا تتوافق مع النوع الجديد وستبقى محفوظة كما هي دون تحويل. راجعها بعد التطبيق.");
                }
                if (ac.FkTableId != d.FkTableId || ac.OnDelete != d.OnDelete)
                {
                    needsRebuild = true; reasons.Add($"تغيير مرجع/قاعدة حذف «{d.Field}»");
                    if (d.FkTableId is not null && design.Table(d.FkTableId) is { } parent)
                    {
                        var parentName = applied.TryGetValue(parent.Id, out var pa) ? pa.Name : parent.Name;
                        var orphans = CountOrphans(c, at.Name, ac.Column, parentName);
                        if (orphans > 0) plan.Errors.Add($"لا يمكن ربط «{t}.{d.Field}» بالجدول «{parent}»: توجد {orphans} قيمة لا تقابل أي سجل (سجلات يتيمة). صحّحها أولاً.");
                    }
                }
                if (!string.Equals(ac.Column, d.Column, StringComparison.Ordinal)) renameCols.Add((ac, d.Column));
            }
            foreach (var ac in at.Columns.Values.Where(ac => desired.All(d => d.Field.Id != ac.FieldId)))
                retireCols.Add((ac, $"{RetiredPrefix}{ac.Column}_{stamp}"));

            // rename chains that collide with existing names are handled by a rebuild
            var currentNames = at.Columns.Values.Select(x => x.Column).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, newName) in retireCols) currentNames.Add(newName);
            foreach (var (col, _) in retireCols) currentNames.Remove(col.Column);
            if (renameCols.Any(r => currentNames.Contains(r.NewName) && !string.Equals(r.Col.Column, r.NewName, StringComparison.OrdinalIgnoreCase)))
            { needsRebuild = true; reasons.Add("تبديل أسماء حقول"); }

            var tableName = t.Name;
            if (needsRebuild)
            {
                var retained = retireCols.Select(r => (r.Col, r.NewName)).ToList();
                var physName = applied[t.Id].Name;
                var physCols = c.Query<string>($"SELECT name FROM pragma_table_info('{physName.Replace("'", "''")}')").ToList();
                var extraRetired = physCols.Where(n => n.StartsWith(RetiredPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
                var tmp = $"__hh_new_{tableName}";
                var sql = new List<string> { CreateTableSql(tmp, desired, [.. retained.Select(r => r.NewName), .. extraRetired]) };
                var targetCols = new List<string>(SystemColumns.All.Where(sc => physCols.Contains(sc, StringComparer.OrdinalIgnoreCase)));
                var sourceCols = new List<string>(targetCols);
                foreach (var d in desired)
                    if (at.Columns.TryGetValue(d.Field.Id, out var ac)) { targetCols.Add(d.Column); sourceCols.Add(ac.Column); }
                foreach (var (col, nn) in retained) { targetCols.Add(nn); sourceCols.Add(col.Column); }
                foreach (var er in extraRetired) { targetCols.Add(er); sourceCols.Add(er); }
                sql.Add($"INSERT INTO {Q(tmp)} ({string.Join(", ", targetCols.Select(Q))}) SELECT {string.Join(", ", sourceCols.Select(Q))} FROM {Q(tableName)}");
                sql.Add($"DROP TABLE {Q(tableName)}");
                sql.Add($"ALTER TABLE {Q(tmp)} RENAME TO {Q(tableName)}");
                plan.Steps.Add(new MigrationStep
                {
                    Kind = MigrationStepKind.RebuildTable, TableId = t.Id, Sql = sql,
                    Description = $"إعادة بناء الجدول «{t}» بأمان مع نقل جميع البيانات ({string.Join("، ", reasons.Distinct())})"
                });
                foreach (var (col, nn) in retained) plan.Warnings.Add($"الحقل «{col.Column}» حُذف من التصميم؛ بياناته محفوظة في العمود {nn}.");
                rebuilt.Add(t.Id);
                // newly added columns are part of the rebuilt table (null values)
                continue;
            }
            foreach (var (col, nn) in retireCols)
            {
                plan.Steps.Add(new MigrationStep { Kind = MigrationStepKind.RetireColumn, TableId = t.Id, Description = $"إيقاف الحقل «{col.Column}» في «{t}» مع الاحتفاظ ببياناته ({nn})", Sql = [$"ALTER TABLE {Q(tableName)} RENAME COLUMN {Q(col.Column)} TO {Q(nn)}"] });
                plan.Warnings.Add($"الحقل «{t}.{col.Column}» حُذف من التصميم؛ بياناته محفوظة في العمود {nn}.");
            }
            foreach (var (col, nn) in renameCols)
                plan.Steps.Add(new MigrationStep { Kind = MigrationStepKind.RenameColumn, TableId = t.Id, Description = $"إعادة تسمية الحقل «{col.Column}» إلى «{nn}» في «{t}»", Sql = [$"ALTER TABLE {Q(tableName)} RENAME COLUMN {Q(col.Column)} TO {Q(nn)}"] });
            foreach (var d in addCols)
                plan.Steps.Add(new MigrationStep { Kind = MigrationStepKind.AddColumn, TableId = t.Id, Description = $"إضافة الحقل «{d.Field}» إلى «{t}»", Sql = [$"ALTER TABLE {Q(tableName)} ADD COLUMN {ColumnSql(d)}"] });

            // Optimistic-concurrency version column: add to existing (non-rebuilt) tables if missing. Safe & additive.
            if (!rebuilt.Contains(t.Id))
            {
                var physCols = c.Query<string>($"SELECT name FROM pragma_table_info('{at.Name.Replace("'", "''")}')").ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!physCols.Contains(SystemColumns.Version, StringComparer.OrdinalIgnoreCase))
                    plan.Steps.Add(new MigrationStep { Kind = MigrationStepKind.AddColumn, TableId = t.Id, Description = $"إضافة عمود «{SystemColumns.Version}» للالتزامن المتفائل في «{t}»", Sql = [$"ALTER TABLE {Q(at.Name)} ADD COLUMN {Q(SystemColumns.Version)} INTEGER NOT NULL DEFAULT 0"] });
            }
        }

        // Indexes: drop changed/removed, create new (after rebuilds).
        var appliedByName = appliedIndexes.ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var ai in appliedIndexes)
        {
            var keep = desiredIndexes.TryGetValue(ai.Name, out var di) && di.Sql == ai.Definition && !rebuilt.Contains(ai.TableId);
            if (!keep)
                plan.Steps.Insert(0, new MigrationStep { Kind = MigrationStepKind.DropIndex, TableId = ai.TableId, Description = $"إزالة الفهرس {ai.Name}", Sql = [$"DROP INDEX IF EXISTS {Q(ai.Name)}"] });
        }
        foreach (var di in desiredIndexes.Values)
        {
            var exists = appliedByName.TryGetValue(di.Name, out var ai) && ai.Definition == di.Sql && !rebuilt.Contains(di.TableId);
            if (exists) continue;
            if (di.Unique && applied.TryGetValue(di.TableId, out var at2))
            {
                var t = design.Table(di.TableId)!;
                var cols = di.Columns.Select(cn => t.Fields.FirstOrDefault(f => f.Name == cn) is { } f && at2.Columns.TryGetValue(f.Id, out var ac) ? ac.Column : null).ToList();
                if (cols.All(x => x is not null))
                {
                    var dup = c.ExecuteScalar<long>($"SELECT COUNT(*) FROM (SELECT 1 FROM {Q(at2.Name)} WHERE {string.Join(" AND ", cols.Select(x => Q(x!) + " IS NOT NULL"))} GROUP BY {string.Join(", ", cols.Select(x => Q(x!)))} HAVING COUNT(*) > 1)");
                    if (dup > 0) plan.Errors.Add($"لا يمكن جعل «{t}.{string.Join("+", di.Columns)}» فريداً: توجد {dup} قيمة مكررة في البيانات الحالية.");
                }
            }
            plan.Steps.Add(new MigrationStep { Kind = MigrationStepKind.CreateIndex, TableId = di.TableId, Description = $"إنشاء {(di.Unique ? "فهرس فريد" : "فهرس")} {di.Name}", Sql = [di.Sql] });
        }

        // order steps by kind for safe execution
        var ordered = plan.Steps.OrderBy(s => (int)s.Kind).ToList();
        plan.Steps.Clear(); plan.Steps.AddRange(ordered);
        return plan;
    }

    /// <summary>Executes a plan atomically. Rolls back everything on any failure.</summary>
    public void Apply(SystemDesign design, MigrationPlan plan, string? userName, Action<SqliteConnection, SqliteTransaction>? persist = null)
    {
        if (!plan.CanApply) throw new HudHudException(ErrorCategory.Schema, "لا يمكن تطبيق التغييرات:\n" + string.Join("\n", plan.Errors));
        using var c = db.Open(foreignKeys: false);
        using var tx = c.BeginTransaction(deferred: false);
        var current = "";
        try
        {
            foreach (var sql in plan.Steps.SelectMany(s => s.Sql))
            {
                current = sql;
                c.Execute(sql, transaction: tx);
                c.Execute("INSERT INTO _hh_schema_log(at, user_name, sql, success) VALUES (@at, @u, @sql, 1)", new { at = Now(), u = userName, sql }, tx);
            }
            WriteApplied(c, tx, design);
            var violations = c.Query("PRAGMA foreign_key_check", transaction: tx).Count();
            if (violations > 0) throw new HudHudException(ErrorCategory.Integrity, $"تم إلغاء التغيير: سيؤدي إلى {violations} سجل يتيم (مخالفة علاقات).");
            persist?.Invoke(c, tx);
            tx.Commit();
            logger?.LogInformation("Schema applied: {Steps} steps", plan.Steps.Count);
        }
        catch (Exception ex)
        {
            if (tx.Connection is null) throw;
            tx.Rollback();
            logger?.LogError(ex, "Schema migration failed at {Sql}", current);
            try
            {
                using var c2 = db.Open();
                c2.Execute("INSERT INTO _hh_schema_log(at, user_name, sql, success, message) VALUES (@at, @u, @sql, 0, @m)", new { at = Now(), u = userName, sql = current, m = ex.Message });
            }
            catch (SqliteException logEx) { logger?.LogError(logEx, "Could not write schema failure log"); }
            if (ex is HudHudException) throw;
            throw new HudHudException(ErrorCategory.Schema, $"فشل تطبيق التغييرات على قاعدة البيانات وتم التراجع عنها بالكامل. السبب: {ex.Message}", ex);
        }
    }

    /// <summary>Lists retired physical tables/columns that still hold data.</summary>
    public List<string> ListRetired()
    {
        using var c = db.Open();
        var list = c.Query<string>($"SELECT name FROM sqlite_master WHERE type='table' AND name LIKE '{RetiredPrefix}%'").Select(n => "جدول: " + n).ToList();
        foreach (var t in c.Query<string>("SELECT table_name FROM _hh_schema_tables"))
            list.AddRange(c.Query<string>($"SELECT name FROM pragma_table_info('{t.Replace("'", "''")}') WHERE name LIKE '{RetiredPrefix}%'").Select(n => $"عمود: {t}.{n}"));
        return list;
    }

    /// <summary>Permanently drops retired tables (explicit, destructive – caller must back up and confirm).</summary>
    public int PurgeRetiredTables(string? userName)
    {
        using var c = db.Open(foreignKeys: false);
        using var tx = c.BeginTransaction();
        var names = c.Query<string>($"SELECT name FROM sqlite_master WHERE type='table' AND name LIKE '{RetiredPrefix}%'", transaction: tx).ToList();
        foreach (var n in names)
        {
            var sql = $"DROP TABLE {Q(n)}";
            c.Execute(sql, transaction: tx);
            c.Execute("INSERT INTO _hh_schema_log(at, user_name, sql, success) VALUES (@at, @u, @sql, 1)", new { at = Now(), u = userName, sql }, tx);
        }
        tx.Commit();
        return names.Count;
    }

    /// <summary>Physical column name for a field (from the applied mapping), or null if not yet applied.</summary>
    public Dictionary<string, string> AppliedTableNames()
    {
        using var c = db.Open();
        return c.Query<(string Id, string Name)>("SELECT table_id, table_name FROM _hh_schema_tables").ToDictionary(x => x.Id, x => x.Name);
    }

    public bool IsInSync(SystemDesign design) => !Plan(design).HasChanges;

    // ---------------------------------------------------------------- helpers

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    private static Dictionary<string, AppliedTable> LoadApplied(SqliteConnection c)
    {
        var tables = c.Query<(string Id, string Name)>("SELECT table_id, table_name FROM _hh_schema_tables")
            .ToDictionary(x => x.Id, x => new AppliedTable(x.Id, x.Name, []));
        foreach (var col in c.Query<(string TableId, string FieldId, string Column, string SqlType, string? Fk, string? OnDelete)>(
                     "SELECT table_id, field_id, column_name, sql_type, fk_table_id, on_delete FROM _hh_schema_columns"))
            if (tables.TryGetValue(col.TableId, out var t))
                t.Columns[col.FieldId] = new AppliedColumn(col.FieldId, col.Column, col.SqlType, col.Fk, col.OnDelete);
        return tables;
    }

    private static void WriteApplied(SqliteConnection c, SqliteTransaction tx, SystemDesign design)
    {
        c.Execute("DELETE FROM _hh_schema_tables; DELETE FROM _hh_schema_columns; DELETE FROM _hh_schema_indexes;", transaction: tx);
        foreach (var t in design.Tables)
        {
            c.Execute("INSERT INTO _hh_schema_tables(table_id, table_name, applied_at) VALUES (@id, @n, @at)", new { id = t.Id, n = t.Name, at = Now() }, tx);
            foreach (var d in DesiredColumns(design, t))
                c.Execute("INSERT INTO _hh_schema_columns(table_id, field_id, column_name, sql_type, fk_table_id, on_delete) VALUES (@t, @f, @c, @s, @fk, @od)",
                    new { t = t.Id, f = d.Field.Id, c = d.Column, s = d.SqlType, fk = d.FkTableId, od = d.OnDelete }, tx);
            foreach (var ix in DesiredIndexes(t))
                c.Execute("INSERT INTO _hh_schema_indexes(index_name, table_id, definition) VALUES (@n, @t, @d)", new { n = ix.Name, t = t.Id, d = ix.Sql }, tx);
        }
    }

    private static List<DesiredColumn> DesiredColumns(SystemDesign design, TableDef t) =>
        t.Fields.Where(f => FieldTypeInfo.HasColumn(f.Type)).OrderBy(f => f.Order).Select(f =>
        {
            string? fk = null, od = null, fkName = null;
            if (f.Type == FieldType.Relation && design.Table(f.Settings.RelationTableId) is { } target)
            {
                fk = target.Id; fkName = target.Name;
                var rel = design.Relations.FirstOrDefault(r => r.Id == f.Settings.RelationId || (r.ForeignKeyFieldId == f.Id && r.ToTableId == t.Id));
                od = (rel?.OnDelete ?? ReferentialAction.Restrict) switch
                {
                    ReferentialAction.Cascade => "CASCADE", ReferentialAction.SetNull => "SET NULL", ReferentialAction.NoAction => "NO ACTION", _ => "RESTRICT"
                };
            }
            return new DesiredColumn(f, f.Name, FieldTypeInfo.SqliteType(f.Type), fk, fkName, od);
        }).ToList();

    private sealed record DesiredIndex(string Name, string TableId, string Sql, bool Unique, List<string> Columns);

    private static IEnumerable<DesiredIndex> DesiredIndexes(TableDef t)
    {
        foreach (var f in t.Fields.Where(f => FieldTypeInfo.HasColumn(f.Type)))
        {
            if (f.Unique)
            {
                var n = $"ux_{t.Name}_{f.Name}";
                yield return new DesiredIndex(n, t.Id, $"CREATE UNIQUE INDEX {Q(n)} ON {Q(t.Name)} ({Q(f.Name)})", true, [f.Name]);
            }
            else if (f.Indexed || f.Type is FieldType.Relation or FieldType.Barcode or FieldType.AutoNumber)
            {
                var n = $"ix_{t.Name}_{f.Name}";
                yield return new DesiredIndex(n, t.Id, $"CREATE INDEX {Q(n)} ON {Q(t.Name)} ({Q(f.Name)})", false, [f.Name]);
            }
        }
        foreach (var ix in t.Indexes)
        {
            var cols = ix.FieldIds.Select(id => t.Field(id)?.Name).Where(x => x is not null).Cast<string>().ToList();
            if (cols.Count == 0) continue;
            var n = $"{(ix.Unique ? "ux" : "ix")}_{t.Name}_{ix.Id[..Math.Min(8, ix.Id.Length)]}";
            yield return new DesiredIndex(n, t.Id, $"CREATE {(ix.Unique ? "UNIQUE " : "")}INDEX {Q(n)} ON {Q(t.Name)} ({string.Join(", ", cols.Select(Q))})", ix.Unique, cols);
        }
    }

    private static string CreateTableSql(string name, List<DesiredColumn> cols, IEnumerable<string> retainedColumns)
    {
        var parts = new List<string>
        {
            "\"id\" INTEGER PRIMARY KEY AUTOINCREMENT",
            "\"_created_at\" TEXT NOT NULL DEFAULT (strftime('%Y-%m-%d %H:%M:%S','now','localtime'))",
            "\"_created_by\" TEXT", "\"_updated_at\" TEXT", "\"_updated_by\" TEXT",
            "\"_archived\" INTEGER NOT NULL DEFAULT 0", "\"_draft\" INTEGER NOT NULL DEFAULT 0",
            "\"_version\" INTEGER NOT NULL DEFAULT 0"
        };
        parts.AddRange(cols.Select(ColumnSql));
        parts.AddRange(retainedColumns.Select(r => $"{Q(r)}"));
        return $"CREATE TABLE {Q(name)} (\n  {string.Join(",\n  ", parts)}\n)";
    }

    private static string ColumnSql(DesiredColumn d)
    {
        var sql = $"{Q(d.Column)} {d.SqlType}";
        if (d.FkTableName is not null) sql += $" REFERENCES {Q(d.FkTableName)}(\"id\") ON DELETE {d.OnDelete} ON UPDATE CASCADE";
        if (d.Field.Type == FieldType.Boolean) sql += $" CHECK ({Q(d.Column)} IN (0, 1))";
        return sql;
    }

    private static long CountNonConvertible(SqliteConnection c, string table, string column, string newType) => newType switch
    {
        "INTEGER" or "REAL" => c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(table)} WHERE {Q(column)} IS NOT NULL AND typeof({Q(column)}) = 'text' AND trim({Q(column)}) <> '' AND NOT (trim({Q(column)}) GLOB '*[0-9]*' AND trim({Q(column)}) NOT GLOB '*[^0-9.+-]*')"),
        _ => 0
    };

    private static long CountOrphans(SqliteConnection c, string table, string column, string parent) =>
        c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {Q(table)} t WHERE t.{Q(column)} IS NOT NULL AND NOT EXISTS (SELECT 1 FROM {Q(parent)} p WHERE p.\"id\" = t.{Q(column)})");
}
