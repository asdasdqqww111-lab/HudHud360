using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;

namespace HudHud360.Engines.Design;

/// <summary>How a schema item changed between the published snapshot and the working design.</summary>
public enum SchemaChangeKind { Added, Modified, Deleted }

/// <summary>Diff risk: cosmetic (display-only) never blocks; destructive touches data shape; sensitive
/// covers type narrowing, required-tightening and deletions — explicit warning required before publish.</summary>
public enum SchemaChangeRisk { Cosmetic, Standard, Destructive, Sensitive }

/// <summary>One item-level change in a publish diff (Arabic summary, English identifier in parentheses).</summary>
public sealed record SchemaChange(
    SchemaChangeKind Kind,
    SchemaChangeRisk Risk,
    string AreaAr,
    string ItemName,
    string MessageAr,
    bool IsCosmetic);

/// <summary>Result of comparing the working design against the last published design.</summary>
public sealed class SchemaDiff
{
    public List<SchemaChange> Changes { get; } = [];
    public bool HasChanges => Changes.Count > 0;
    public bool HasDangerous => Changes.Any(c => c.Risk is SchemaChangeRisk.Destructive or SchemaChangeRisk.Sensitive);
    public bool AllCosmetic => Changes.Count > 0 && Changes.All(c => c.IsCosmetic);
    public int AddedCount => Changes.Count(c => c.Kind == SchemaChangeKind.Added);
    public int ModifiedCount => Changes.Count(c => c.Kind == SchemaChangeKind.Modified);
    public int DeletedCount => Changes.Count(c => c.Kind == SchemaChangeKind.Deleted);
}

/// <summary>
/// Pure comparison of two designs (tables, fields, relations, screens, forms) for the publish-diff dialog.
/// Identity is the stable <c>Id</c> first, then the physical <c>Name</c> (so a freshly rebuilt design with
/// the same names still diffs correctly). Field type changes and Required tightening are Sensitive;
/// deletions (table/field/relation/screen/form) are Destructive; display-only edits are Cosmetic.
/// No I/O, no UI — fully unit-testable.
/// </summary>
public static class SchemaDiffService
{
    public static SchemaDiff Compare(SystemDesign? before, SystemDesign? after) => CompareCore(before, after);

    public static SchemaDiff CompareCore(SystemDesign? before, SystemDesign? after)
    {
        var diff = new SchemaDiff();
        var b = before ?? new SystemDesign();
        var a = after ?? new SystemDesign();

        var baseTables = b.Tables.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var workTables = a.Tables.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var matchedWork = new HashSet<string>(StringComparer.Ordinal);

        foreach (var wt in a.Tables)
        {
            var bt = baseTables.Values.FirstOrDefault(t => string.Equals(t.Name, wt.Name, StringComparison.OrdinalIgnoreCase))
                     ?? (baseTables.TryGetValue(wt.Id, out var byId) ? byId : null);
            if (bt is null)
            {
                diff.Changes.Add(new(SchemaChangeKind.Added, SchemaChangeRisk.Standard, "الجداول", $"{wt.DisplayName} ({wt.Name})",
                    $"جدول جديد «{wt.DisplayName}» ({wt.Name}) بـ {wt.Fields.Count} حقل", false));
                continue;
            }
            matchedWork.Add(bt.Id);
            var cosmeticOnly = string.Equals(bt.DisplayName, wt.DisplayName, StringComparison.Ordinal)
                               && string.Equals(bt.Description ?? "", wt.Description ?? "", StringComparison.Ordinal)
                               && string.Equals(bt.Icon ?? "", wt.Icon ?? "", StringComparison.Ordinal);
            if (!cosmeticOnly)
                diff.Changes.Add(new(SchemaChangeKind.Modified, SchemaChangeRisk.Cosmetic, "الجداول", $"{wt.DisplayName} ({wt.Name})",
                    $"تعديل وصفي للجدول «{wt.DisplayName}» ({wt.Name})", true));

            DiffFields(diff, bt, wt);
            DiffIndexes(diff, bt, wt);
        }
        foreach (var bt in b.Tables.Where(t => !matchedWork.Contains(t.Id)))
            diff.Changes.Add(new(SchemaChangeKind.Deleted, SchemaChangeRisk.Destructive, "الجداول", $"{bt.DisplayName} ({bt.Name})",
                $"حذف الجدول «{bt.DisplayName}» ({bt.Name}) — ستفقد بياناته عند النشر", false));

        DiffRelations(diff, b, a);
        DiffNamed(diff, "الشاشات", b.Screens, a.Screens, s => s.Name, s => string.IsNullOrWhiteSpace(s.Title) ? s.Name : s.Title);
        DiffNamed(diff, "النماذج", b.Forms.ToList(), a.Forms.ToList(), f => f.Name, f => f.Name);
        return diff;
    }

    private static void DiffFields(SchemaDiff diff, TableDef bt, TableDef wt)
    {
        var baseFields = bt.Fields.ToDictionary(f => f.Id, StringComparer.Ordinal);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var wf in wt.Fields)
        {
            var bf = baseFields.Values.FirstOrDefault(f => string.Equals(f.Name, wf.Name, StringComparison.OrdinalIgnoreCase))
                     ?? (baseFields.TryGetValue(wf.Id, out var byId) ? byId : null);
            var label = $"{wf.DisplayName} ({wf.Name})";
            if (bf is null)
            {
                diff.Changes.Add(new(SchemaChangeKind.Added,
                    wf.Required ? SchemaChangeRisk.Sensitive : SchemaChangeRisk.Standard,
                    "الحقول", label,
                    wf.Required
                        ? $"حقل إجباري جديد «{label}» في جدول «{wt.DisplayName}» — قد ترفضه السجلات القديمة"
                        : $"حقل جديد «{label}» في جدول «{wt.DisplayName}»", false));
                continue;
            }
            matched.Add(bf.Id);
            var typeChanged = bf.Type != wf.Type;
            var tightened = !bf.Required && wf.Required;
            var loosened = bf.Required && !wf.Required;
            var cosmetic = string.Equals(bf.DisplayName, wf.DisplayName, StringComparison.Ordinal)
                           && string.Equals(bf.DisplayNameEn ?? "", wf.DisplayNameEn ?? "", StringComparison.Ordinal);
            if (typeChanged)
                diff.Changes.Add(new(SchemaChangeKind.Modified, SchemaChangeRisk.Sensitive, "الحقول", label,
                    $"تغيير نوع الحقل «{label}» من {bf.Type} إلى {wf.Type} — قد يفقد بيانات", false));
            else if (tightened)
                diff.Changes.Add(new(SchemaChangeKind.Modified, SchemaChangeRisk.Sensitive, "الحقول", label,
                    $"الحقل «{label}» أصبح إجبارياً — تحقق من السجلات القديمة", false));
            else if (loosened)
                diff.Changes.Add(new(SchemaChangeKind.Modified, SchemaChangeRisk.Standard, "الحقول", label,
                    $"الحقل «{label}» لم يعد إجبارياً", false));
            else if (cosmetic == false)
                diff.Changes.Add(new(SchemaChangeKind.Modified, SchemaChangeRisk.Cosmetic, "الحقول", label,
                    $"تعديل وصفي للحقل «{label}»", true));
        }
        foreach (var bf in bt.Fields.Where(f => !matched.Contains(f.Id)))
            diff.Changes.Add(new(SchemaChangeKind.Deleted, SchemaChangeRisk.Destructive, "الحقول", $"{bf.DisplayName} ({bf.Name})",
                $"حذف الحقل «{bf.DisplayName}» ({bf.Name}) من جدول «{wt.DisplayName}» — ستفقد قيمه", false));
    }

    private static void DiffIndexes(SchemaDiff diff, TableDef bt, TableDef wt)
    {
        var baseIdx = bt.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        var workIdx = wt.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var wi in wt.Indexes.Where(i => !baseIdx.ContainsKey(i.Name)))
            diff.Changes.Add(new(SchemaChangeKind.Added, SchemaChangeRisk.Standard, "الفهارس", wi.Name,
                $"فهرس جديد «{wi.Name}» على جدول «{wt.DisplayName}»", false));
        foreach (var bi in bt.Indexes.Where(i => !workIdx.ContainsKey(i.Name)))
            diff.Changes.Add(new(SchemaChangeKind.Deleted, SchemaChangeRisk.Destructive, "الفهارس", bi.Name,
                $"حذف الفهرس «{bi.Name}» من جدول «{wt.DisplayName}»", false));
    }

    private static void DiffRelations(SchemaDiff diff, SystemDesign b, SystemDesign a)
    {
        var baseRel = b.Relations.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        string TableName(string id) =>
            a.Tables.FirstOrDefault(t => t.Id == id)?.DisplayName
            ?? b.Tables.FirstOrDefault(t => t.Id == id)?.DisplayName ?? id;
        foreach (var wr in a.Relations)
        {
            var br = baseRel.Values.FirstOrDefault(r => string.Equals(r.Name, wr.Name, StringComparison.OrdinalIgnoreCase))
                     ?? (baseRel.TryGetValue(wr.Id, out var byId) ? byId : null);
            var label = string.IsNullOrWhiteSpace(wr.DisplayName) ? wr.Name : wr.DisplayName;
            if (br is null)
            {
                diff.Changes.Add(new(SchemaChangeKind.Added, SchemaChangeRisk.Standard, "العلاقات", label,
                    $"علاقة جديدة «{label}»: {TableName(wr.FromTableId)} ← {TableName(wr.ToTableId)}", false));
                continue;
            }
            matched.Add(br.Id);
            var changed = br.Type != wr.Type || br.FromTableId != wr.FromTableId || br.ToTableId != wr.ToTableId
                          || br.ForeignKeyFieldId != wr.ForeignKeyFieldId || br.OnDelete != wr.OnDelete;
            if (changed)
                diff.Changes.Add(new(SchemaChangeKind.Modified, SchemaChangeRisk.Sensitive, "العلاقات", label,
                    $"تعديل العلاقة «{label}» — تحقق من سلامة الربط قبل النشر", false));
            else if (!string.Equals(br.DisplayName, wr.DisplayName, StringComparison.Ordinal))
                diff.Changes.Add(new(SchemaChangeKind.Modified, SchemaChangeRisk.Cosmetic, "العلاقات", label,
                    $"تعديل وصفي للعلاقة «{label}»", true));
        }
        foreach (var br in b.Relations.Where(r => !matched.Contains(r.Id)))
        {
            var label = string.IsNullOrWhiteSpace(br.DisplayName) ? br.Name : br.DisplayName;
            diff.Changes.Add(new(SchemaChangeKind.Deleted, SchemaChangeRisk.Destructive, "العلاقات", label,
                $"حذف العلاقة «{label}»", false));
        }
    }

    private static void DiffNamed<T>(SchemaDiff diff, string area, IReadOnlyList<T> before, IReadOnlyList<T> after,
        Func<T, string> name, Func<T, string> label)
    {
        var baseByName = before.ToDictionary(t => name(t), StringComparer.OrdinalIgnoreCase);
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in after)
        {
            if (!baseByName.TryGetValue(name(w), out var _))
                diff.Changes.Add(new(SchemaChangeKind.Added, SchemaChangeRisk.Standard, area, label(w),
                    $"{area} جديد «{label(w)}» ({name(w)})", false));
            else matched.Add(name(w));
        }
        foreach (var bch in before.Where(x => !matched.Contains(name(x))))
            diff.Changes.Add(new(SchemaChangeKind.Deleted, SchemaChangeRisk.Destructive, area, label(bch),
                $"حذف «{label(bch)}» ({name(bch)})", false));
    }
}
