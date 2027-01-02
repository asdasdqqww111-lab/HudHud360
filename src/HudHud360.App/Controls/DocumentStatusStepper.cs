using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using HudHud360.App.Infrastructure;

namespace HudHud360.App.Controls;

/// <summary>
/// Document status stepper (Phase 2): horizontal progress over the document's REAL status values
/// (e.g. warehouse "مسودة ← بانتظار الاعتماد ← معتمد ← مرحّل"). Completed steps are filled brand,
/// the current step is ringed, upcoming steps are muted outlines. A current value outside the main
/// flow (ملغي / مرفوض / معكوس) renders as a red terminal chip — statuses are never invented here;
/// the host passes the exact choice list from the table definition.
/// </summary>
public sealed class DocumentStatusStepper : StackPanel
{
    private readonly IReadOnlyList<string> _steps;
    private readonly IReadOnlyList<string> _terminalStates;
    private string? _current;

    /// <summary>Ordered main-flow statuses (actual choice values from the definition).</summary>
    public IReadOnlyList<string> Steps => _steps;

    /// <summary>Branch/terminal statuses rendered as a red chip when current (ملغي، مرفوض، معكوس...).</summary>
    public IReadOnlyList<string> TerminalStates => _terminalStates;

    /// <summary>Current status value; re-renders the stepper (null = first step, e.g. new document).</summary>
    public string? CurrentStatus
    {
        get => _current;
        set { _current = NormalizeStatus(value); Render(); }
    }

    public DocumentStatusStepper(IReadOnlyList<string> steps, IEnumerable<string>? terminalStates = null)
    {
        _steps = steps;
        _terminalStates = (terminalStates ?? []).ToList();
        Orientation = Orientation.Horizontal;
        AutomationProperties.SetName(this, "حالة المستند");
        Render();
    }

    /// <summary>
    /// Builds a stepper for a table when it defines a document-status choice field
    /// (choices containing "مسودة" plus "معتمد"/"مرحّل"). Main flow keeps definition order minus
    /// branch states; returns null for tables without document statuses.
    /// </summary>
    public static DocumentStatusStepper? ForTable(HudHud360.Domain.Data.TableDef table)
    {
        var field = table.OrderedFields.FirstOrDefault(f => f.Type == HudHud360.Domain.Data.FieldType.SingleChoice
            && f.Settings.Choices.Count >= 2
            && f.Settings.Choices.Any(c => NormalizeStatus(c) == "مسودة")
            && f.Settings.Choices.Any(c => NormalizeStatus(c) is "معتمد" or "مرحّل"));
        if (field is null) return null;
        var branch = new[] { "ملغي", "ملغى", "مرفوض", "معكوس", "مسوّى", "مسوى" };
        var main = field.Settings.Choices
            .Where(c => !branch.Contains(NormalizeStatus(c), StringComparer.Ordinal))
            .ToList();
        var terminal = field.Settings.Choices.Where(c => branch.Contains(NormalizeStatus(c), StringComparer.Ordinal)).ToList();
        return new DocumentStatusStepper(main, terminal) { Tag = field.Name };
    }

    internal static string? NormalizeStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        return v;
    }

    private void Render()
    {
        Children.Clear();
        var currentIndex = _current is null ? -1 : IndexOf(_steps, _current);
        var isTerminal = _current is not null && _terminalStates.Contains(_current, StringComparer.Ordinal);
        var isUnknown = _current is not null && currentIndex < 0 && !isTerminal;

        for (var i = 0; i < _steps.Count; i++)
        {
            var state = isTerminal || isUnknown ? "upcoming"
                : i < currentIndex ? "done" : i == currentIndex ? "current" : "upcoming";
            Children.Add(StepNode(i, _steps[i], state));
            if (i < _steps.Count - 1) Children.Add(Connector(state == "done"));
        }
        if (isTerminal || isUnknown)
        {
            Children.Add(new Border { Width = 10 });
            var chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
            chip.SetResourceReference(Border.BackgroundProperty, DesignTokens.BgElevated);
            chip.SetResourceReference(Border.BorderBrushProperty, isTerminal ? DesignTokens.Danger : DesignTokens.BorderSubtle);
            chip.BorderThickness = new Thickness(1);
            var txt = new TextBlock { Text = _current, FontWeight = FontWeights.Bold, FontSize = 13 };
            txt.SetResourceReference(TextBlock.ForegroundProperty, isTerminal ? DesignTokens.Danger : DesignTokens.TextSecondary);
            chip.Child = txt;
            AutomationProperties.SetName(chip, "حالة المستند: " + _current);
            Children.Add(chip);
        }
    }

    private static int IndexOf(IReadOnlyList<string> steps, string value)
    {
        for (var i = 0; i < steps.Count; i++)
            if (string.Equals(steps[i], value, StringComparison.Ordinal)) return i;
        return -1;
    }

    private UIElement StepNode(int index, string label, string state)
    {
        var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var circle = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(13),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var glyph = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontWeight = FontWeights.Bold
        };
        switch (state)
        {
            case "done":
                circle.SetResourceReference(Border.BackgroundProperty, DesignTokens.BrandPrimary);
                glyph.Text = "✓";
                glyph.SetResourceReference(TextBlock.ForegroundProperty, DesignTokens.OnBrandText);
                break;
            case "current":
                circle.SetResourceReference(Border.BackgroundProperty, DesignTokens.BrandPrimary);
                circle.BorderBrush = Resolve(DesignTokens.BrandPrimary);
                circle.BorderThickness = new Thickness(3);
                glyph.Text = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                glyph.SetResourceReference(TextBlock.ForegroundProperty, DesignTokens.OnBrandText);
                break;
            default:
                circle.SetResourceReference(Border.BackgroundProperty, DesignTokens.BgElevated);
                circle.SetResourceReference(Border.BorderBrushProperty, DesignTokens.BorderSubtle);
                circle.BorderThickness = new Thickness(1);
                glyph.Text = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                glyph.SetResourceReference(TextBlock.ForegroundProperty, DesignTokens.TextSecondary);
                break;
        }
        circle.Child = glyph;
        AutomationProperties.SetName(circle, state == "current" ? $"الخطوة الحالية: {label}" : label);
        col.Children.Add(circle);
        var caption = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = state == "current" ? FontWeights.Bold : FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 110,
            TextAlignment = TextAlignment.Center
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty,
            state == "upcoming" ? DesignTokens.TextSecondary : DesignTokens.TextPrimary);
        col.Children.Add(caption);
        return col;
    }

    private UIElement Connector(bool completed)
    {
        var line = new Border { Height = 2, Width = 34, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2, 12, 2, 0) };
        line.SetResourceReference(Border.BackgroundProperty, completed ? DesignTokens.BrandPrimary : DesignTokens.BorderSubtle);
        return line;
    }

    private static Brush? Resolve(string key) =>
        Application.Current?.TryFindResource(key) as Brush;
}
