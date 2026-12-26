using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using HudHud360.Domain.Ui;

namespace HudHud360.App.Infrastructure;

/// <summary>Semantic DIP sizes and spacing shared by code-created views and Platform.xaml.
/// Sizes are relative to the system body font. Never set LineHeight: Arabic marks need the font's natural ascent.</summary>
public static class DesignMetrics
{
    public const double Minimum = 12;
    private static double Safe(double n, double fallback, double min, double max) =>
        double.IsFinite(n) ? Math.Clamp(n, min, max) : fallback;

    public static void Apply(ResourceDictionary resources, ThemeDef theme)
    {
        var body = Safe(theme.FontSize, 14, 13, 32);
        var gap = Safe(theme.Spacing, 8, 4, 20);
        var radius = Safe(theme.CornerRadius, 8, 0, 24);
        var scale = body / 14;
        double Size(double dip) => Math.Max(Minimum, Math.Round(dip * scale * 2) / 2);
        void Token(string name, double dip) => resources[name] = Size(dip);
        Token("Hh.DisplaySize", 28); Token("Hh.H1Size", 22); Token("Hh.H2Size", 19);
        Token("Hh.H3Size", 17); Token("Hh.SectionSize", 16); Token("Hh.CardTitleSize", 16);
        Token("Hh.BodySize", 14); Token("Hh.SmallSize", 13); Token("Hh.LabelSize", 13);
        Token("Hh.InputSize", 14); Token("Hh.ButtonSize", 14); Token("Hh.TableHeaderSize", 14);
        Token("Hh.TableCellSize", 14); Token("Hh.CaptionSize", 12); Token("Hh.HelperSize", 13);
        Token("Hh.ErrorSize", 14);
        resources["Hh.FieldMin"] = Math.Ceiling(body * 1.55 + 12);
        resources["Hh.ButtonMin"] = Math.Ceiling(body * 1.55 + 12);
        resources["Hh.CompactMin"] = Math.Ceiling(body * 1.55 + 6);
        resources["Hh.RowMin"] = Math.Ceiling(body * 1.65 + 12);
        resources["Hh.CardPadding"] = new Thickness(gap + 6);
        resources["Hh.CardMargin"] = new Thickness(gap * .75);
        resources["Hh.ControlMargin"] = new Thickness(gap / 4);
        resources["Hh.InputPadding"] = new Thickness(gap + 1, 5, gap + 1, 5);
        resources["Hh.ButtonPadding"] = new Thickness(gap + 4, 6, gap + 4, 6);
        resources["Hh.CellPadding"] = new Thickness(gap, 3, gap, 3);
        resources["Hh.CardRadius"] = new CornerRadius(radius * 1.25);
        resources["Hh.ControlRadius"] = new CornerRadius(radius * .75);
    }

    public static string? Role(double size, bool strong, bool muted) => size switch
    {
        <= 12 => "Hh.CaptionSize", 13 => muted ? "Hh.HelperSize" : "Hh.LabelSize",
        14 => "Hh.BodySize", 16 => strong ? "Hh.CardTitleSize" : "Hh.SectionSize",
        17 => "Hh.H3Size", 19 => "Hh.H2Size", 21 or 22 => "Hh.H1Size", 28 => "Hh.DisplaySize", _ => null
    };

    // DataGridTextColumn generates a TextBlock with an explicit style: the implicit
    // TextBlock style alone cannot wrap it. Follow added/replaced/auto columns too.
    public static readonly DependencyProperty WrapColumnsProperty = DependencyProperty.RegisterAttached(
        "WrapColumns", typeof(bool), typeof(DesignMetrics), new PropertyMetadata(false, Configure));
    public static bool GetWrapColumns(DependencyObject o) => (bool)o.GetValue(WrapColumnsProperty);
    public static void SetWrapColumns(DependencyObject o, bool value) => o.SetValue(WrapColumnsProperty, value);
    private static void Configure(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not DataGrid grid) return;
        grid.Columns.CollectionChanged -= Added;
        if (!(bool)args.NewValue) return;
        grid.Columns.CollectionChanged += Added;
        foreach (var column in grid.Columns) Wrap(column);
    }
    private static void Added(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.NewItems != null) foreach (DataGridColumn column in args.NewItems) Wrap(column);
    }
    private static void Wrap(DataGridColumn column)
    {
        if (column is not DataGridTextColumn text || text.ElementStyle != DataGridTextColumn.DefaultElementStyle) return;
        text.ElementStyle = new Style(typeof(TextBlock), text.ElementStyle)
        {
            Setters = { new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap),
                        new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center) }
        };
    }
}
