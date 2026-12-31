using HudHud360.Core.Common;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Design;

/// <summary>
/// Version management for form designs (§13): a draft is the live FormDef; publishing
/// deep-clones it into a numbered snapshot. SystemDesign owns the snapshot list, so
/// persistence/undo follow the existing design document. Restoring is an explicit edit
/// (the caller sends it through the studio Change pipeline), never an automatic merge.
/// </summary>
public static class FormPublisher
{
    public static FormVersionSnapshot Publish(List<FormVersionSnapshot> versions, FormDef form, string userName, string? note = null, DateTime? now = null)
    {
        var next = versions.Count == 0 ? 1 : versions.Max(v => v.Version) + 1;
        var snapshot = new FormVersionSnapshot(form.Id, next, Json.DeepClone(form), now ?? DateTime.Now, userName, note);
        versions.Add(snapshot);
        return snapshot;
    }

    /// <summary>Deep clone so the live design can be edited without touching the stored snapshot.</summary>
    public static FormDef Restore(FormVersionSnapshot snapshot) => Json.DeepClone(snapshot.Snapshot);

    /// <summary>Human-readable field-level changes between two snapshots (label/hidden/required/readonly/default/expressions/order).</summary>
    public static IReadOnlyList<string> Diff(FormDef a, FormDef b)
    {
        var lines = new List<string>();
        var aFields = a.AllFields.GroupBy(x => x.FieldId).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var bFields = b.AllFields.GroupBy(x => x.FieldId).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var (id, bf) in bFields)
        {
            if (!aFields.TryGetValue(id, out var af)) { lines.Add($"حقل مضاف: {bf.FieldId}"); continue; }
            if (af.Label != bf.Label) lines.Add($"تغيّرت التسمية: {Label(bf)}");
            if (af.Hidden != bf.Hidden) lines.Add($"تغيّر الإخفاء: {Label(bf)} {(bf.Hidden ? "مخفي" : "ظاهر")}");
            if (af.ReadOnly != bf.ReadOnly) lines.Add($"تغيّرت القراءة فقط: {Label(bf)} {(bf.ReadOnly ? "للقراءة فقط" : "قابل للتحرير")}");
            if (af.Required != bf.Required) lines.Add($"تغيّرت الإلزامية: {Label(bf)}");
            if (af.DefaultValue != bf.DefaultValue) lines.Add($"تغيّرت القيمة الافتراضية: {Label(bf)}");
            if (af.VisibleWhen != bf.VisibleWhen) lines.Add($"تغيّر شرط الظهور: {Label(bf)}");
            if (af.EnabledWhen != bf.EnabledWhen) lines.Add($"تغيّر شرط التفعيل: {Label(bf)}");
            if (af.RequiredWhen != bf.RequiredWhen) lines.Add($"تغيّر شرط الإلزامية: {Label(bf)}");
            if (af.ColumnSpan != bf.ColumnSpan) lines.Add($"تغيّر امتداد الأعمدة: {Label(bf)}");
            if (af.TabIndex != bf.TabIndex) lines.Add($"تغيّر ترتيب التبويب: {Label(bf)}");
        }
        foreach (var (id, af) in aFields)
            if (!bFields.ContainsKey(id)) lines.Add($"حقل محذوف من النموذج: {Label(af)}");
        // order changes (section/field sequence), reported once per form
        var aSeq = a.AllFields.Select(x => x.FieldId).ToList();
        var bSeq = b.AllFields.Select(x => x.FieldId).ToList();
        if (aSeq.Count == bSeq.Count && aSeq.SequenceEqual(bSeq) == false && aSeq.All(bSeq.Contains))
            lines.Add("تغيّر ترتيب الحقول أو الأقسام.");
        if (a.Title != b.Title) lines.Add($"تغيّر العنوان: {a.Title} ← {b.Title}");
        if (a.Presentation != b.Presentation) lines.Add("تغيّرت طريقة العرض.");
        if (a.Steps.Count != b.Steps.Count || !a.Steps.SequenceEqual(b.Steps)) lines.Add("تغيّرت خطوات المعالج.");
        return lines;

        static string Label(FormFieldDef ff) => ff.Label ?? ff.FieldId;
    }
}
