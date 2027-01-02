using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Core.Validation;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines;
using HudHud360.Engines.Records;
using HudHud360.Security;
using Microsoft.Extensions.Logging;

namespace HudHud360.Reporting.Import;

public sealed class ImportRowResult
{
    public int RowNumber { get; init; }
    public Dictionary<string, object?> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Errors { get; } = [];
    public bool Valid => Errors.Count == 0;
}

public sealed class ImportPreview
{
    public List<ImportRowResult> Rows { get; } = [];
    public int ValidCount => Rows.Count(r => r.Valid);
    public int InvalidCount => Rows.Count(r => !r.Valid);
    public List<string> Warnings { get; } = [];
}

public sealed class ImportResult
{
    public string BatchId { get; init; } = "";
    public int Inserted { get; set; }
    public int Skipped { get; set; }
    public List<string> Errors { get; } = [];
}

public sealed record ImportBatch(string Id, string TableId, string At, string? UserName, string? FileName, int Count, bool Undone);

/// <summary>CSV/XLSX import: column→field mapping, full validation preview, permission-checked insert through RecordService, undo per batch.</summary>
public sealed class ImportService(SystemServices sys)
{
    /// <summary>Suggests a mapping (column index → field id) by matching headers with field display/internal names.</summary>
    public static Dictionary<int, string> AutoMap(TableDef t, TabularFile file)
    {
        var map = new Dictionary<int, string>();
        for (var i = 0; i < file.Headers.Count; i++)
        {
            var h = Norm(file.Headers[i]);
            var f = t.Fields.FirstOrDefault(x => Norm(x.DisplayName) == h) ?? t.Fields.FirstOrDefault(x => Norm(x.Name) == h);
            if (f is not null && Importable(f) && !map.ContainsValue(f.Id)) map[i] = f.Id;
        }
        return map;
    }

    private static string Norm(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant().Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي");

    public static bool Importable(FieldDef f) => f.Type is not (FieldType.AutoNumber or FieldType.Calculated or FieldType.Formula or FieldType.Image or FieldType.File or FieldType.Signature);

    public ImportPreview Preview(UserSession s, TableDef t, TabularFile file, IReadOnlyDictionary<int, string> mapping)
    {
        s.Demand(t.Id, TablePermission.Import, t.ToString());
        s.Demand(t.Id, TablePermission.Add, t.ToString());
        var p = new ImportPreview();
        var fields = mapping.ToDictionary(kv => kv.Key, kv => t.Field(kv.Value) ?? throw new HudHudException(ErrorCategory.Validation, "حقل غير موجود في الربط."));
        foreach (var f in fields.Values.Where(f => s.FieldAccessFor(t.Id, f.Id) != FieldAccess.Edit))
            p.Warnings.Add($"لا تملك صلاحية تعديل الحقل «{f}»؛ سيتم تجاهله.");
        foreach (var f in t.Fields.Where(f => f.Required && Importable(f) && string.IsNullOrEmpty(f.DefaultValue) && !fields.Values.Contains(f)))
            p.Warnings.Add($"الحقل المطلوب «{f}» غير مربوط بأي عمود؛ ستفشل كل الصفوف.");
        var lookup = new Dictionary<string, Dictionary<string, long>>();
        var uniqueSeen = t.Fields.Where(f => f.Unique).ToDictionary(f => f.Id, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        for (var i = 0; i < file.Rows.Count; i++)
        {
            var row = new ImportRowResult { RowNumber = i + 2 };
            foreach (var (col, f) in fields)
            {
                if (s.FieldAccessFor(t.Id, f.Id) != FieldAccess.Edit) continue;
                var raw = col < file.Rows[i].Length ? file.Rows[i][col] : null;
                object? value;
                if (f.Type == FieldType.Relation) value = ResolveRelation(s, f, raw, lookup, row);
                else
                {
                    value = FieldValues.Normalize(f, raw, out var err);
                    if (err is not null) { row.Errors.Add($"«{f}»: {err}"); continue; }
                }
                row.Values[f.Name] = value;
            }
            var scope = new Core.Expressions.RecordScope(t, row.Values, s.UserName, s.RoleNames, s.User.Attributes);
            foreach (var f in t.Fields.Where(Importable))
            {
                if (!row.Values.ContainsKey(f.Name) && f.DefaultValue is not null) continue;
                foreach (var e in FieldValues.Validate(f, row.Values.GetValueOrDefault(f.Name), scope)) row.Errors.Add(e);
                if (f.Unique && row.Values.GetValueOrDefault(f.Name) is { } uv && !Values.IsEmpty(uv) && !uniqueSeen[f.Id].Add(Values.Text(uv)))
                    row.Errors.Add($"«{f}»: القيمة «{Values.Text(uv)}» مكررة داخل الملف.");
            }
            p.Rows.Add(row);
        }
        // duplicates against existing data for unique fields
        foreach (var f in t.Fields.Where(f => f.Unique && fields.ContainsValue(f)))
        {
            var values = p.Rows.Select(r => r.Values.GetValueOrDefault(f.Name)).Where(v => !Values.IsEmpty(v)).Select(Values.Text).Distinct().ToList();
            if (values.Count == 0) continue;
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var c = sys.Context.Db.Open())
                foreach (var chunk in values.Chunk(400))
                    foreach (var v in c.Query<object?>($"SELECT {Identifiers.Q(f.Name)} FROM {Identifiers.Q(t.Name)} WHERE CAST({Identifiers.Q(f.Name)} AS TEXT) COLLATE NOCASE IN @vals", new { vals = chunk }))
                        existing.Add(Values.Text(v));
            foreach (var r in p.Rows.Where(r => r.Values.GetValueOrDefault(f.Name) is { } v && existing.Contains(Values.Text(v))))
                r.Errors.Add($"«{f}»: القيمة «{Values.Text(r.Values[f.Name])}» موجودة مسبقاً في النظام.");
        }
        return p;
    }

    private object? ResolveRelation(UserSession s, FieldDef f, string? raw, Dictionary<string, Dictionary<string, long>> cache, ImportRowResult row)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var target = sys.Context.Design.Table(f.Settings.RelationTableId);
        if (target is null) { row.Errors.Add($"«{f}»: الجدول المرتبط غير موجود."); return null; }
        if (!cache.TryGetValue(target.Id, out var map))
        {
            map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var disp = target.DisplayField;
            foreach (var r in sys.Records.List(s, new RecordQuery { Table = target, IncludeLookups = false, Limit = 200_000 }).Rows)
            {
                var id = Convert.ToInt64(r[SystemColumns.Id]);
                map.TryAdd("#" + id, id);
                if (disp is not null && r.GetValueOrDefault(disp.Name) is { } dv) map.TryAdd(Values.Text(dv).Trim(), id);
            }
            cache[target.Id] = map;
        }
        var key = raw.Trim();
        if (map.TryGetValue(key, out var found)) return found;
        if (long.TryParse(Values.NormalizeDigits(key), out var asId) && map.ContainsKey("#" + asId)) return asId;
        row.Errors.Add($"«{f}»: لا يوجد سجل «{key}» في جدول «{target}».");
        return null;
    }

    /// <summary>Plain-text error report for the wizard's «تصدير تقرير الأخطاء» (row numbers match the sheet).</summary>
    public static string BuildErrorReport(ImportPreview preview, string fileName)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"تقرير أخطاء الاستيراد — {fileName}");
        sb.AppendLine($"صفوف سليمة: {preview.ValidCount} | صفوف بها أخطاء: {preview.InvalidCount}");
        foreach (var w in preview.Warnings) sb.AppendLine($"تحذير: {w}");
        foreach (var row in preview.Rows.Where(r => !r.Valid))
            sb.AppendLine($"الصف {row.RowNumber}: {string.Join("؛ ", row.Errors)}");
        return sb.ToString();
    }

    public ImportResult Import(UserSession s, TableDef t, TabularFile file, IReadOnlyDictionary<int, string> mapping, bool skipInvalid = true)
    {
        var preview = Preview(s, t, file, mapping);
        if (!skipInvalid && preview.InvalidCount > 0)
            throw new HudHudException(ErrorCategory.Validation, $"يوجد {preview.InvalidCount} صف غير صالح؛ صحح الملف أو اختر تخطي الصفوف غير الصالحة.");
        var result = new ImportResult { BatchId = Domain.Ids.New() };
        foreach (var row in preview.Rows)
        {
            if (!row.Valid) { result.Skipped++; result.Errors.Add($"الصف {row.RowNumber}: {string.Join("؛ ", row.Errors)}"); }
        }

        // Transactional import: every valid row is inserted inside ONE atomic transaction. If any row
        // fails at save time, the whole batch rolls back — no partial import is ever left behind.
        var inserted = new List<long>();
        sys.Transactions.Run(s, "استيراد", scope =>
        {
            foreach (var row in preview.Rows.Where(r => r.Valid))
            {
                var id = scope.Save(t, row.Values, new SaveOptions { Source = "استيراد", Reason = file.FileName, SkipWorkflows = true });
                inserted.Add(id);
            }
        });

        result.Inserted = inserted.Count;
        using (var c = sys.Context.Db.Open())
            c.Execute("INSERT INTO _hh_import_batches(id, table_id, at, user_name, file_name, inserted_ids) VALUES (@id, @t, @at, @u, @f, @ids)",
                new { id = result.BatchId, t = t.Id, at = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), u = s.UserName, f = file.FileName, ids = Json.Serialize(inserted, false) });
        sys.Audit.Write(s, "استيراد بيانات", t.Id, t.Name, newValues: new { File = file.FileName, result.Inserted, result.Skipped, result.BatchId }, source: "الاستيراد");
        return result;
    }

    public List<ImportBatch> Batches(UserSession s, string? tableId = null)
    {
        using var c = sys.Context.Db.Open();
        return c.Query<(string Id, string TableId, string At, string? UserName, string? FileName, string Ids, long Undone)>(
                "SELECT id, table_id, at, user_name, file_name, inserted_ids, undone FROM _hh_import_batches WHERE @t IS NULL OR table_id = @t ORDER BY at DESC", new { t = tableId })
            .Where(b => s.Can(b.TableId, TablePermission.View))
            .Select(b => new ImportBatch(b.Id, b.TableId, b.At, b.UserName, b.FileName, Json.Deserialize<List<long>>(b.Ids).Count, b.Undone != 0)).ToList();
    }

    /// <summary>Deletes the records inserted by a batch (records referenced by other data are kept and reported).</summary>
    public (int Deleted, List<string> Kept) Undo(UserSession s, string batchId)
    {
        string tableId; List<long> ids; bool undone;
        using (var c = sys.Context.Db.Open())
        {
            var b = c.QueryFirstOrDefault<(string TableId, string Ids, long Undone)?>("SELECT table_id, inserted_ids, undone FROM _hh_import_batches WHERE id = @batchId", new { batchId })
                ?? throw new HudHudException(ErrorCategory.NotFound, "دفعة الاستيراد غير موجودة.");
            (tableId, ids, undone) = (b.TableId, Json.Deserialize<List<long>>(b.Ids), b.Undone != 0);
        }
        if (undone) throw new HudHudException(ErrorCategory.Conflict, "تم التراجع عن هذه الدفعة مسبقاً.");
        var t = sys.Records.Table(tableId);
        s.Demand(t.Id, TablePermission.Delete, t.ToString());
        var kept = new List<string>(); var deleted = 0;
        foreach (var id in ids)
        {
            try { sys.Records.Delete(s, t, id, "تراجع عن استيراد", "الاستيراد"); deleted++; }
            catch (HudHudException ex) when (ex.Category is ErrorCategory.NotFound) { }
            catch (HudHudException ex) { kept.Add($"السجل {id}: {ex.Message}"); }
        }
        using (var c = sys.Context.Db.Open()) c.Execute("UPDATE _hh_import_batches SET undone = 1 WHERE id = @batchId", new { batchId });
        sys.Audit.Write(s, "تراجع عن استيراد", t.Id, t.Name, newValues: new { batchId, deleted, Kept = kept.Count }, source: "الاستيراد");
        return (deleted, kept);
    }
}
