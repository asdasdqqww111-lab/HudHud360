using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Layouts;
using HudHud360.Reporting.Layout;

namespace HudHud360.App.ReportStudio;

/// <summary>Report services for one open system session (library + generator share the platform DB for global templates).</summary>
public sealed class ReportServices
{
    public SystemSession S { get; }
    public ReportLibrary Library { get; }
    public ReportGenerator Generator { get; }

    public ReportServices(SystemSession s)
    {
        S = s;
        Library = new ReportLibrary(s.Sys, AppHost.Paths?.PlatformDb);
        Generator = new ReportGenerator(s.Sys, Library);
    }

    public global::HudHud360.Security.UserSession User => S.User;
}

internal static class ReportUi
{
    /// <summary>DIPs per PDF point (96 / 72).</summary>
    public const double DipPerPt = 96.0 / 72.0;

    public static BitmapSource Png(byte[] png)
    {
        using var ms = new global::System.IO.MemoryStream(png);
        var b = new BitmapImage();
        b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = ms; b.EndInit();
        b.Freeze();
        return b;
    }

    public static string Label(ElementKind k) => k switch
    {
        ElementKind.Text => "نص", ElementKind.Field => "حقل بيانات", ElementKind.Table => "جدول", ElementKind.Image => "صورة", ElementKind.Logo => "شعار",
        ElementKind.Rectangle => "مستطيل", ElementKind.Ellipse => "شكل بيضاوي", ElementKind.Line => "خط", ElementKind.Frame => "إطار", ElementKind.Icon => "رمز",
        ElementKind.Chart => "مخطط", ElementKind.Signature => "توقيع", ElementKind.Stamp => "ختم", ElementKind.Checkbox => "مربع اختيار",
        ElementKind.Barcode => "باركود", ElementKind.QrCode => "رمز QR", ElementKind.PageNumber => "رقم الصفحة", _ => k.ToString()
    };

    public static string Glyph(ElementKind k) => k switch
    {
        ElementKind.Text => "𝐓", ElementKind.Field => "﹛", ElementKind.Table => "▦", ElementKind.Image => "🖼", ElementKind.Logo => "◈",
        ElementKind.Rectangle => "▭", ElementKind.Ellipse => "◯", ElementKind.Line => "╱", ElementKind.Frame => "⬚", ElementKind.Icon => "★",
        ElementKind.Chart => "📊", ElementKind.Signature => "✍", ElementKind.Stamp => "⊚", ElementKind.Checkbox => "☑",
        ElementKind.Barcode => "║", ElementKind.QrCode => "⌗", ElementKind.PageNumber => "№", _ => "•"
    };

    public static string Label(BandKind k) => k switch
    {
        BandKind.Background => "الخلفية", BandKind.PageHeader => "رأس الصفحة", BandKind.ReportHeader => "رأس التقرير", BandKind.GroupHeader => "رأس المجموعة",
        BandKind.Detail => "التفاصيل", BandKind.GroupFooter => "تذييل المجموعة", BandKind.ReportFooter => "تذييل التقرير", BandKind.PageFooter => "تذييل الصفحة", _ => "قسم مخصص"
    };

    public static string Label(PageScope p) => p switch
    {
        PageScope.All => "كل الصفحات", PageScope.First => "الأولى فقط", PageScope.NotFirst => "عدا الأولى", PageScope.Last => "الأخيرة فقط",
        PageScope.NotLast => "عدا الأخيرة", PageScope.Odd => "الفردية", PageScope.Even => "الزوجية", _ => p.ToString()
    };

    public static string Label(DesignScope s) => s switch { DesignScope.Global => "عام (المنصة)", DesignScope.System => "النظام", _ => "شخصي" };

    public static string Label(WarningKind k) => k switch
    {
        WarningKind.Overflow => "تجاوز النص", WarningKind.OutOfArea => "خارج المساحة", WarningKind.Overlap => "تداخل", WarningKind.OutsideSafeArea => "المنطقة الآمنة",
        WarningKind.TallBlock => "كتلة طويلة", WarningKind.HiddenField => "حقل محجوب", WarningKind.Permission => "صلاحية", WarningKind.Data => "بيانات",
        WarningKind.Format => "تنسيق", WarningKind.Image => "صورة", WarningKind.Limit => "حد أقصى", _ => k.ToString()
    };

    public static ComboBox Combo<T>(IEnumerable<T> items, T selected, Func<T, string> label, Action<T> changed)
    {
        var list = items.ToList();
        var c = new ComboBox { MinWidth = 120 };
        foreach (var i in list) c.Items.Add(new ComboBoxItem { Content = label(i), Tag = i });
        c.SelectedIndex = Math.Max(0, list.FindIndex(x => EqualityComparer<T>.Default.Equals(x, selected)));
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is ComboBoxItem { Tag: T v }) changed(v); };
        return c;
    }

    public static ComboBox EnumCombo<T>(T selected, Func<T, string> label, Action<T> changed) where T : struct, Enum =>
        Combo(Enum.GetValues<T>(), selected, label, changed);

    /// <summary>Numeric box that commits on Enter / focus loss (invariant culture, clamped).</summary>
    public static TextBox Num(double value, Action<double> commit, double min = -10000, double max = 10000, double width = 70)
    {
        var tb = new TextBox { Text = value.ToString("0.##", global::System.Globalization.CultureInfo.InvariantCulture), Width = width, FlowDirection = FlowDirection.LeftToRight };
        void Apply()
        {
            if (double.TryParse(tb.Text.Replace(',', '.'), global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out var v))
            {
                v = Math.Clamp(v, min, max);
                if (Math.Abs(v - value) > 0.0001) { value = v; commit(v); }
            }
            tb.Text = value.ToString("0.##", global::System.Globalization.CultureInfo.InvariantCulture);
        }
        tb.LostKeyboardFocus += (_, _) => Apply();
        tb.KeyDown += (_, e) => { if (e.Key == global::System.Windows.Input.Key.Enter) Apply(); };
        return tb;
    }

    public static TextBox Str(string? value, Action<string> commit, bool multiline = false, double width = double.NaN)
    {
        var tb = new TextBox { Text = value ?? "", AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multiline ? 68 : 34, MaxHeight = multiline ? 240 : double.PositiveInfinity, Width = width };
        var last = tb.Text;
        void Apply() { if (tb.Text != last) { last = tb.Text; commit(tb.Text); } }
        tb.LostKeyboardFocus += (_, _) => Apply();
        if (!multiline) tb.KeyDown += (_, e) => { if (e.Key == global::System.Windows.Input.Key.Enter) Apply(); };
        return tb;
    }

    public static CheckBox Check(string label, bool value, Action<bool> commit)
    {
        var c = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 3, 0, 3) };
        c.Click += (_, _) => commit(c.IsChecked == true);
        return c;
    }

    public static FrameworkElement Field(string label, FrameworkElement editor, double labelWidth = 92)
    {
        var g = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var t = new TextBlock { Text = label, Width = labelWidth, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, ToolTip = label };
        DockPanel.SetDock(t, Dock.Left);
        g.Children.Add(t); g.Children.Add(editor);
        return g;
    }

    public static TextBlock Section(string title)
    {
        var t = Ui.Text(title, 13, bold: true);
        t.Margin = new Thickness(0, 10, 0, 4);
        return t;
    }

    public static SolidColorBrush Brush(string hex, byte alpha = 255)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var b = new SolidColorBrush(Color.FromArgb(alpha == 255 ? c.A : alpha, c.R, c.G, c.B));
            b.Freeze();
            return b;
        }
        catch (FormatException) { return Brushes.Gray; }
    }
}
