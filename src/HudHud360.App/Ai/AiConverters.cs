using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace HudHud360.App.Ai;

/// <summary>Converters for the AI assistant window.</summary>
public static class AiConverters
{
    public static readonly IValueConverter BoolVis = new FuncConverter(v => v is true ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter InverseBoolVis = new FuncConverter(v => v is true ? Visibility.Collapsed : Visibility.Visible);
    public static readonly IValueConverter InverseBool = new FuncConverter(v => v is true ? false : true);

    private sealed class FuncConverter(Func<object?, object> f) : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => f(value);
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
