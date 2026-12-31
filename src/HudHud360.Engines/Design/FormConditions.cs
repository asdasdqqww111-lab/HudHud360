using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Design;

/// <summary>Live form-local condition results, keyed by table field NAME (sections by section Id). Pure and reusable by designer preview and runtime.</summary>
public sealed record FormConditionState(
    IReadOnlySet<string> HiddenFields,
    IReadOnlySet<string> HiddenSections,
    IReadOnlySet<string> DisabledFields,
    IReadOnlySet<string> RequiredFields);

/// <summary>
/// Evaluates the form-local VisibleWhen / EnabledWhen / RequiredWhen expressions against
/// current values. Fail-open by design: a broken expression never hides or disables a
/// field (the analyzer reports it in the designer instead), so a typo cannot silently
/// swallow user data. Values are exposed under both field Name and FieldId.
/// </summary>
public static class FormConditions
{
    public static FormConditionState Evaluate(FormDef form, TableDef table,
        IReadOnlyDictionary<string, object?> values, string? userName = null, IReadOnlyCollection<string>? roles = null)
    {
        var enriched = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in values) enriched[k] = v;
        foreach (var ff in form.AllFields)
        {
            var f = table.Field(ff.FieldId);
            if (f is null) continue;
            if (values.TryGetValue(f.Name, out var byName)) enriched.TryAdd(f.Id, byName);
            else if (values.TryGetValue(f.Id, out var byId)) enriched.TryAdd(f.Name, byId);
        }
        var scope = new DictionaryScope(enriched, userName: userName, roles: roles);

        bool Holds(string? expr, bool fallback)
        {
            if (string.IsNullOrWhiteSpace(expr)) return fallback;
            try { return ExpressionEvaluator.EvaluateBool(expr.Trim().TrimStart('='), scope); }
            catch (Exception) { return fallback; }
        }

        var hiddenFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hiddenSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var disabledFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var requiredFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var section in form.Sections)
        {
            if (!string.IsNullOrWhiteSpace(section.VisibleWhen) && !Holds(section.VisibleWhen, true))
                hiddenSections.Add(section.Id);
            foreach (var ff in section.Fields)
            {
                var f = table.Field(ff.FieldId);
                if (f is null) continue;
                if (!string.IsNullOrWhiteSpace(ff.VisibleWhen) && !Holds(ff.VisibleWhen, true)) hiddenFields.Add(f.Name);
                if (!string.IsNullOrWhiteSpace(ff.EnabledWhen) && !Holds(ff.EnabledWhen, true)) disabledFields.Add(f.Name);
                if (!string.IsNullOrWhiteSpace(ff.RequiredWhen) && Holds(ff.RequiredWhen, false)) requiredFields.Add(f.Name);
            }
        }
        return new(hiddenFields, hiddenSections, disabledFields, requiredFields);
    }
}
