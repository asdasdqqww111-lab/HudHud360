using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Design;

/// <summary>Simulated sample values for the empty-record preview: which condition sets apply.</summary>
public sealed record FormPreviewState(
    IReadOnlyDictionary<string, object?> Values,
    FormConditionState Conditions,
    FormAnalysisResult Analysis);

/// <summary>
/// Designer preview inputs (§4): evaluates form-local conditions for a simulated empty
/// record (form defaults) without touching any data. Live typing in the preview editor
/// mutates a copy of the values and re-evaluates; the runtime RecordFormPanel evaluates
/// against the real editor values the same way.
/// </summary>
public static class FormPreview
{
    /// <summary>Empty-record values from form-local defaults (fixed text or =expression), in layout order.</summary>
    public static Dictionary<string, object?> SimulatedValues(FormDef form, TableDef table)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var ff in form.AllFields)
        {
            var f = table.Field(ff.FieldId);
            if (f is null || string.IsNullOrWhiteSpace(ff.DefaultValue)) continue;
            var raw = ff.DefaultValue!.Trim();
            object? v;
            if (raw.StartsWith('='))
            {
                try { v = ExpressionEvaluator.Evaluate(raw[1..], new DictionaryScope(values)); }
                catch (Exception) { v = null; }
            }
            else v = raw;
            values[f.Name] = v;
        }
        return values;
    }

    public static FormPreviewState Simulate(FormDef form, TableDef table)
    {
        var values = SimulatedValues(form, table);
        return new(values, FormConditions.Evaluate(form, table, values), FormAnalyzer.Analyze(form, table));
    }
}
