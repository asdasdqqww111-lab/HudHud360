using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Core.Validation;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines;
using HudHud360.Engines.Operations;
using HudHud360.Engines.Rules;
using HudHud360.Security;

namespace HudHud360.Reporting;

public sealed class ReportColumnInfo
{
    public string Header { get; init; } = "";
    public string Path { get; init; } = "";
    public FieldDef? Field { get; init; }
    public AggregateKind Aggregate { get; init; }
    public double Width { get; init; } = 1;
    internal ComplexOperationsEngine.Projection? Projection { get; init; }
    public bool Numeric => Projection != null || Field is not null && FieldTypeInfo.IsNumeric(Field.Type) && Field.Type is not (FieldType.Rating or FieldType.Duration) || Path.StartsWith('=');
}

public sealed class ReportGroup
{
    public string? Key { get; init; }
    public List<string[]> Rows { get; } = [];
    public List<object?[]> Raw { get; } = [];
    public string?[] Totals { get; set; } = [];
}

/// <summary>Fully resolved, permission-filtered report content ready for rendering (PDF/XLSX/CSV/print).</summary>
public sealed class ReportData
{
    public string Title { get; init; } = "";
    public string? Subtitle { get; init; }
    public string SystemName { get; init; } = "";
    public string? LogoPath { get; init; }
    public string? HeaderText { get; init; }
    public string? FooterText { get; init; }
    public bool Landscape { get; init; }
    public bool RightToLeft { get; init; } = true;
    public bool ShowPageNumbers { get; init; } = true;
    public bool ShowPrintDate { get; init; } = true;
    public string? FilterDescription { get; init; }
    public string PrintedBy { get; init; } = "";
    public List<ReportColumnInfo> Columns { get; } = [];
    public List<ReportGroup> Groups { get; } = [];
    public string?[] GrandTotals { get; set; } = [];
    public List<string> Signatures { get; } = [];
    public int RowCount => Groups.Sum(g => g.Rows.Count);
}

public static class ReportDataBuilder
{
    public const int MaxRows = 100_000;

    public static ReportData Build(SystemServices sys, UserSession s, ReportDef r, ConditionNode? extraFilter = null, bool exporting = false) =>
        sys.BuildReport(s,()=>BuildCore(sys,s,r,extraFilter,exporting));
    private static ReportData BuildCore(SystemServices sys, UserSession s, ReportDef r, ConditionNode? extraFilter, bool exporting)
    {
        if (!s.CanRunReport(r.Id)) throw s.Deny($"لا تملك صلاحية تشغيل التقرير «{r}».");
        var t = sys.Records.Table(r.TableId);
        s.Demand(t.Id, exporting ? TablePermission.Export : TablePermission.Print, t.ToString());
        var filter = Combine(r.Filter, extraFilter);
        var data = new ReportData
        {
            Title = r.Title, Subtitle = r.Subtitle, SystemName = sys.Context.Info.Name, HeaderText = r.HeaderText, FooterText = r.FooterText, Landscape = r.Landscape,
            RightToLeft = r.RightToLeft, ShowPageNumbers = r.ShowPageNumbers, ShowPrintDate = r.ShowPrintDate, PrintedBy = s.User.ToString(),
            LogoPath = r.ShowLogo && File.Exists(sys.Context.Paths.Logo) ? sys.Context.Paths.Logo : null,
            FilterDescription = filter is null || filter.IsEmptyGroup ? null : ConditionEvaluator.Describe(filter, n => t.Field(n)?.DisplayName ?? n)
        };
        data.Signatures.AddRange(r.Signatures);
        if(r.QueryId is {} queryId)
        {
            var q=sys.Context.Design.Queries.FirstOrDefault(x=>x.Id==queryId) ?? throw new HudHudException(ErrorCategory.NotFound,"الاستعلام المرتبط بالتقرير غير موجود. احفظ مصدر البيانات أولاً.");
            if(q.TableId!=t.Id) throw new HudHudException(ErrorCategory.Validation,"تغيّر الجدول الأساسي للاستعلام. أعد ربط التقرير.");
            if(filter is { IsEmptyGroup:false }) throw new HudHudException(ErrorCategory.Validation,"اضبط تصفية هذا التقرير داخل الاستعلام المرتبط.");
            sys.Queries.DemandOutput(s,q,exporting);
            var result=sys.Queries.Run(s,q);
            if(result.Truncated) throw new HudHudException(ErrorCategory.Validation,"تتجاوز النتائج حد الاستعلام. ارفع الحد أو ضيّق التصفية لمنع إصدار تقرير ناقص.");
            for(int i=0;i<result.Captions.Count;i++) data.Columns.Add(new ReportColumnInfo{ Header=result.Captions[i],Path="query:"+i });
            var group=new ReportGroup(); data.Groups.Add(group);
            foreach(var row in result.Rows) { group.Raw.Add(row); group.Rows.Add(row.Select(x=>Values.Text(x)).ToArray()); }
            group.Totals=Totals(data.Columns,group.Raw,sys.Context.Display);
            sys.Audit.Write(s,"تشغيل تقرير استعلام",t.Id,t.Name,newValues:new {Report=r.Title,Query=q.Name,Rows=data.RowCount},source:"التقارير");
            return data;
        }
        var columns = r.Columns.Count > 0 ? r.Columns : DefaultColumns(t);
        if (columns.Count(c => c.Operation != null) > 8) throw new HudHudException(ErrorCategory.Validation, "الحد الأقصى ثمانية أعمدة عمليات.");
        int? rowLimit = null;
        foreach (var c in columns)
        {
            var projection = c.Operation == null ? null : sys.Operations.BindRow(s, t, c.Operation);
            if (projection != null) rowLimit = Math.Min(rowLimit ?? MaxRows, projection.MaxRows);
            var field = projection == null ? ResolveField(sys, t, c.Path) : null;
            if (field is { } f && s.FieldAccessFor(t.Id, f.Id) == FieldAccess.Hidden && !c.Path.Contains('.')) continue;
            data.Columns.Add(new ReportColumnInfo { Header = c.Header ?? c.Operation?.Output ?? field?.DisplayName ?? c.Path, Projection = projection, Path = c.Path, Field = field, Aggregate = c.Aggregate, Width = c.Width <= 0 ? 1 : c.Width });
        }
        var rows = sys.Records.List(s, new RecordQuery { Table = t, Filter = filter, Sort = r.Sort, IncludeArchived = r.IncludeArchived, IncludeDrafts = false, Limit = rowLimit + 1 }).Rows;
        if (rows.Count > rowLimit) throw new HudHudException(ErrorCategory.Validation, "صفوف التقرير تتجاوز حد العملية؛ ضيّق نطاق التقرير.");
        var lookupCache = new Dictionary<(string, long), Dictionary<string, object?>?>();
        var groupCol = r.GroupBy is null ? null : ResolveField(sys, t, r.GroupBy);
        var groups = new Dictionary<string, ReportGroup>();
        foreach (var row in rows)
        {
            var key = r.GroupBy is null ? "" : Cell(sys, s, t, row, r.GroupBy, groupCol, lookupCache).Text;
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = new ReportGroup { Key = r.GroupBy is null ? null : (string.IsNullOrEmpty(key) ? "(بدون قيمة)" : key) };
            var texts = new string[data.Columns.Count]; var raws = new object?[data.Columns.Count];
            for (var i = 0; i < data.Columns.Count; i++)
            {
                if (data.Columns[i].Projection is { } projection)
                {
                    raws[i] = projection.Evaluate(row);
                    texts[i] = Values.Text(raws[i]);
                    continue;
                }
                var (text, raw) = Cell(sys, s, t, row, data.Columns[i].Path, data.Columns[i].Field, lookupCache);
                texts[i] = text; raws[i] = raw;
            }
            g.Rows.Add(texts); g.Raw.Add(raws);
        }
        data.Groups.AddRange(groups.Values);
        if (data.Groups.Count == 0) data.Groups.Add(new ReportGroup());
        foreach (var g in data.Groups) g.Totals = Totals(data.Columns, g.Raw, sys.Context.Display);
        if (r.ShowGrandTotals && data.Columns.Any(c => c.Aggregate != AggregateKind.None)) data.GrandTotals = Totals(data.Columns, disp: sys.Context.Display, raws: data.Groups.SelectMany(g => g.Raw).ToList());
        sys.Audit.Write(s, "تشغيل تقرير", t.Id, t.Name, newValues: new { Report = r.Title, Rows = data.RowCount }, source: "التقارير");
        return data;
    }

    /// <summary>Builds report-like data for a plain table export (all visible fields).</summary>
    public static ReportData ForTable(SystemServices sys, UserSession s, TableDef t, ConditionNode? filter, string? search, ConditionNode? userFilter = null) =>
        sys.BuildReport(s,()=>TableCore(sys,s,t,filter,search,userFilter));
    private static ReportData TableCore(SystemServices sys, UserSession s, TableDef t, ConditionNode? filter, string? search, ConditionNode? userFilter)
    {
        s.Demand(t.Id, TablePermission.Export, t.ToString());
        var r = new ReportDef { Id = "table:" + t.Id, Title = t.DisplayName, TableId = t.Id, Filter = filter, ShowGrandTotals = false, Columns = DefaultColumns(t, includeAll: true) };
        var rows = sys.Records.List(s, new RecordQuery { Table = t, Filter = filter, UserFilter = userFilter, SearchText = search, IncludeDrafts = false, Limit = null }).Rows;
        var data = new ReportData { Title = t.DisplayName, SystemName = sys.Context.Info.Name, PrintedBy = s.User.ToString(), Landscape = r.Columns.Count > 6, LogoPath = File.Exists(sys.Context.Paths.Logo) ? sys.Context.Paths.Logo : null };
        data.Columns.Add(new ReportColumnInfo { Header = "الرقم", Path = SystemColumns.Id, Width = 0.5 });
        foreach (var c in r.Columns)
        {
            var f = t.Field(c.Path)!;
            if (s.FieldAccessFor(t.Id, f.Id) == FieldAccess.Hidden) continue;
            data.Columns.Add(new ReportColumnInfo { Header = f.DisplayName, Path = f.Name, Field = f });
        }
        var g = new ReportGroup();
        var cache = new Dictionary<(string, long), Dictionary<string, object?>?>();
        foreach (var row in rows)
        {
            var texts = new string[data.Columns.Count]; var raws = new object?[data.Columns.Count];
            for (var i = 0; i < data.Columns.Count; i++) (texts[i], raws[i]) = Cell(sys, s, t, row, data.Columns[i].Path, data.Columns[i].Field, cache);
            g.Rows.Add(texts); g.Raw.Add(raws);
        }
        data.Groups.Add(g);
        sys.Audit.Write(s, "تصدير بيانات", t.Id, t.Name, newValues: new { Rows = g.Rows.Count }, source: "التصدير");
        return data;
    }

    public static List<ReportColumn> DefaultColumns(TableDef t, bool includeAll = false) =>
        t.OrderedFields.Where(f => includeAll ? f.Type is not FieldType.Signature : !f.Settings.OmitDefaultReport && f.Type is not (FieldType.Secret or FieldType.Signature or FieldType.Image or FieldType.File or FieldType.RichText or FieldType.LongText))
            .Take(includeAll ? 60 : 8).Select(f => new ReportColumn { Path = f.Name, Header = f.DisplayName }).ToList();

    internal static ConditionNode? Combine(ConditionNode? a, ConditionNode? b)
    {
        if (a is null || a.IsEmptyGroup) return b;
        if (b is null || b.IsEmptyGroup) return a;
        return ConditionNode.All(a, b);
    }

    internal static FieldDef? ResolveField(SystemServices sys, TableDef t, string path)
    {
        if (path.StartsWith('=')) return null;
        var parts = path.Split('.', 2);
        var f = t.Field(parts[0]);
        if (parts.Length == 1 || f is null) return f;
        return sys.Context.Design.Table(f.Settings.RelationTableId)?.Field(parts[1]);
    }

    internal static (string Text, object? Raw) Cell(SystemServices sys, UserSession s, TableDef t, Dictionary<string, object?> row, string path, FieldDef? field,
        Dictionary<(string, long), Dictionary<string, object?>?> cache)
    {
        if (path == SystemColumns.Id) return (Values.Text(row.GetValueOrDefault(SystemColumns.Id)), row.GetValueOrDefault(SystemColumns.Id));
        if (path.StartsWith('='))
        {
            try
            {
                var v = ExpressionEvaluator.Evaluate(path[1..], RulesEngine.Scope(t, row, s));
                return (Values.Text(v), v);
            }
            catch (Exception ex) when (ex is HudHudException or FormatException or InvalidOperationException or ArgumentException) { return ("#خطأ", null); }
        }
        var parts = path.Split('.', 2);
        var f = t.Field(parts[0]);
        if (f is null) return ("", null);
        if (parts.Length == 2)
        {
            var target = sys.Context.Design.Table(f.Settings.RelationTableId);
            if (target is null || !Values.TryNumber(row.GetValueOrDefault(f.Name), out var idd)) return ("", null);
            if (!s.Can(target.Id, TablePermission.View)) return ("•••", null);
            var key = (target.Id, (long)idd);
            if (!cache.TryGetValue(key, out var rec)) cache[key] = rec = sys.Records.Get(s, target, (long)idd);
            var tf = target.Field(parts[1]);
            if (rec is null || tf is null || s.FieldAccessFor(target.Id, tf.Id) == FieldAccess.Hidden) return ("", null);
            var v = rec.GetValueOrDefault(tf.Name);
            return (tf.Type == FieldType.Relation ? Values.Text(rec.GetValueOrDefault(tf.Name + RecordRepository.DisplaySuffix) ?? v) : FieldValues.Display(tf, v, sys.Context.Display), v);
        }
        var value = row.GetValueOrDefault(f.Name);
        if (f.Type == FieldType.Relation) return (Values.Text(row.GetValueOrDefault(f.Name + RecordRepository.DisplaySuffix) ?? value), value);
        if (f.Type is FieldType.Image or FieldType.File) return (Values.IsEmpty(value) ? "" : "📎 مرفق", value);
        return (FieldValues.Display(f, value, sys.Context.Display), value);
    }

    private static string?[] Totals(List<ReportColumnInfo> cols, List<object?[]> raws, Core.Validation.DisplayOptions? disp = null)
    {
        var res = new string?[cols.Count];
        for (var i = 0; i < cols.Count; i++)
        {
            var agg = cols[i].Aggregate;
            if (agg == AggregateKind.None) continue;
            var vals = raws.Select(r => r[i]).ToList();
            var nums = vals.Where(v => Values.TryNumber(v, out _)).Select(Values.Number).ToList();
            decimal? result = agg switch
            {
                AggregateKind.Count => vals.Count(v => !Values.IsEmpty(v)),
                AggregateKind.CountDistinct => vals.Where(v => !Values.IsEmpty(v)).Select(Values.Text).Distinct().Count(),
                AggregateKind.Sum => nums.Sum(),
                AggregateKind.Average => nums.Count == 0 ? null : Math.Round(nums.Average(), 2),
                AggregateKind.Min => nums.Count == 0 ? null : nums.Min(),
                AggregateKind.Max => nums.Count == 0 ? null : nums.Max(),
                _ => null
            };
            var label = agg switch { AggregateKind.Sum => "المجموع", AggregateKind.Average => "المتوسط", AggregateKind.Count => "العدد", AggregateKind.CountDistinct => "عدد القيم المختلفة", AggregateKind.Min => "الأدنى", AggregateKind.Max => "الأعلى", _ => "" };
            var f = cols[i].Field;
            var text = result is null ? "—" : f is not null && agg is not (AggregateKind.Count or AggregateKind.CountDistinct) ? FieldValues.Display(f, result, disp) : result.Value.ToString(cols[i].Projection != null ? "#,0.##########" : "N0");
            res[i] = $"{label}: {text}";
        }
        return res;
    }
}
