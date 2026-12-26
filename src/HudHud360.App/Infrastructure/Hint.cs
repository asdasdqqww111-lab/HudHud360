using System.Windows;

namespace HudHud360.App.Infrastructure;

/// <summary>Placeholder text for text boxes, drawn by the themed TextBox template in the muted colour (WCAG AA) while the box is empty.</summary>
public static class Hint
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Hint), new PropertyMetadata(null));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);
}
