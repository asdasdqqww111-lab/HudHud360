using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace HudHud360.App.Manager;

public static class Converters
{
    public static readonly IValueConverter PositiveToVisible = new FuncConverter(v => v is int i && i > 0 ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter ZeroToVisible = new FuncConverter(v => v is 0 ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter HasSelection = new FuncConverter(v => v is not null && v != DependencyProperty.UnsetValue);
    public static readonly IValueConverter TileWidth = new FuncConverter(v =>
    {
        var width = v is double w && w > 0 && double.IsFinite(w) ? w : 320;
        return Math.Max(1, Math.Floor((width - 2) / Math.Max(1, Math.Floor(width / 318))));
    });
    public static readonly IValueConverter FalseToVisible = new FuncConverter(v => v is false ? Visibility.Visible : Visibility.Collapsed);

    private sealed class FuncConverter(Func<object?, object> f) : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => f(value);
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
