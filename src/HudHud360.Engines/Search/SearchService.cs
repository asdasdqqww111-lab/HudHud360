using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Security;

namespace HudHud360.Engines.Search;

public sealed record SearchHit(string Kind, string? TableId, string Source, long? RecordId, string Title, string? Snippet, string? AttachmentId = null, long? TaskId = null);

/// <summary>Definition built by the visual query builder. Never contains raw SQL.</summary>
public sealed class VisualQuery
{
    public string TableId { get; set; } = "";
    public ConditionNode? Filter { get; set; }
    public string? SearchText { get; set; }
    public List<SortSpec> Sort { get; set; } = [];
    public List<ReportColumn> Columns { get; set; } = [];
    public bool IncludeArchived { get; set; }
    public int Limit { get; set; } = 500;
    public string? GroupByField { get; set; }
    public AggregateKind Aggregate { get; set; } = AggregateKind.None;
    public string? AggregateField { get; set; }
}

public sealed class SavedSearch
{
    public string Id { get; set; } = "";
    public string? UserId { get; set; }
    public string? TableId { get; set; }
    public string Name { get; set; } = "";
    public string Json { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public bool IsShared => UserId is null;
    public VisualQuery Query => Core.Common.Json.Deserialize<VisualQuery>(Json);
}

/// <summary>Global search, visual queries and saved searches. All reads go through RecordService (permission-aware).</summary>
public sealed class SearchService(SystemServices sys)
{
    public List<SearchHit> Global(UserSession s, string text, int perTable = 20, bool includeArchived = false) =>
        sys.Engine.Invoke("search",s,()=>GlobalCore(s,text,Math.Clamp(perTable,1,200),includeArchived));
    public Task<List<SearchHit>> GlobalAsync(UserSession s,string text,CancellationToken ct=default) =>
        sys.Engine.InvokeAsync("search",s,async ()=>
        {
            using var token=CancellationTokenSource.CreateLinkedTokenSource(ct,sys.Engine.Shutdown);
            var hits=await Task.Run(()=>GlobalCore(s,text,20,false,token.Token),token.Token).ConfigureAwait(false);
            token.Token.ThrowIfCancellationRequested();s.DemandSystem(sys.Context.Info.SystemId);return hits;
        });
    private List<SearchHit> GlobalCore(UserSession s, string text, int perTable, bool includeArchived,CancellationToken ct=default)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrWhiteSpace(text)) return hits;
        text = text.Trim();
        foreach (var t in sys.Context.Design.Tables.Where(t => !t.IsJunction && s.Can(t.Id, TablePermission.View) && s.Can(t.Id, TablePermission.Search)))
        {
            ct.ThrowIfCancellationRequested();
            var searchable = t.Fields.Where(f => !f.Settings.ExcludeSearch && FieldTypeInfo.IsSearchable(f.Type) && s.FieldAccessFor(t.Id, f.Id) != FieldAccess.Hidden).ToList();
            if (searchable.Count == 0) continue;
            var rows = sys.Records.List(s, new RecordQuery { Table = t, SearchText = text, Limit = perTable, IncludeArchived = includeArchived, IncludeLookups = false }).Rows;
            foreach (var r in rows)
            {
                var title = t.DisplayField is { } df ? Core.Expressions.Values.Text(r.GetValueOrDefault(df.Name)) : "";
                var matched = searchable.Select(f => (f, v: Core.Expressions.Values.Text(r.GetValueOrDefault(f.Name))))
                    .FirstOrDefault(x => x.v.Contains(text, StringComparison.CurrentCultureIgnoreCase));
                var id = Convert.ToInt64(r[SystemColumns.Id]);
                hits.Add(new SearchHit("record", t.Id, t.DisplayName, id, string.IsNullOrWhiteSpace(title) ? $"#{id}" : title,
                    matched.f is null ? null : $"{matched.f.DisplayName}: {Snip(matched.v, text)}"));
            }
        }
        ct.ThrowIfCancellationRequested();
        foreach (var a in sys.Attachments.Search(s, text, perTable))
            hits.Add(new SearchHit("attachment", a.TableId, "المرفقات", a.RecordId, a.FileName, a.SizeText, AttachmentId: a.Id));
        ct.ThrowIfCancellationRequested();
        foreach (var task in sys.Tasks.List(s, Tasks.TaskListFilter.All, text).Take(perTable))
            hits.Add(new SearchHit("task", task.TableId, "المهام", task.RecordId, task.Title, task.Status, TaskId: task.Id));
        return hits;
    }

    private static string Snip(string value, string term)
    {
        var i = value.IndexOf(term, StringComparison.CurrentCultureIgnoreCase);
        if (value.Length <= 80) return value;
        var start = Math.Max(0, i - 30);
        return (start > 0 ? "…" : "") + value.Substring(start, Math.Min(80, value.Length - start)) + (start + 80 < value.Length ? "…" : "");
    }

    public PagedResult Run(UserSession s, VisualQuery q, int offset = 0)
    {
        var t = sys.Records.Table(q.TableId);
        Validate(t, q);
        return sys.Records.List(s, new RecordQuery
        {
            Table = t, Filter = q.Filter, SearchText = q.SearchText, Sort = q.Sort, IncludeArchived = q.IncludeArchived,
            Limit = Math.Clamp(q.Limit, 1, 100000), Offset = offset
        });
    }

    public List<GroupValue> RunAggregate(UserSession s, VisualQuery q)
    {
        var t = sys.Records.Table(q.TableId);
        Validate(t, q);
        return sys.Records.Aggregate(s, t, q.Aggregate == AggregateKind.None ? AggregateKind.Count : q.Aggregate, q.AggregateField, q.GroupByField, null, q.Filter, 200);
    }

    /// <summary>Checks that every referenced field exists (the SQL builder additionally validates and parameterizes).</summary>
    public static void Validate(TableDef t, VisualQuery q)
    {
        static IEnumerable<string> Fields(ConditionNode? n) => n is null ? [] :
            (n.Kind == ConditionKind.Comparison && n.Field is not null ? [n.Field] : Array.Empty<string>()).Concat(n.Children.SelectMany(Fields));
        foreach (var f in Fields(q.Filter).Concat(q.Sort.Select(x => x.Path)))
        {
            var root = f.Split('.')[0];
            if (t.Field(root) is null && !SystemColumns.All.Contains(root))
                throw new HudHudException(ErrorCategory.Validation, $"الحقل «{f}» غير موجود في الجدول «{t}».");
        }
    }

    public List<SavedSearch> Saved(UserSession s, string? tableId = null)
    {
        using var c = sys.Context.Db.Open();
        return c.Query<SavedSearch>("SELECT id AS Id, user_id AS UserId, table_id AS TableId, name AS Name, json AS Json, created_at AS CreatedAt FROM _hh_saved_searches WHERE (user_id IS NULL OR user_id = @u) AND (@t IS NULL OR table_id = @t) ORDER BY name",
            new { u = s.User.Id, t = tableId }).Where(x => x.TableId is null || s.Can(x.TableId, TablePermission.View)).ToList();
    }

    public SavedSearch Save(UserSession s, string name, VisualQuery q, bool shared = false)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new HudHudException(ErrorCategory.Validation, "اسم البحث مطلوب.");
        if (shared) s.Demand(SystemPermission.Design);
        Validate(sys.Records.Table(q.TableId), q);
        var item = new SavedSearch { Id = Domain.Ids.New(), UserId = shared ? null : s.User.Id, TableId = q.TableId, Name = name.Trim(), Json = Json.Serialize(q, false), CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
        using var c = sys.Context.Db.Open();
        c.Execute("INSERT INTO _hh_saved_searches(id, user_id, table_id, name, json, created_at) VALUES (@Id, @UserId, @TableId, @Name, @Json, @CreatedAt)", item);
        return item;
    }

    public void DeleteSaved(UserSession s, string id)
    {
        using var c = sys.Context.Db.Open();
        var owner = c.QueryFirstOrDefault<(string? UserId, string Name)?>("SELECT user_id, name FROM _hh_saved_searches WHERE id = @id", new { id })
            ?? throw new HudHudException(ErrorCategory.NotFound, "البحث المحفوظ غير موجود.");
        if (owner.UserId != s.User.Id) s.Demand(SystemPermission.Design);
        c.Execute("DELETE FROM _hh_saved_searches WHERE id = @id", new { id });
    }
}
