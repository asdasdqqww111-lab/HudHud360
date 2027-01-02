using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;

namespace HudHud360.Engines.Design;

/// <summary>
/// Integrity checks for the design's relation graph — the engine-side validation the
/// Relationship Studio runs before saving and the UI displays as an ERD health report.
/// Every issue is reported; nothing is silently repaired.
/// </summary>
public static class RelationValidator
{
    public enum IssueLevel { Info, Warning, Error }

    public sealed record RelationIssue(RelationDef? Relation, IssueLevel Level, string Message);

    /// <summary>Validates all relations in a design and returns the ordered issue list.</summary>
    public static List<RelationIssue> Validate(SystemDesign d)
    {
        var issues = new List<RelationIssue>();
        foreach (var rel in d.Relations)
        {
            var from = d.Table(rel.FromTableId);
            var to = d.Table(rel.ToTableId);

            if (from is null)
            {
                issues.Add(new(rel, IssueLevel.Error, $"العلاقة «{rel.DisplayName}»: الجدول الأصل «{rel.FromTableId}» غير موجود."));
                continue;
            }
            if (to is null)
            {
                issues.Add(new(rel, IssueLevel.Error, $"العلاقة «{rel.DisplayName}»: الجدول الهدف «{rel.ToTableId}» غير موجود."));
                continue;
            }
            // Self-referencing relations are legitimate: hierarchical 1:N (parent category -> children)
            // and 1:1 profile-style links both work. Only a self many-to-many needs a junction check
            // (handled below) — and a junction that IS the same table can never hold pairs.
            if (from.Id == to.Id && rel.Type == RelationType.ManyToMany && rel.JunctionTableId == from.Id)
                issues.Add(new(rel, IssueLevel.Error, $"العلاقة «{rel.DisplayName}» تربط الجدول بنفسه عبر جدول الربط نفسه."));

            switch (rel.Type)
            {
                case RelationType.OneToMany:
                case RelationType.OneToOne:
                    if (rel.ForeignKeyFieldId is null)
                        issues.Add(new(rel, IssueLevel.Error, $"العلاقة «{rel.DisplayName}» لا تحتوي على حقل مفتاح خارجي."));
                    else
                    {
                        var fk = to.Field(rel.ForeignKeyFieldId);
                        if (fk is null)
                            issues.Add(new(rel, IssueLevel.Error, $"العلاقة «{rel.DisplayName}»: حقل المفتاح الخارجي «{rel.ForeignKeyFieldId}» غير موجود في «{to}»."));
                        else if (fk.Type != FieldType.Relation)
                            issues.Add(new(rel, IssueLevel.Warning, $"العلاقة «{rel.DisplayName}»: حقل المفتاح الخارجي «{fk.DisplayName}» ليس من نوع علاقة."));
                    }
                    break;

                case RelationType.ManyToMany:
                    if (rel.JunctionTableId is null)
                        issues.Add(new(rel, IssueLevel.Error, $"العلاقة «{rel.DisplayName}» (كثير-إلى-كثير) تحتاج جدول ربط (junction)."));
                    else if (d.Table(rel.JunctionTableId) is null)
                        issues.Add(new(rel, IssueLevel.Error, $"العلاقة «{rel.DisplayName}»: جدول الربط «{rel.JunctionTableId}» غير موجود."));
                    break;
            }
        }

        // duplicate relation names and unresolved field references are design smells worth flagging
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in d.Relations)
        {
            var key = rel.DisplayName.Trim();
            if (string.IsNullOrEmpty(key)) continue;
            seen[key] = seen.GetValueOrDefault(key) + 1;
        }
        foreach (var (name, count) in seen.Where(kv => kv.Value > 1))
            issues.Add(new(null, IssueLevel.Warning, $"يوجد {count} علاقات باسم «{name}» — رُمزت بالأسماء، يفضل تمييزها."));

        // orphan relation fields: a Relation-type field whose target table no longer exists
        foreach (var t in d.Tables)
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Relation && f.Settings.RelationTableId is not null))
                if (d.Table(f.Settings.RelationTableId) is null)
                    issues.Add(new(null, IssueLevel.Warning, $"الحقل «{f.DisplayName}» في «{t}» يشير إلى جدول «{f.Settings.RelationTableId}» غير موجود."));

        return issues;
    }

    /// <summary>Quick health summary for the studio header.</summary>
    public static (int Errors, int Warnings, int Info) Summary(SystemDesign d)
    {
        var v = Validate(d);
        return (v.Count(i => i.Level == IssueLevel.Error), v.Count(i => i.Level == IssueLevel.Warning), v.Count(i => i.Level == IssueLevel.Info));
    }
}
