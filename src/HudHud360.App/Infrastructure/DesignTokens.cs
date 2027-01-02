using System.Windows;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// One semantic design-token layer for the whole platform (see docs/UI-Report-2.md).
/// Colours flow from the contrast-checked <see cref="ThemePalette"/> into the HUD.Txt.* brushes published by
/// <see cref="ThemeService.Apply"/>; spacing/radius tokens live in Platform.xaml (Hh.Space*, Hh.Radius*).
/// UI code must reference these tokens through DynamicResource — never a literal colour, size or font —
/// so a theme or appearance change propagates everywhere at once.
/// </summary>
public static class DesignTokens
{
    /// <summary>Canvas/primary background brush key.</summary>
    public const string BgCanvas = "Hud.Txt.BgCanvas";
    /// <summary>Raised surface (cards, panels) brush key.</summary>
    public const string BgSurface = "Hud.Txt.BgSurface";
    /// <summary>Elevated surface (menus, popups, hover) brush key.</summary>
    public const string BgElevated = "Hud.Txt.BgElevated";
    /// <summary>Subtle border brush key.</summary>
    public const string BorderSubtle = "Hud.Txt.BorderSubtle";
    /// <summary>Primary text brush key.</summary>
    public const string TextPrimary = "Hud.Txt.TextPrimary";
    /// <summary>Secondary text brush key (the storage-card / muted-label fix surface).</summary>
    public const string TextSecondary = "Hud.Txt.TextSecondary";
    /// <summary>Most-muted text brush key (disabled/placeholder grade).</summary>
    public const string TextMuted = "Hud.Txt.TextMuted";
    /// <summary>Brand primary (gold) brush key.</summary>
    public const string BrandPrimary = "Hud.Txt.BrandPrimary";
    /// <summary>Brand hover brush key.</summary>
    public const string BrandHover = "Hud.Txt.BrandHover";
    /// <summary>Text drawn on the brand fill brush key.</summary>
    public const string OnBrandText = "Hud.Txt.OnBrandText";
    /// <summary>Brand colour used as text brush key.</summary>
    public const string BrandText = "Hud.Txt.BrandText";
    /// <summary>Success brush key.</summary>
    public const string Success = "Hud.Txt.Success";
    /// <summary>Warning brush key.</summary>
    public const string Warning = "Hud.Txt.Warning";
    /// <summary>Danger brush key.</summary>
    public const string Danger = "Hud.Txt.Danger";
    /// <summary>Info brush key.</summary>
    public const string Info = "Hud.Txt.Info";
    /// <summary>Scrollbar track brush key.</summary>
    public const string ScrollTrack = "Hud.Txt.ScrollTrack";
    /// <summary>Scrollbar thumb brush key.</summary>
    public const string ScrollThumb = "Hud.Txt.ScrollThumb";
    /// <summary>Scrollbar thumb hover brush key.</summary>
    public const string ScrollHover = "Hud.Txt.ScrollHover";

    // Semantic button styles.
    /// <summary>Primary action button style key.</summary>
    public const string BtnPrimary = "Hud.Btn.Primary";
    /// <summary>Secondary (outlined) button style key.</summary>
    public const string BtnSecondary = "Hud.Btn.Secondary";
    /// <summary>Ghost (borderless) button style key.</summary>
    public const string BtnGhost = "Hud.Btn.Ghost";
    /// <summary>Danger button style key.</summary>
    public const string BtnDanger = "Hud.Btn.Danger";
    /// <summary>Danger ghost button style key.</summary>
    public const string BtnDangerGhost = "Hud.Btn.DangerGhost";

    /// <summary>Binds an element's Brush property to a design token (live theme switching).</summary>
    public static void SetBrush(DependencyObject element, DependencyProperty property, string tokenKey)
    {
        if (element is FrameworkElement fe) fe.SetResourceReference(property, tokenKey);
        else if (element is FrameworkContentElement fce) fce.SetResourceReference(property, tokenKey);
    }
}
