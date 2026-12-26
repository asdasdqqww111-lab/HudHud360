using System.Text.Json;
using System.Text.RegularExpressions;
using HudHud360.Core.Common;
using HudHud360.Office.Documents;
using HudHud360.Office.Sheets;
using UserSession = HudHud360.Security.UserSession;

namespace HudHud360.Engines.Documents;

public enum OfficeKind { Sheet, Document }
public sealed record OfficeFileInfo(string Id, string Name, OfficeKind Kind, DateTime ModifiedUtc, long Size);

/// <summary>
/// Spreadsheets and documents of one system, stored under {system}/Office (included in backups, exports and copies).
/// Permissions are enforced here (service layer): "office:view" to list/open, "office:edit" to save/rename/delete.
/// Writes are atomic (temp file + replace); every change is audited.
/// </summary>
public sealed partial class OfficeService(System.SystemContext ctx, System.AuditService audit)
{
    private const string View = UserSession.ActionKeys.OfficeView, Edit = UserSession.ActionKeys.OfficeEdit;
    private readonly object _lock = new();
    private string Folder => ctx.Paths.Office;
    private string IndexFile => Path.Combine(Folder, "index.json");

    [GeneratedRegex("^[a-f0-9]{32}$")] private static partial Regex IdRx();

    private sealed record Entry(string Name, OfficeKind Kind);

    private Dictionary<string, Entry> Index()
    {
        if (!File.Exists(IndexFile)) return [];
        try { return JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(IndexFile)) ?? []; }
        catch (JsonException ex) { throw new HudHudException(ErrorCategory.Integrity, "فهرس المستندات تالف.", ex); }
    }

    private void SaveIndex(Dictionary<string, Entry> idx) => AtomicWrite(IndexFile, JsonSerializer.Serialize(idx));

    private static void AtomicWrite(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    private string FileOf(string id, OfficeKind kind)
    {
        if (!IdRx().IsMatch(id)) throw new HudHudException(ErrorCategory.Validation, "معرّف ملف غير صالح.");
        return Path.Combine(Folder, id + (kind == OfficeKind.Sheet ? ".hhsheet.json" : ".hhdoc.json"));
    }

    public List<OfficeFileInfo> List(UserSession s) =>ctx.Invoke("office",s,()=>ListCore(s));
    private List<OfficeFileInfo> ListCore(UserSession s)
    {
        s.DemandAction(View, "عرض المستندات والجداول");
        lock (_lock)
            return Index().Select(kv =>
            {
                var f = new FileInfo(FileOf(kv.Key, kv.Value.Kind));
                return new OfficeFileInfo(kv.Key, kv.Value.Name, kv.Value.Kind, f.Exists ? f.LastWriteTimeUtc : DateTime.MinValue, f.Exists ? f.Length : 0);
            }).OrderByDescending(f => f.ModifiedUtc).ToList();
    }

    public Workbook OpenSheet(UserSession s, string id) =>ctx.Invoke("office",s,()=>ReadSheet(s,id));
    private Workbook ReadSheet(UserSession s, string id)
    {
        s.DemandAction(View, "عرض المستندات والجداول");
        return WorkbookIO.FromJson(Read(id, OfficeKind.Sheet));
    }

    public DocModel OpenDocument(UserSession s, string id) =>ctx.Invoke("office",s,()=>ReadDocument(s,id));
    private DocModel ReadDocument(UserSession s, string id)
    {
        s.DemandAction(View, "عرض المستندات والجداول");
        return DocModel.FromJson(Read(id, OfficeKind.Document));
    }

    private string Read(string id, OfficeKind kind)
    {
        var path = FileOf(id, kind);
        if (!File.Exists(path)) throw new HudHudException(ErrorCategory.NotFound, "الملف غير موجود.");
        return File.ReadAllText(path);
    }

    public string SaveSheet(UserSession s, string? id, string name, Workbook wb) => ctx.Invoke("office",s,()=>Save(s, id, name, OfficeKind.Sheet, WorkbookIO.ToJson(wb)));
    public string SaveDocument(UserSession s, string? id, string name, DocModel doc) => ctx.Invoke("office",s,()=>Save(s, id, name, OfficeKind.Document, doc.ToJson()));

    private string Save(UserSession s, string? id, string name, OfficeKind kind, string json)
    {
        s.DemandAction(Edit, "تعديل المستندات والجداول");
        name = string.IsNullOrWhiteSpace(name) ? (kind == OfficeKind.Sheet ? "جدول بلا عنوان" : "مستند بلا عنوان") : name.Trim();
        if (name.Length > 200) throw new HudHudException(ErrorCategory.Validation, "الاسم طويل جداً.");
        lock (_lock)
        {
            var idx = Index();
            var isNew = id is null;
            id ??= Domain.Ids.New();
            if (!isNew && idx.TryGetValue(id, out var existing) && existing.Kind != kind) throw new HudHudException(ErrorCategory.Conflict, "نوع الملف لا يطابق.");
            AtomicWrite(FileOf(id, kind), json);
            idx[id] = new Entry(name, kind);
            SaveIndex(idx);
            audit.Write(s, isNew ? "إنشاء مستند" : "حفظ مستند", newValues: new { id, name, kind = kind.ToString(), bytes = json.Length }, source: "المستندات والجداول");
            return id;
        }
    }

    public void Rename(UserSession s, string id, string name)
    {
        s.DemandAction(Edit, "تعديل المستندات والجداول");
        lock (_lock)
        {
            var idx = Index();
            if (!idx.TryGetValue(id, out var e)) throw new HudHudException(ErrorCategory.NotFound, "الملف غير موجود.");
            idx[id] = e with { Name = string.IsNullOrWhiteSpace(name) ? e.Name : name.Trim() };
            SaveIndex(idx);
            audit.Write(s, "إعادة تسمية مستند", newValues: new { id, from = e.Name, to = idx[id].Name }, source: "المستندات والجداول");
        }
    }

    public void Delete(UserSession s, string id)
    {
        s.DemandAction(Edit, "تعديل المستندات والجداول");
        lock (_lock)
        {
            var idx = Index();
            if (!idx.Remove(id, out var e)) return;
            var path = FileOf(id, e.Kind);
            if (File.Exists(path)) File.Delete(path);
            SaveIndex(idx);
            audit.Write(s, "حذف مستند", newValues: new { id, e.Name, kind = e.Kind.ToString() }, source: "المستندات والجداول");
        }
    }
}
