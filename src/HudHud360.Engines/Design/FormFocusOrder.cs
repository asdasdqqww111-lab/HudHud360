using HudHud360.Domain.Data;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Design;

/// <summary>What pressing Enter should do in a running form.</summary>
public enum FormEnterAction { MoveNext, Stay, WrapToFirst, InsertNewline }

/// <summary>
/// Pure focus-order computation for data-entry forms (§7 of the form-system prompt):
/// explicit TabIndex values first (ascending, layout order breaks ties), then automatic
/// fields in layout order (step, then section, then field). Hidden, form-read-only and
/// settings-hidden fields are excluded; computed fields are excluded when the caller
/// passes them via <paramref name="hiddenFieldNames"/> or when they are read-only in the form.
/// </summary>
public static class FormFocusOrder
{
    private static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);

    public static IReadOnlyList<string> Compute(FormDef form, TableDef table, IReadOnlyCollection<string>? hiddenFieldNames = null)
    {
        var hidden = hiddenFieldNames is null ? null : new HashSet<string>(hiddenFieldNames, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var explicitOrder = new List<(int Tab, int Layout, string Name)>();
        var automatic = new List<string>();
        int layout = 0;
        var sections = form.Sections
            .Select((s, i) => (Section: s, Index: i))
            .OrderBy(x => x.Section.Step)
            .ThenBy(x => x.Index);
        foreach (var (section, _) in sections)
        {
            foreach (var ff in section.Fields)
            {
                int myLayout = layout++;
                if (ff.Hidden) continue;
                var f = table.Field(ff.FieldId);
                if (f is null || f.Settings.HideInForms) continue;
                if (ff.ReadOnly) continue;
                if (hidden is not null && hidden.Contains(f.Name)) continue;
                if (!seen.Add(f.Name)) continue; // first occurrence wins
                if (ff.TabIndex > 0) explicitOrder.Add((ff.TabIndex, myLayout, f.Name));
                else automatic.Add(f.Name);
            }
        }
        var result = explicitOrder.OrderBy(x => x.Tab).ThenBy(x => x.Layout).Select(x => x.Name).ToList();
        result.AddRange(automatic);
        return result;
    }

    public static string? Next(IReadOnlyList<string> order, string? current)
    {
        if (order.Count == 0) return null;
        if (current is null) return order[0];
        int i = IndexOf(order, current);
        return i >= 0 && i + 1 < order.Count ? order[i + 1] : null;
    }

    public static string? Previous(IReadOnlyList<string> order, string? current)
    {
        if (order.Count == 0 || current is null) return order.Count > 0 ? order[^1] : null;
        int i = IndexOf(order, current);
        return i > 0 ? order[i - 1] : null;
    }

    private static int IndexOf(IReadOnlyList<string> order, string name)
    {
        for (int i = 0; i < order.Count; i++)
            if (string.Equals(order[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>
    /// Decides Enter behavior. Multi-line editors always insert a newline (Enter never
    /// submits or jumps from them). Per-field override wins over the form-level behavior.
    /// At the last field, NextField degrades to Stay and Wrap cycles to the first field.
    /// Enter NEVER saves by itself — saving stays explicit (button or Ctrl+S).
    /// </summary>
    public static FormEnterAction Enter(FormDef form, FormFieldDef? formField, FieldDef? tableField, string currentName, IReadOnlyList<string> order)
    {
        if (tableField is not null && tableField.Type is FieldType.LongText or FieldType.RichText)
            return FormEnterAction.InsertNewline;
        var behavior = formField?.EnterBehavior switch
        {
            FormFieldEnterBehavior.NextField => FormEnterBehavior.NextField,
            FormFieldEnterBehavior.Stay => FormEnterBehavior.Stay,
            FormFieldEnterBehavior.Wrap => FormEnterBehavior.Wrap,
            _ => form.EnterBehavior
        };
        return behavior switch
        {
            FormEnterBehavior.Stay => FormEnterAction.Stay,
            FormEnterBehavior.Wrap => order.Count > 1 ? FormEnterAction.WrapToFirst : FormEnterAction.Stay,
            _ => Next(order, currentName) is null ? FormEnterAction.Stay : FormEnterAction.MoveNext
        };
    }
}
