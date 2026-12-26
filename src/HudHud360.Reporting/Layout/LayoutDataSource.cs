using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines;
using HudHud360.Engines.Operations;
using HudHud360.Engines.Rules;
using HudHud360.Security;

namespace HudHud360.Reporting.Layout;

public sealed class ResolvedColumn
{
    public required string Path { get; init; }
    public FieldDef? Field { get; init; }
    public string Header { get; init; } = "";
    /// <summary>False when the user may not see this field: the value is never read into the report.</summary>
    public bool Allowed { get; init; } = true;
    public bool Numeric => Path.StartsWith("@op:", StringComparison.Ordinal) || Field is not null && FieldTypeInfo.IsNumeric(Field.Type) && Field.Type is not (FieldType.Rating or FieldType.Duration) || Path.StartsWith('=');
    public bool IsDate => Field is not null && FieldTypeInfo.IsDate(Field.Type);
    public bool IsImage => Field is not null && Field.Type is FieldType.Image or FieldType.Signature;
}

public sealed class LayoutRow
{
    public required Dictionary<string, object?> Record { get; init; }
    public required object?[] Raw { get; init; }
    public required string[] Text { get; init; }
    public long Number { get; init; }
}

/// <summary>
/// Permission-aware, streaming data access for a layout. Rows are read from the database in pages (never the whole table at once)
/// when every group/sort key is a plain visible field; otherwise rows are read up to <see cref="LayoutData.MaxRows"/> and sorted in memory.
/// All field references are resolved against the user's rights BEFORE any row is read: hidden fields are never loaded into the report,
/// grouping/sorting/conditions on hidden fields are dropped (they would leak values), and record scopes come from RecordService.
/// </summary>
public sealed class LayoutDataSource
{
    public const int BatchSize = 1000;
    private readonly SystemServices _sys;
    private readonly UserSession _s;
    private readonly ReportLayout _l;
    private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ComplexOperationsEngine.Projection> _projections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string, long), Dictionary<string, object?>?> _lookupCache = new();
    public TableDef Table { get; }
    public List<ResolvedColumn> Columns { get; } = [];
    public ConditionNode? Filter { get; }
    public ConditionNode? UserFilter { get; }
    public List<string> GroupPaths { get; } = [];
    public List<SortSpec> Sort { get; } = [];
    public bool DatabaseOrder { get; }
    public List<string> Notes { get; } = [];
    public string? PeriodStart { get; private set; }
    public string? PeriodEnd { get; private set; }
    public bool Truncated { get; private set; }
    public RunContext Run { get; set; } = new();

    public LayoutDataSource(SystemServices sys, UserSession s, ReportLayout l, DesignScope scope, IReadOnlyDictionary<string, string?>? parameters, ConditionNode? extraUserFilter)
    {
        _sys = sys; _s = s; _l = l;
        Table = sys.Records.Table(l.Data.TableId ?? throw new HudHudException(ErrorCategory.Validation, "لم يُحدَّد جدول البيانات للتقرير."));
        foreach (var p in CollectPaths(l)) Add(p);
        foreach (var g in l.Data.Groups)
        {
            if (!Visible(g.Path)) { Notes.Add($"التجميع حسب «{g.Path}» أُلغي: الحقل غير مسموح لك."); continue; }
            Add(g.Path); GroupPaths.Add(g.Path);
        }
        foreach (var srt in l.Data.Sort)
        {
            if (!Visible(srt.Path)) { Notes.Add($"الترتيب حسب «{srt.Path}» أُلغي: الحقل غير مسموح لك."); continue; }
            Add(srt.Path); Sort.Add(srt);
        }
        // parameters -> safe structured conditions (never SQL)
        var paramNodes = new List<ConditionNode>();
        foreach (var p in l.Data.Parameters)
        {
            var v = parameters?.GetValueOrDefault(p.Name) ?? p.Default;
            if (p.Kind == ParameterKind.CurrentUser) v = s.UserName;
            if (p.Required && string.IsNullOrWhiteSpace(v)) throw new HudHudException(ErrorCategory.Validation, $"المعامل «{p.Label}» مطلوب.");
            if (string.IsNullOrWhiteSpace(v) || string.IsNullOrWhiteSpace(p.Field)) continue;
            if (!Visible(p.Field)) { Notes.Add($"المعامل «{p.Label}» تجاهلته المنصة: الحقل غير مسموح لك."); continue; }
            if (p.Kind == ParameterKind.DateRange)
            {
                var parts = v.Split("..", 2);
                var a = parts[0].Trim(); var b = parts.Length > 1 ? parts[1].Trim() : "";
                PeriodStart ??= a; PeriodEnd ??= b;
                if (a.Length > 0 && b.Length > 0) paramNodes.Add(ConditionNode.Compare(p.Field, CompareOp.Between, a, b));
                else if (a.Length > 0) paramNodes.Add(ConditionNode.Compare(p.Field, CompareOp.GreaterOrEqual, a));
                else if (b.Length > 0) paramNodes.Add(ConditionNode.Compare(p.Field, CompareOp.LessOrEqual, b));
            }
            else paramNodes.Add(ConditionNode.Compare(p.Field, p.Op, v));
        }
        var designFilter = ReportDataBuilder.Combine(l.Data.Filter, paramNodes.Count == 0 ? null : ConditionNode.All([.. paramNodes]));
        // A personal design is authored by the user: its filter is an ad-hoc user filter (needs the Filter right, no hidden fields).
        if (scope == DesignScope.Personal) { UserFilter = ReportDataBuilder.Combine(designFilter, extraUserFilter); }
        else { Filter = designFilter; UserFilter = extraUserFilter; }
        DatabaseOrder = GroupPaths.Concat(Sort.Select(x => x.Path)).All(IsPlainField);
    }

    public int IndexOf(string path) => _index.TryGetValue(path, out var i) ? i : -1;
    public ResolvedColumn? Column(string path) => IndexOf(path) is var i and >= 0 ? Columns[i] : null;

    private static bool IsPlainPath(string p) => !p.StartsWith('=') && !p.Contains('.');
    private bool IsPlainField(string p) => IsPlainPath(p) && (p == SystemColumns.Id || Table.Field(p) is not null || SystemColumns.All.Contains(p));

    /// <summary>True when the user may see the value behind <paramref name="path"/>.</summary>
    public bool Visible(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (_projections.ContainsKey(path)) return true;
        if (path.StartsWith('=')) return !ReferencesHidden(path[1..]);
        if (SystemColumns.All.Contains(path)) return true;
        var parts = path.Split('.', 2);
        var f = Table.Field(parts[0]);
        if (f is null || _s.FieldAccessFor(Table.Id, f.Id) == FieldAccess.Hidden) return false;
        if (parts.Length == 1) return true;
        var target = _sys.Context.Design.Table(f.Settings.RelationTableId);
        if (target is null || !_s.Can(target.Id, TablePermission.View)) return false;
        var tf = target.Field(parts[1]);
        return tf is not null && _s.FieldAccessFor(target.Id, tf.Id) != FieldAccess.Hidden;
    }

    private bool ReferencesHidden(string text) =>
        Table.Fields.Where(f => _s.FieldAccessFor(Table.Id, f.Id) == FieldAccess.Hidden).Any(f => text.Contains(f.Name, StringComparison.OrdinalIgnoreCase) || text.Contains(f.Id, StringComparison.OrdinalIgnoreCase));

    /// <summary>A condition may only reference fields the user can see.</summary>
    public bool ConditionAllowed(ConditionNode? n)
    {
        if (n is null) return true;
        return n.Kind switch
        {
            ConditionKind.Comparison => (n.Field is null || Visible(n.Field) || Table.Field(n.Field) is null) && (n.RightKind != OperandKind.Field || Visible(n.Value)),
            ConditionKind.Expression => !ReferencesHidden(n.Expression ?? ""),
            _ => n.Children.All(ConditionAllowed)
        };
    }

    private void Add(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _index.ContainsKey(path)) return;
        // Legacy report conversion preserves column paths. Resolve synthetic paths only against
        // that saved report, never against operation ids supplied by a personal layout.
        if (path.StartsWith("@op:", StringComparison.Ordinal))
        {
            var report = _sys.Context.Design.Report(_l.Data.ReportId);
            if (report == null || report.TableId != Table.Id || !_s.CanRunReport(report.Id))
                throw new PermissionDeniedException("التقرير المرتبط غير متاح.");
            if (_projections.Count >= 8 || report.Columns.FirstOrDefault(c => c.Path == path)?.Operation is not { } binding)
                throw new HudHudException(ErrorCategory.Validation, "راجع ربط عمود العملية في التقرير الأصلي.");
            _projections.Add(path, _sys.Operations.BindRow(_s, Table, binding));
        }
        var field = ReportDataBuilder.ResolveField(_sys, Table, path);
        var allowed = Visible(path) || path == SystemColumns.Id;
        if (!allowed) Notes.Add($"الحقل «{field?.DisplayName ?? path}» محجوب عنك ولن يظهر في التقرير.");
        _index[path] = Columns.Count;
        Columns.Add(new ResolvedColumn { Path = path, Field = field, Header = HeaderOf(path, field), Allowed = allowed });
    }

    private string HeaderOf(string path, FieldDef? f)
    {
        if (path == SystemColumns.Id) return "الرقم";
        if (path.StartsWith('=')) return path[1..];
        if (path.Contains('.') && Table.Field(path.Split('.')[0]) is { } rel && f is not null) return $"{rel.DisplayName} ← {f.DisplayName}";
        return f?.DisplayName ?? path;
    }

    /// <summary>Every data path a layout refers to (tables, field elements, tokens, charts, images).</summary>
    public static IEnumerable<string> CollectPaths(ReportLayout l)
    {
        foreach (var e in l.AllElements)
        {
            if (e.Table is { } t) foreach (var c in t.Columns.Where(c => c.Visible)) yield return c.Path;
            if (!string.IsNullOrWhiteSpace(e.Binding)) yield return e.Binding!;
            if (e.Chart is { } ch)
            {
                if (!string.IsNullOrWhiteSpace(ch.Category)) yield return ch.Category!;
                if (!string.IsNullOrWhiteSpace(ch.Value)) yield return ch.Value!;
                if (!string.IsNullOrWhiteSpace(ch.Value2)) yield return ch.Value2!;
            }
            foreach (var tk in Tokens.Parse(e.Text))
                if (tk.Arg is { Length: > 0 } a && tk.Name is "field" or "f" or "sum" or "avg" or "min" or "max" or "count" or "countd") yield return a;
        }
    }

    /// <summary>Streams permitted rows in final order. Cancellation is checked between rows and batches.</summary>
    public IEnumerable<LayoutRow> Stream(CancellationToken ct, Action<long>? progress = null)
    {
        var max = Math.Clamp(_l.Data.MaxRows <= 0 ? ReportDataBuilder.MaxRows : _l.Data.MaxRows, 1, 2_000_000);
        long n = 0;
        if (DatabaseOrder)
        {
            var order = GroupPaths.Select((p, i) => new SortSpec { Path = p, Descending = _l.Data.Groups.FirstOrDefault(g => g.Path == p)?.Descending ?? false }).Concat(Sort).ToList();
            var offset = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var take = (int)Math.Min(BatchSize, max - n + 1);
                var batch = _sys.Records.List(_s, Query(order, take, offset)).Rows;
                foreach (var rec in batch)
                {
                    if (n >= max) { Truncated = true; yield break; }
                    ct.ThrowIfCancellationRequested();
                    yield return Row(rec, ++n);
                }
                progress?.Invoke(n);
                if (batch.Count < take) yield break;
                offset += batch.Count;
            }
        }
        else
        {
            Notes.Add("التجميع/الترتيب يستخدم حقلاً مرتبطاً أو تعبيراً: تُقرأ السجلات ثم تُرتَّب في الذاكرة (حتى الحد الأقصى للسجلات).");
            var all = _sys.Records.List(_s, Query([], max + 1, 0)).Rows;
            if (all.Count > max) { Truncated = true; all.RemoveRange(max, all.Count - max); }
            var rows = all.Select(r => Row(r, 0)).ToList();
            IOrderedEnumerable<LayoutRow>? ordered = null;
            var keys = GroupPaths.Select(p => (Path: p, Desc: _l.Data.Groups.FirstOrDefault(g => g.Path == p)?.Descending ?? false)).Concat(Sort.Select(x => (x.Path, Desc: x.Descending))).ToList();
            foreach (var (path, desc) in keys)
            {
                var i = IndexOf(path);
                Func<LayoutRow, object?> sel = r => i < 0 ? null : r.Raw[i];
                var cmp = Comparer<object?>.Create((a, b) => Values.Compare(a, b) ?? string.CompareOrdinal(Values.Text(a), Values.Text(b)));
                ordered = ordered is null ? (desc ? rows.OrderByDescending(sel, cmp) : rows.OrderBy(sel, cmp)) : (desc ? ordered.ThenByDescending(sel, cmp) : ordered.ThenBy(sel, cmp));
            }
            foreach (var r in ordered ?? (IEnumerable<LayoutRow>)rows)
            {
                ct.ThrowIfCancellationRequested();
                n++;
                yield return new LayoutRow { Record = r.Record, Raw = r.Raw, Text = r.Text, Number = n };
                if (n % BatchSize == 0) progress?.Invoke(n);
            }
            progress?.Invoke(n);
        }
    }

    private RecordQuery Query(List<SortSpec> sort, int limit, int offset) => new()
    {
        Table = Table, Filter = Filter, UserFilter = UserFilter, Sort = sort, IncludeArchived = _l.Data.IncludeArchived, IncludeDrafts = false,
        Limit = limit, Offset = offset
    };

    private LayoutRow Row(Dictionary<string, object?> rec, long number)
    {
        var raw = new object?[Columns.Count]; var text = new string[Columns.Count];
        for (var i = 0; i < Columns.Count; i++)
        {
            var c = Columns[i];
            if (!c.Allowed) { text[i] = ""; continue; }
            if (_projections.TryGetValue(c.Path, out var projection))
            {
                raw[i] = projection.Evaluate(rec);
                text[i] = Values.Text(raw[i]);
                continue;
            }
            if (c.IsImage || c.Field?.Type == FieldType.File) { raw[i] = rec.GetValueOrDefault(c.Field!.Name); text[i] = Values.IsEmpty(raw[i]) ? "" : (c.Field.Type == FieldType.Signature ? "✍" : "📎"); continue; }
            var (t, r) = ReportDataBuilder.Cell(_sys, _s, Table, rec, c.Path, c.Field, _lookupCache);
            raw[i] = r;
            // direct fields are re-formatted with the layout's own date/number settings; relations/expressions keep their display text
            text[i] = IsPlainPath(c.Path) && c.Field is { } f && f.Type is not (FieldType.Relation or FieldType.Secret) && Run is not null ? SafeFormat.Value(r, f, null, Run) : t;
        }
        if (_lookupCache.Count > 50_000) _lookupCache.Clear();
        return new LayoutRow { Record = rec, Raw = raw, Text = text, Number = number };
    }

    public Core.Expressions.IExpressionScope Scope(LayoutRow? row) =>
        row is null ? new DictionaryScope(Run.Parameters.Select(kv => new KeyValuePair<string, object?>(kv.Key, kv.Value)), userName: _s.UserName, roles: _s.RoleNames)
                    : RulesEngine.Scope(Table, row.Record, _s);

    /// <summary>Opens an image stored in an Image/Signature field through the attachment authorization point.</summary>
    public byte[]? FieldImage(object? attachmentId, out string? denied)
    {
        denied = null;
        var id = Values.Text(attachmentId);
        if (string.IsNullOrWhiteSpace(id)) return null;
        var info = _sys.Attachments.Get(id);
        if (info is null) return null;
        if (!_sys.Attachments.CanRead(_s, info)) { denied = "لا تملك صلاحية عرض هذه الصورة."; return null; }
        try
        {
            var path = _sys.Attachments.Open(_s, id);
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > 15 * 1024 * 1024) return null;
            var bytes = File.ReadAllBytes(path);
            return ResourceStore.IsSupportedImage(bytes) ? bytes : null;
        }
        catch (HudHudException ex) { denied = ex.UserMessage; return null; }
    }
}
