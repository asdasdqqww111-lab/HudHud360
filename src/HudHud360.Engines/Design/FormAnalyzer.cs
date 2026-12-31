using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Design;

/// <summary>Severity of an analysis finding. Error blocks publishing; Warning does not.</summary>
public enum FormIssueSeverity { Error, Warning }

/// <summary>One structured finding about a form design.</summary>
public sealed record FormIssue(FormIssueSeverity Severity, string Code, string Message, string? SectionId = null, string? FieldId = null);

/// <summary>Complete analysis result for one form.</summary>
public sealed record FormAnalysisResult(IReadOnlyList<FormIssue> Issues)
{
    public bool HasErrors => Issues.Any(i => i.Severity == FormIssueSeverity.Error);
    public IReadOnlyList<FormIssue> Errors => Issues.Where(i => i.Severity == FormIssueSeverity.Error).ToList();
    public IReadOnlyList<FormIssue> Warnings => Issues.Where(i => i.Severity == FormIssueSeverity.Warning).ToList();
}

/// <summary>
/// Static design checks for FormDef (§12/§19 of the form-system prompt): missing table,
/// duplicate or deleted fields, required-but-hidden fields, invalid or unknown-variable
/// expressions, impossible required-readonly fields, step mismatches, and missing
/// ordinary table fields. Pure; never mutates the design. Independent of persistence,
/// so legacy forms are analyzed exactly like new ones.
/// </summary>
public static class FormAnalyzer
{
    private static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);

    private static void CheckExpression(string? expr, string what, HashSet<string> knownNames, HashSet<string> knownIds,
        string? sectionId, string? fieldId, List<FormIssue> issues, string code)
    {
        if (Blank(expr)) return;
        var body = expr!.Trim().TrimStart('=');
        if (!ExpressionParser.TryParse(body, out var ast, out var err))
        {
            issues.Add(new(FormIssueSeverity.Error, code, $"{what}: تعبير غير صالح ({err}).", sectionId, fieldId));
            return;
        }
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ast is null) return;
        foreach (var name in CollectVariables(ast))
        {
            if (!knownNames.Contains(name) && !knownIds.Contains(name)) unknown.Add(name);
        }
        if (unknown.Count > 0)
            issues.Add(new(FormIssueSeverity.Warning, code + "UnknownVar", $"{what}: متغيرات غير معروفة: {string.Join("، ", unknown.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))}.", sectionId, fieldId));
    }


    private static IEnumerable<string> CollectVariables(ExprNode node)
    {
        switch (node)
        {
            case VariableNode v:
                yield return v.Name;
                break;
            case UnaryNode u:
                foreach (var n in CollectVariables(u.Operand)) yield return n;
                break;
            case BinaryNode b:
                foreach (var n in CollectVariables(b.Left)) yield return n;
                foreach (var n in CollectVariables(b.Right)) yield return n;
                break;
            case CallNode c:
                foreach (var arg in c.Args)
                    foreach (var n in CollectVariables(arg)) yield return n;
                break;
        }
    }

    public static FormAnalysisResult Analyze(FormDef form, TableDef? table)
    {
        var issues = new List<FormIssue>();
        if (table is null)
        {
            issues.Add(new(FormIssueSeverity.Error, "MissingTable", $"النموذج «{form}» مرتبط بجدول محذوف أو غير موجود.", null, null));
            return new(issues);
        }

        var knownNames = new HashSet<string>(table.Fields.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        var knownIds = new HashSet<string>(table.Fields.Select(f => f.Id), StringComparer.OrdinalIgnoreCase);

        // system/runtime scope names that are legitimately not table fields
        foreach (var extra in new[] { "USER", "CURRENT_DATE", "TODAY", "NOW", "CURRENT_USER" }) knownNames.Add(extra);

        if (form.Sections.Count == 0)
            issues.Add(new(FormIssueSeverity.Warning, "EmptyForm", "النموذج بلا أقسام؛ سيُعرض بجدول افتراضي عند التشغيل.", null, null));

        var seenFieldIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var presentNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int si = 0; si < form.Sections.Count; si++)
        {
            var section = form.Sections[si];
            if (form.Steps.Count > 0 && (section.Step < 0 || section.Step >= form.Steps.Count))
                issues.Add(new(FormIssueSeverity.Warning, "StepOutOfRange", $"القسم «{section.Title}»: رقم خطوة غير صالح ({section.Step}).", section.Id, null));
            CheckExpression(section.VisibleWhen, $"شرط ظهور القسم «{section.Title}»", knownNames, knownIds, section.Id, null, issues, "SectionVisibleWhen");

            foreach (var ff in section.Fields)
            {
                var f = table.Field(ff.FieldId);
                if (f is null)
                {
                    issues.Add(new(FormIssueSeverity.Warning, "DeletedField", $"حقل محذوف في القسم «{section.Title}».", section.Id, ff.FieldId));
                    continue;
                }
                presentNames.Add(f.Name);
                seenFieldIds[f.Id] = seenFieldIds.GetValueOrDefault(f.Id) + 1;
                if (seenFieldIds[f.Id] > 1)
                    issues.Add(new(FormIssueSeverity.Warning, "DuplicateField", $"الحقل «{f.DisplayName}» مكرر في النموذج.", section.Id, f.Id));

                bool formRequired = ff.Required ?? f.Required;
                if (ff.Hidden && formRequired)
                    issues.Add(new(FormIssueSeverity.Error, "RequiredHidden", $"الحقل «{f.DisplayName}» مطلوب لكنه مخفي؛ لن يمكن حفظ أي سجل منه.", section.Id, f.Id));
                if (ff.ReadOnly && formRequired && string.IsNullOrWhiteSpace(f.Settings.Expression) && f.Type is not (FieldType.AutoNumber or FieldType.Calculated or FieldType.Formula))
                    issues.Add(new(FormIssueSeverity.Error, "RequiredReadOnly", $"الحقل «{f.DisplayName}» مطلوب لكنه للقراءة فقط.", section.Id, f.Id));
                if (ff.TabIndex < 0)
                    issues.Add(new(FormIssueSeverity.Warning, "BadTabIndex", $"الحقل «{f.DisplayName}»: ترتيب تبويب سالب.", section.Id, f.Id));

                CheckExpression(ff.VisibleWhen, $"شرط ظهور «{f.DisplayName}»", knownNames, knownIds, section.Id, f.Id, issues, "FieldVisibleWhen");
                CheckExpression(ff.EnabledWhen, $"شرط تفعيل «{f.DisplayName}»", knownNames, knownIds, section.Id, f.Id, issues, "FieldEnabledWhen");
                CheckExpression(ff.RequiredWhen, $"شرط إلزامية «{f.DisplayName}»", knownNames, knownIds, section.Id, f.Id, issues, "FieldRequiredWhen");
                CheckExpression(ff.DefaultValue, $"القيمة الافتراضية لـ«{f.DisplayName}»", knownNames, knownIds, section.Id, f.Id, issues, "FieldDefault");
            }
        }

        var missing = table.OrderedFields
            .Where(x => !presentNames.Contains(x.Name) && !x.Settings.HideInForms && x.Type is not FieldType.AutoNumber)
            .Select(x => x.DisplayName).ToList();
        if (missing.Count > 0)
            issues.Add(new(FormIssueSeverity.Warning, "MissingFields", $"{missing.Count} حقل من الجدول غير موجود في النموذج: {string.Join("، ", missing.Take(8))}{(missing.Count > 8 ? "…" : "")}.", null, null));

        return new(issues);
    }
}
