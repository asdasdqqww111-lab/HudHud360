using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace HudHud360.App.Infrastructure;

/// <summary>Shared card painting helpers (Phase 4): opaque token-tinted brushes (12% mix toward the surface,
/// alpha always FF so the no-alpha-background audit stays green) and chip construction.</summary>
internal static class CardPaint
{
    public static Color TokenColor(string token, Color fallback)
    {
        var brush = Application.Current?.TryFindResource(token) as SolidColorBrush;
        return brush?.Color ?? fallback;
    }

    /// <summary>Opaque blend of <paramref name="fg"/> toward <paramref name="bg"/> by <paramref name="t"/> (0..1).</summary>
    public static SolidColorBrush Blend(string token, double t = 0.12)
    {
        var fg = TokenColor(token, Colors.Gray);
        var bg = TokenColor("Hh.Surface", Color.FromRgb(0x16, 0x18, 0x1D));
        var blended = Color.FromRgb(
            (byte)Math.Round(fg.R + (bg.R - fg.R) * (1 - t)),
            (byte)Math.Round(fg.G + (bg.G - fg.G) * (1 - t)),
            (byte)Math.Round(fg.B + (bg.B - fg.B) * (1 - t)));
        return new SolidColorBrush(blended) { };
    }

    public static Border Chip(string text, string token, double fontSize = 12)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2, 8, 2),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Blend(token)
        };
        border.SetResourceReference(Border.BorderBrushProperty, token);
        var tb = Ui.Text(text, fontSize, bold: true);
        tb.SetResourceReference(TextBlock.ForegroundProperty, token);
        border.Child = tb;
        return border;
    }
}

/// <summary>
/// Settings/data card (Phase 4): fixed header (32×32 icon badge + 15px SemiBold title + secondary description),
/// ordered RTL body, unified footer for action buttons (placed at the row start by default).
/// Padding 20, radius from Hh.CardRadius, hairline Hh.Border. No nested outer frame — the host page stays flat.
/// </summary>
public class SettingsCard : Border
{
    public static readonly DependencyProperty HeaderTitleProperty = DependencyProperty.Register(nameof(HeaderTitle), typeof(string), typeof(SettingsCard), new PropertyMetadata(""));
    public static readonly DependencyProperty HeaderDescriptionProperty = DependencyProperty.Register(nameof(HeaderDescription), typeof(string), typeof(SettingsCard), new PropertyMetadata(""));
    public static readonly DependencyProperty IconKeyProperty = DependencyProperty.Register(nameof(IconKey), typeof(string), typeof(SettingsCard), new PropertyMetadata("settings", OnHeaderChanged));
    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(nameof(Body), typeof(UIElement), typeof(SettingsCard), new PropertyMetadata(null, OnBodyChanged));
    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(nameof(Footer), typeof(UIElement), typeof(SettingsCard), new PropertyMetadata(null, OnBodyChanged));

    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _desc = Ui.Text("", 12.5, muted: true, wrap: true);
    private readonly HudIcon _icon = new() { IconSize = 18 };
    private readonly StackPanel _bodyHost = new();
    private readonly DockPanel _footerHost = new() { Margin = new Thickness(0, 10, 0, 0) };

    public SettingsCard()
    {
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(20);
        SetResourceReference(BackgroundProperty, "Hh.Surface");
        SetResourceReference(BorderBrushProperty, "Hh.Border");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Text");
        _icon.SetResourceReference(Control.ForegroundProperty, "Hh.Primary");

        var badge = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 10, 0),
            Background = CardPaint.Blend("Hh.Primary"), VerticalAlignment = VerticalAlignment.Top
        };
        badge.Child = new Border { Child = _icon, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var headText = new StackPanel { Children = { _title, _desc } };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(badge, Dock.Left);
        header.Children.Add(badge);
        header.Children.Add(headText);

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_footerHost, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(_footerHost);
        root.Children.Add(_bodyHost);
        Child = root;
    }

    public string HeaderTitle { get => (string)GetValue(HeaderTitleProperty); set { SetValue(HeaderTitleProperty, value); _title.Text = value; } }
    public string HeaderDescription { get => (string)GetValue(HeaderDescriptionProperty); set { SetValue(HeaderDescriptionProperty, value); _desc.Text = value; _desc.Visibility = string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible; } }
    public string IconKey { get => (string)GetValue(IconKeyProperty); set => SetValue(IconKeyProperty, value); }
    public UIElement? Body { get => (UIElement?)GetValue(BodyProperty); set => SetValue(BodyProperty, value); }
    public UIElement? Footer { get => (UIElement?)GetValue(FooterProperty); set => SetValue(FooterProperty, value); }

    private static void OnHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((SettingsCard)d)._icon.IconKey = e.NewValue as string ?? "";
    private static void OnBodyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (SettingsCard)d;
        if (e.Property == BodyProperty) { card._bodyHost.Children.Clear(); if (e.NewValue is UIElement el) card._bodyHost.Children.Add(el); }
        else { card._footerHost.Children.Clear(); if (e.NewValue is UIElement el) card._footerHost.Children.Add(el); }
    }
}

/// <summary>
/// KPI card (Phase 4): 36×36 rounded semantic icon badge (12% opaque tint), secondary title, large tabular
/// value (28px Bold, no bullet glued to the icon), delta/context line in Success/Danger, and a source chip
/// (e.g. «العدد · المستندات»). Designed for dashboards and the screen designer canvas.
/// </summary>
public class KpiCard : Border
{
    public static readonly DependencyProperty TitleTextProperty = DependencyProperty.Register(nameof(TitleText), typeof(string), typeof(KpiCard), new PropertyMetadata("", OnTextChanged));
    public static readonly DependencyProperty ValueTextProperty = DependencyProperty.Register(nameof(ValueText), typeof(string), typeof(KpiCard), new PropertyMetadata("0", OnTextChanged));
    public static readonly DependencyProperty DeltaTextProperty = DependencyProperty.Register(nameof(DeltaText), typeof(string), typeof(KpiCard), new PropertyMetadata("", OnTextChanged));
    public static readonly DependencyProperty DeltaNegativeProperty = DependencyProperty.Register(nameof(DeltaNegative), typeof(bool), typeof(KpiCard), new PropertyMetadata(false, OnTextChanged));
    public static readonly DependencyProperty SourceTextProperty = DependencyProperty.Register(nameof(SourceText), typeof(string), typeof(KpiCard), new PropertyMetadata("", OnTextChanged));
    public static readonly DependencyProperty IconKeyProperty = DependencyProperty.Register(nameof(IconKey), typeof(string), typeof(KpiCard), new PropertyMetadata("chart-bar", OnTextChanged));
    public static readonly DependencyProperty AccentTokenProperty = DependencyProperty.Register(nameof(AccentToken), typeof(string), typeof(KpiCard), new PropertyMetadata("Hh.Primary", OnTextChanged));

    private readonly TextBlock _title = new() { FontSize = 12.5 };
    private readonly TextBlock _value = new() { FontSize = 28, FontWeight = FontWeights.Bold };
    private readonly TextBlock _delta = new() { FontSize = 12 };
    private readonly TextBlock _source = new() { FontSize = 12 };
    private readonly Border _badge = new() { Width = 36, Height = 36, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 10, 0) };
    private readonly HudIcon _icon = new() { IconSize = 20 };

    public KpiCard()
    {
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(16);
        SetResourceReference(BackgroundProperty, "Hh.Surface");
        SetResourceReference(BorderBrushProperty, "Hh.Border");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Muted");
        _value.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Text");
        Typography.SetNumeralAlignment(_value, FontNumeralAlignment.Tabular);
        _icon.SetResourceReference(Control.ForegroundProperty, "Hh.Primary");
        _badge.Child = new Border { Child = _icon, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _value, _delta } };
        var top = new DockPanel();
        DockPanel.SetDock(_badge, Dock.Left);
        top.Children.Add(_badge);
        top.Children.Add(stack);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        var sourceRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        sourceRow.Children.Add(_source);
        root.Children.Add(sourceRow);
        root.Children.Add(top);
        Child = root;
        Refresh();
    }

    public string TitleText { get => (string)GetValue(TitleTextProperty); set => SetValue(TitleTextProperty, value); }
    public string ValueText { get => (string)GetValue(ValueTextProperty); set => SetValue(ValueTextProperty, value); }
    public string DeltaText { get => (string)GetValue(DeltaTextProperty); set => SetValue(DeltaTextProperty, value); }
    public bool DeltaNegative { get => (bool)GetValue(DeltaNegativeProperty); set => SetValue(DeltaNegativeProperty, value); }
    public string SourceText { get => (string)GetValue(SourceTextProperty); set => SetValue(SourceTextProperty, value); }
    public string IconKey { get => (string)GetValue(IconKeyProperty); set => SetValue(IconKeyProperty, value); }
    public string AccentToken { get => (string)GetValue(AccentTokenProperty); set => SetValue(AccentTokenProperty, value); }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs _) => ((KpiCard)d).Refresh();

    private void Refresh()
    {
        _title.Text = TitleText;
        _value.Text = ValueText;
        _delta.Text = DeltaText;
        _delta.Visibility = string.IsNullOrWhiteSpace(DeltaText) ? Visibility.Collapsed : Visibility.Visible;
        _delta.SetResourceReference(TextBlock.ForegroundProperty, DeltaNegative ? "Hh.Danger" : "Hh.Success");
        _source.Text = SourceText;
        _source.Visibility = string.IsNullOrWhiteSpace(SourceText) ? Visibility.Collapsed : Visibility.Visible;
        _source.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Muted");
        _icon.IconKey = IconKey;
        _icon.SetResourceReference(Control.ForegroundProperty, AccentToken);
        _badge.Background = CardPaint.Blend(AccentToken);
    }
}

/// <summary>One field row inside an <see cref="EntityCard"/> (PK/FK badges + type label).</summary>
public sealed record EntityFieldRow(string Name, string TypeLabelAr, bool IsPrimaryKey, bool IsForeignKey);

/// <summary>
/// Entity (table) card for the Relationship Studio ERD (Phase 4): 3px top accent stripe by table kind,
/// Arabic name + LTR mono code name + field-count chip, abbreviated field list with PK/FK badges,
/// expand/collapse persisted by the host (view state). The toggle handles its own preview mouse-down so
/// canvas dragging from the card body is unaffected.
/// </summary>
public class EntityCard : Border
{
    public static readonly DependencyProperty TableTitleProperty = DependencyProperty.Register(nameof(TableTitle), typeof(string), typeof(EntityCard), new PropertyMetadata("", OnRebuild));
    public static readonly DependencyProperty CodeNameProperty = DependencyProperty.Register(nameof(CodeName), typeof(string), typeof(EntityCard), new PropertyMetadata("", OnRebuild));
    public static readonly DependencyProperty FieldCountTextProperty = DependencyProperty.Register(nameof(FieldCountText), typeof(string), typeof(EntityCard), new PropertyMetadata("", OnRebuild));
    public static readonly DependencyProperty AccentTokenProperty = DependencyProperty.Register(nameof(AccentToken), typeof(string), typeof(EntityCard), new PropertyMetadata("Hh.Primary", OnRebuild));
    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(nameof(IsExpanded), typeof(bool), typeof(EntityCard), new PropertyMetadata(false, OnRebuild));

    private readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _code = new() { FontSize = 12, FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Right };
    private readonly TextBlock _count = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
    private readonly StackPanel _fields = new() { Margin = new Thickness(8, 4, 8, 6) };
    private readonly TextBlock _toggle = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 8, 8), Cursor = System.Windows.Input.Cursors.Hand };
    private readonly Border _stripe = new() { Height = 3 };

    public EntityCard()
    {
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(0);
        ClipToBounds = true;
        SetResourceReference(BackgroundProperty, "Hh.Surface");
        SetResourceReference(BorderBrushProperty, "Hh.Border");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Text");
        _code.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Muted");
        _code.FontFamily = new FontFamily("Consolas");
        _toggle.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Primary");
        _toggle.PreviewMouseLeftButtonDown += (_, e) => { e.Handled = true; IsExpanded = !IsExpanded; ExpandedToggled?.Invoke(this, IsExpanded); };
        _toggle.ToolTip = "طي/توسيع قائمة الحقول";

        var countChip = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 2), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4, 0, 0, 0) };
        countChip.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        countChip.SetResourceReference(Border.BackgroundProperty, "Hh.Surface2");
        countChip.Child = _count;
        _count.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Muted");

        var head = new DockPanel { Margin = new Thickness(8, 6, 8, 0) };
        DockPanel.SetDock(countChip, Dock.Left);
        head.Children.Add(countChip);
        var headText = new StackPanel { Children = { _title, _code } };
        head.Children.Add(headText);

        var root = new DockPanel();
        DockPanel.SetDock(_stripe, Dock.Top);
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(_toggle, Dock.Bottom);
        root.Children.Add(_stripe);
        root.Children.Add(head);
        root.Children.Add(_toggle);
        root.Children.Add(_fields);
        Child = root;
    }

    public string TableTitle { get => (string)GetValue(TableTitleProperty); set => SetValue(TableTitleProperty, value); }
    public string CodeName { get => (string)GetValue(CodeNameProperty); set => SetValue(CodeNameProperty, value); }
    public string FieldCountText { get => (string)GetValue(FieldCountTextProperty); set => SetValue(FieldCountTextProperty, value); }
    public string AccentToken { get => (string)GetValue(AccentTokenProperty); set => SetValue(AccentTokenProperty, value); }
    public bool IsExpanded { get => (bool)GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }

    /// <summary>Field rows (host-assigned plain collection; rebuild happens on assignment via <see cref="Fields"/>).</summary>
    public IReadOnlyList<EntityFieldRow> Fields { get; private set; } = [];
    public void SetFields(IEnumerable<EntityFieldRow> fields) { Fields = fields.ToList(); Rebuild(); }

    /// <summary>Collapsed preview count.</summary>
    public int CollapsedCount { get; set; } = 5;

    public event EventHandler<bool>? ExpandedToggled;

    private static void OnRebuild(DependencyObject d, DependencyPropertyChangedEventArgs _) => ((EntityCard)d).Rebuild();

    private void Rebuild()
    {
        _title.Text = TableTitle;
        _code.Text = CodeName;
        _count.Text = FieldCountText;
        _stripe.SetResourceReference(BackgroundProperty, AccentToken);
        _fields.Children.Clear();
        var visible = IsExpanded ? Fields : Fields.Take(CollapsedCount);
        foreach (var f in visible)
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var badges = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (f.IsPrimaryKey) badges.Children.Add(Badge("PK", "Hh.Primary"));
            if (f.IsForeignKey) badges.Children.Add(Badge("FK", "Hh.Accent"));
            if (badges.Children.Count > 0) { DockPanel.SetDock(badges, Dock.Left); row.Children.Add(badges); }
            var type = Ui.Text(f.TypeLabelAr, 12, muted: true);
            DockPanel.SetDock(type, Dock.Right);
            row.Children.Add(type);
            var name = Ui.Text(f.Name, 12);
            name.TextWrapping = TextWrapping.NoWrap;
            row.Children.Add(name);
            _fields.Children.Add(row);
        }
        var hidden = Fields.Count - visible.Count();
        _toggle.Text = IsExpanded ? "▴ طي" : hidden > 0 ? $"▾ عرض الكل ({Fields.Count})" : "";
        _toggle.Visibility = Fields.Count > CollapsedCount ? Visibility.Visible : Visibility.Collapsed;
    }

    private static UIElement Badge(string text, string token)
    {
        var b = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(0, 0, 4, 0), Background = CardPaint.Blend(token) };
        var tb = Ui.Text(text, 12, bold: true);
        tb.SetResourceReference(TextBlock.ForegroundProperty, token);
        b.Child = tb;
        return b;
    }
}
