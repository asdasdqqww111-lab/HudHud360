using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// Unified vector icon control (Phase 4): renders a Tabler outline geometry from Icons.xaml at a fixed size.
/// <see cref="IconKey"/> is the suffix after "Hh.Icon." (e.g. "database"); unknown keys render empty (never crash).
/// Stroke uses <see cref="FrameworkElement.Foreground"/> (theme token by default, e.g. Hh.Text / Hh.Primary),
/// geometry is 24×24 stroke paths scaled uniformly (Stretch=Uniform semantics via Viewbox).
/// </summary>
public class HudIcon : Control
{
    public static readonly DependencyProperty IconKeyProperty = DependencyProperty.Register(
        nameof(IconKey), typeof(string), typeof(HudIcon),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIconChanged));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(HudIcon),
        new FrameworkPropertyMetadata(18.0, OnSizeChanged));

    static HudIcon()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(HudIcon), new FrameworkPropertyMetadata(typeof(HudIcon)));
    }

    public HudIcon()
    {
        SetResourceReference(ForegroundProperty, "Hh.Text");
        Width = Height = IconSize;
        SnapsToDevicePixels = true;
    }

    /// <summary>Icon key suffix (e.g. "shield", "arrow-left").</summary>
    public string IconKey { get => (string)GetValue(IconKeyProperty); set => SetValue(IconKeyProperty, value); }

    /// <summary>Square size in DIPs (14 / 16 / 18 / 20 / 24 typical).</summary>
    public double IconSize { get => (double)GetValue(IconSizeProperty); set => SetValue(IconSizeProperty, value); }

    private Path? _path;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _path = GetTemplateChild("PART_Path") as Path;
        RefreshGeometry();
    }

    private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((HudIcon)d).RefreshGeometry();

    private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var icon = (HudIcon)d;
        icon.Width = icon.Height = (double)e.NewValue;
    }

    private void RefreshGeometry()
    {
        if (_path is null) return;
        _path.Data = string.IsNullOrWhiteSpace(IconKey)
            ? null
            : Application.Current?.TryFindResource("Hh.Icon." + IconKey.Trim()) as Geometry;
        _path.Visibility = _path.Data is null ? Visibility.Hidden : Visibility.Visible;
    }
}
