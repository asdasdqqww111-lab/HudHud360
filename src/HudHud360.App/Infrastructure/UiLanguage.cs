using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using HudHud360.Core.Localization;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// Applies the window's UI language to static UI text as elements load. Arabic text in code is the resource key
/// (see Core/Localization/en.json). Data-bound text and editable boxes are never touched, so user data is not altered.
/// </summary>
public static class UiLanguage
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded), true);
    }

    public static string Of(DependencyObject? d) => (d is null ? null : Window.GetWindow(d)) is HhWindow w ? w.UiLanguage : Loc.Arabic;

    public static string T(DependencyObject? context, string arabic) => Loc.T(arabic, Of(context));

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        var lang = Of(el);
        if (lang == Loc.Arabic) return;
        Translate(el, lang);
    }

    internal static void Translate(FrameworkElement el, string lang)
    {
        switch (el)
        {
            case TextBox or PasswordBox or RichTextBox:
                break;
            case TextBlock tb when !BindingOperations.IsDataBound(tb, TextBlock.TextProperty) && tb.Inlines.Count <= 1:
                if (Loc.TryTranslate(tb.Text, lang, out var t)) tb.Text = t;
                break;
            case HeaderedContentControl hc:
                if (hc.Header is string h && !BindingOperations.IsDataBound(hc, HeaderedContentControl.HeaderProperty) && Loc.TryTranslate(h, lang, out var th)) hc.Header = th;
                if (hc.Content is string hcs && !BindingOperations.IsDataBound(hc, ContentControl.ContentProperty) && Loc.TryTranslate(hcs, lang, out var thc)) hc.Content = thc;
                break;
            case HeaderedItemsControl hi when hi.Header is string hh && !BindingOperations.IsDataBound(hi, HeaderedItemsControl.HeaderProperty):
                if (Loc.TryTranslate(hh, lang, out var thh)) hi.Header = thh;
                break;
            case Window w:
                if (Loc.TryTranslate(w.Title, lang, out var wt)) w.Title = wt;
                break;
            case ContentControl cc when cc.Content is string s && !BindingOperations.IsDataBound(cc, ContentControl.ContentProperty):
                if (Loc.TryTranslate(s, lang, out var tc)) cc.Content = tc;
                break;
        }
        if (el.ToolTip is string tip && Loc.TryTranslate(tip, lang, out var tt)) el.ToolTip = tt;
    }
}
