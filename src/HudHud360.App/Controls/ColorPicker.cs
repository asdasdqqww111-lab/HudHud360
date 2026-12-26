using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HudHud360.App.Infrastructure;

namespace HudHud360.App.Manager;

/// <summary>Swatch palette + hex input. Value is always a valid "#RRGGBB" string.</summary>
public sealed class ColorPicker : StackPanel
{
    public static readonly string[] Palette =
        ["#F5A623", "#FFB83D", "#C9A227", "#1B1D21", "#3A3E45", "#F2F2F2", "#2E86DE", "#10AC84", "#EE5253", "#8854D0", "#FF9F43", "#0ABDE3", "#576574", "#B33771", "#218C74"];

    private readonly TextBox _hex = new() { Width = 100, FlowDirection = FlowDirection.LeftToRight };
    private readonly Border _preview = new() { Width = 30, Height = 26, CornerRadius = new CornerRadius(4), Margin = new Thickness(4, 0, 4, 0) };
    public event Action<string>? Changed;

    public string Value
    {
        get => _value;
        set { _value = Normalize(value) ?? _value; _hex.Text = _value; _preview.Background = ThemeService.Brush(_value, Colors.Goldenrod); Changed?.Invoke(_value); }
    }
    private string _value = "#F5A623";

    public ColorPicker(string? initial)
    {
        var swatches = new WrapPanel();
        foreach (var c in Palette)
        {
            var b = new Button { Width = 24, Height = 24, MinHeight = 24, Padding = new Thickness(0), Margin = new Thickness(2), Background = ThemeService.Brush(c, Colors.Gray), ToolTip = c };
            b.Click += (_, _) => Value = c;
            swatches.Children.Add(b);
        }
        _hex.LostFocus += (_, _) => { if (Normalize(_hex.Text) is { } v) Value = v; else _hex.Text = _value; };
        Children.Add(swatches);
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _preview, _hex } });
        Value = initial ?? "#F5A623";
    }

    /// <summary>Modal color chooser; returns the normalized color or null when cancelled.</summary>
    public static string? Pick(string? initial, string title = "اختيار لون")
    {
        var w = new Infrastructure.HhWindow(title, 420, 300, true);
        var picker = new ColorPicker(initial) { Margin = new Thickness(14) };
        string? result = null;
        var ok = Infrastructure.Ui.Btn("موافق", () => { result = Normalize(picker.Value); w.DialogResult = true; }, "Hh.PrimaryButton");
        var cancel = Infrastructure.Ui.Btn("إلغاء", () => w.DialogResult = false);
        var root = new DockPanel();
        var bar = Infrastructure.Ui.Row(ok, cancel); bar.Margin = new Thickness(14);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar); root.Children.Add(picker);
        w.Content = root;
        return w.ShowDialog() == true ? result : null;
    }

    public static string? Normalize(string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        if (!s.StartsWith('#')) s = "#" + s;
        return s.Length is 7 or 9 && s.Skip(1).All(Uri.IsHexDigit) ? s.ToUpperInvariant() : null;
    }
}
