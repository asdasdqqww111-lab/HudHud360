using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HudHud360.Domain.Ui;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// Builds the window-background brush for a customization: solid colour (the normal Hh.Bg brush, returned as null),
/// a two-colour gradient in the chosen direction, or a validated local image at the chosen fit/opacity.
/// Invalid or missing images degrade to null (the solid themed background stays) — never to a broken UI.
/// </summary>
public static class AppearanceBackgrounds
{
    public static Brush? BrushFor(AppearancePrefs prefs)
    {
        try
        {
            switch (prefs.BackgroundKind)
            {
                case AppearanceBackgroundKind.Gradient:
                {
                    var (sx, sy, ex, ey) = prefs.BgDirection switch
                    {
                        AppearanceGradientDirection.LeftToRight => (0d, 0d, 1d, 0d),
                        AppearanceGradientDirection.TopToBottom => (0d, 0d, 0d, 1d),
                        _ => (0d, 0d, 1d, 1d)
                    };
                    var gradient = new LinearGradientBrush(
                        ThemeService.ParseColor(prefs.BgStart, Colors.Black),
                        ThemeService.ParseColor(prefs.BgEnd, Colors.Gray),
                        new Point(sx, sy), new Point(ex, ey))
                    {
                        Opacity = Math.Clamp(prefs.BgOpacity, 0.15, 1)
                    };
                    gradient.Freeze();
                    return gradient;
                }
                case AppearanceBackgroundKind.Image:
                {
                    if (AppearanceValidator.ImageProblem(prefs.BgImagePath) is not null || prefs.BgImagePath is null)
                        return null;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.UriSource = new Uri(Path.GetFullPath(prefs.BgImagePath), UriKind.Absolute);
                    image.EndInit();
                    image.Freeze();
                    var brush = new ImageBrush(image)
                    {
                        Stretch = Enum.TryParse<Stretch>(prefs.BgStretch, out var stretch) ? stretch : Stretch.UniformToFill,
                        Opacity = Math.Clamp(prefs.BgOpacity, 0.15, 1)
                    };
                    brush.Freeze();
                    return brush;
                }
                default:
                    return null;
            }
        }
        catch (Exception)
        {
            return null; // any background problem falls back to the solid themed colour
        }
    }
}
