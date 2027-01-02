using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using HudHud360.Core.Common;

namespace HudHud360.App.Infrastructure;

/// <summary>Base window: Arabic RTL, themed, platform icon. Dialogs close with Esc.</summary>
public class HhWindow : Window
{
    /// <summary>"ar" (default) or "en". Static UI text is translated through <see cref="UiLanguage"/>.</summary>
    public string UiLanguage { get; set; } = Core.Localization.Loc.Arabic;

    public HhWindow(string title, double width = 900, double height = 640, bool dialog = false)
    {
        Title = title;
        var bounds = SystemParameters.WorkArea;
        Width = Math.Min(width, bounds.Width); Height = Math.Min(height, bounds.Height);
        FlowDirection = FlowDirection.RightToLeft;
        SetResourceReference(BackgroundProperty, "Hh.Bg");
        SetResourceReference(ForegroundProperty, "Hh.Text");
        SetResourceReference(FontFamilyProperty, "Hh.Font");
        SetResourceReference(FontSizeProperty, "Hh.BodySize");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Icon = Ui.WindowIcon;
        var owner = Ui.ActiveWindow;
        if (owner is not null && owner != this && owner.IsLoaded) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        // dialogs inherit the language and direction of the window that opened them (e.g. an English LTR runtime)
        if (owner is HhWindow ho && owner != this) { UiLanguage = ho.UiLanguage; FlowDirection = ho.FlowDirection; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (dialog)
        {
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; } };
        }
        else ResizeMode = ResizeMode.CanResize; // uniform window policy: every platform window may resize
        // UI Kit motion: gentle fade-in on show, instantly skipped when the saved appearance disables motion.
        Loaded += (_, _) => { try { HudMotion.WindowShown(this); } catch (Exception) { /* motion must never block a window */ } };
        try { WindowChromeHelper.Track(this); } catch (Exception) { /* chrome tracking must never block a window */ }
    }
}

/// <summary>Shared UI helpers: themed dialogs, file pickers, element builders and the central "run with error handling" wrapper.</summary>
public static class Ui
{
    // The first font contains ONLY command symbols. IDs, translations, and persisted icons remain Unicode.
    private static readonly Uri FontBase = new("pack://application:,,,/");
    // Fallback chain (root-cause fix for tofu boxes on Arabic digits/separators, v1.5.0):
    // HudHud Symbols (command glyphs) -> Tajawal (embedded subset: NO ٫/٬ separators, NO extended digits)
    // -> Noto Naskh Arabic (embedded FULL font: Arabic-Indic digits, ٫ ٬ ٪, extended digits) -> user face
    // -> system fonts present on every Windows install. WPF falls back per-glyph along this chain.
    public static FontFamily InterfaceFont(string? face = null) => new(FontBase,
        "./Themes/Symbols/#HudHud Symbols, ./Themes/Fonts/#Tajawal, ./Themes/Fonts/#Noto Naskh Arabic, " + (string.IsNullOrWhiteSpace(face) ? "" : face + ", ") + "Segoe UI, Arabic Typesetting, Traditional Arabic, Noto Sans Arabic, Tahoma, Arial");

    public static void Debounce(TextBox input, Action action, int delay = 220)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delay) };
        timer.Tick += (_, _) => { timer.Stop(); if (input.IsLoaded) Run(action); };
        input.TextChanged += (_, _) => { timer.Stop(); if (input.IsLoaded) timer.Start(); };
        input.Unloaded += (_, _) => timer.Stop();
    }

    private static ImageSource? _icon;
    private static ImageSource? _windowIcon;
    /// <summary>Fallback for the Windows icon only. In-content logos follow theme resources.</summary>
    public static ImageSource? AppIcon => _icon ??= Load("pack://application:,,,/Assets/logo.png");
    /// <summary>Multi-resolution .ico for window title bars and the taskbar (crisp 16/20/24/32 px frames instead of a scaled PNG).</summary>
    public static ImageSource? WindowIcon => _windowIcon ??= LoadIcon("pack://application:,,,/Assets/HudHud360.ico") ?? AppIcon;
    /// <summary>Compact, transparent bird and 360 without a separate caption.</summary>
    public static Image BrandMark(double size)
    {
        var img = new Image { Width = size * 1.6, Height = size, Stretch = Stretch.Uniform,
            FlowDirection = FlowDirection.LeftToRight, SnapsToDevicePixels = true };
        img.SetResourceReference(Image.SourceProperty, "Hh.BrandMark");
        System.Windows.Automation.AutomationProperties.SetName(img, Brand.Name);
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    /// <summary>
    /// The FULL product logo (all elements, safe transparent margins) for the splash screen, login, main
    /// interface and About. <c>Stretch="Uniform"</c> with no fixed Height, so WPF auto-sizes the element to
    /// the logo's aspect ratio — it is never stretched, distorted or cropped. <c>UniformToFill</c>/<c>Fill</c>
    /// are deliberately never used.
    /// </summary>
    public static Image BrandFull(double maxWidth)
    {
        var img = new Image
        {
            FlowDirection = FlowDirection.LeftToRight,
            MaxWidth = maxWidth,
            Stretch = Stretch.Uniform,           // never crop: preserves aspect, fits inside maxWidth
            SnapsToDevicePixels = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        img.SetResourceReference(Image.SourceProperty, "Hh.BrandFull");
        System.Windows.Automation.AutomationProperties.SetName(img, Brand.Name);
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    private static ImageSource? LoadIcon(string uri)
    {
        try { var f = BitmapFrame.Create(new Uri(uri, UriKind.Absolute)); return f; }
        catch (Exception ex) when (ex is System.IO.IOException or UriFormatException or NotSupportedException or System.IO.FileFormatException) { Debug.WriteLine(ex.Message); return null; }
    }
    public static Window? ActiveWindow => Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    public static ImageSource? Load(string uri)
    {
        try { var b = new BitmapImage(new Uri(uri, UriKind.RelativeOrAbsolute)); b.Freeze(); return b; }
        catch (Exception ex) when (ex is System.IO.IOException or UriFormatException or NotSupportedException) { Debug.WriteLine(ex.Message); return null; }
    }

    public static ImageSource? LoadFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path)) return null;
        try
        {
            var b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.CreateOptions = BitmapCreateOptions.IgnoreImageCache; b.UriSource = new Uri(path); b.EndInit(); b.Freeze();
            return b;
        }
        catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException or UriFormatException) { Debug.WriteLine(ex.Message); return null; }
    }

    // ---------- error-safe execution ----------
    /// <summary>Runs an action; a sensitive platform operation asks for the password once (re-authentication) and is retried.</summary>
    public static void Run(Action action, string? context = null)
    {
        try { action(); }
        catch (Engines.Security.ReauthenticationRequiredException rx) when (AppHost.Reauthenticate(rx.Operation))
        {
            try { action(); }
            catch (Exception ex) { ErrorHandler.Handle(ex, context); }
        }
        catch (Exception ex) { ErrorHandler.Handle(ex, context); }
    }

    public static async Task RunAsync(Func<Task> action, string? context = null)
    {
        try { await action(); }
        catch (Exception ex) { ErrorHandler.Handle(ex, context); }
    }

    /// <summary>Runs a potentially long operation off the UI thread with a wait cursor; errors are handled centrally.
    /// Sensitive platform operations are authorized before any work starts, so retrying after re-authentication is safe.</summary>
    public static async Task<T?> Busy<T>(Func<T> work, string? context = null)
    {
        Mouse.OverrideCursor = Cursors.Wait;
        try { return await Task.Run(work); }
        catch (Engines.Security.ReauthenticationRequiredException rx)
        {
            Mouse.OverrideCursor = null;
            if (!AppHost.Reauthenticate(rx.Operation)) return default;
            Mouse.OverrideCursor = Cursors.Wait;
            try { return await Task.Run(work); }
            catch (Exception ex) { ErrorHandler.Handle(ex, context); return default; }
        }
        catch (Exception ex) { ErrorHandler.Handle(ex, context); return default; }
        finally { Mouse.OverrideCursor = null; }
    }

    // ---------- dialogs ----------
    public static void Info(string message, string title = Brand.Name) => MessageDialog(title, message, "ℹ", false, "حسناً", null);
    public static void Error(string message, string title = "خطأ") => MessageDialog(title, message, "⚠", true, "حسناً", null);
    public static bool Confirm(string message, string title = "تأكيد", bool danger = false, string yes = "نعم", string no = "إلغاء") =>
        MessageDialog(title, message, danger ? "⚠" : "?", danger, yes, no);

    private static bool MessageDialog(string title, string message, string glyph, bool danger, string ok, string? cancel)
    {
        var w = new HhWindow(title, 480, 240, true) { SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.CanResizeWithGrip };
        message = Core.Localization.Loc.T(message, w.UiLanguage);
        var icon = new TextBlock { Text = glyph, FontSize = 30, Margin = new Thickness(0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        icon.SetResourceReference(TextBlock.ForegroundProperty, danger ? "Hh.Danger" : "Hh.PrimaryText");
        var text = new TextBox { Text = message, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(12, 0, 0, 0) };
        var top = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon); top.Children.Add(text);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(14, 0, 14, 14) };
        var okBtn = Btn(ok, () => w.DialogResult = true, danger ? "Hh.DangerButton" : "Hh.PrimaryButton");
        okBtn.IsDefault = cancel is null || !danger; okBtn.MinWidth = 90;
        buttons.Children.Add(okBtn);
        if (cancel is not null) { var c = Btn(cancel, () => w.DialogResult = false); c.IsCancel = true; c.MinWidth = 90; buttons.Children.Add(c); }
        w.Content = new StackPanel { Children = { top, buttons } };
        return w.ShowDialog() == true;
    }

    public static string? Prompt(string title, string label, string? initial = null, bool multiline = false)
    {
        var box = new TextBox { Text = initial ?? "", AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multiline ? 120 : 30 };
        var dlg = new FormDialog(title, 460);
        dlg.Add(label, box);
        dlg.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return dlg.ShowDialog() == true ? box.Text : null;
    }

    public static string? PromptPassword(string title, string label, bool confirm = false, int minLength = 0)
    {
        var p1 = new PasswordBox(); var p2 = new PasswordBox();
        var dlg = new FormDialog(title, 420);
        dlg.Add(label, p1);
        if (confirm) dlg.Add("تأكيد كلمة المرور", p2);
        dlg.Validate = () => confirm && p1.Password != p2.Password ? "كلمتا المرور غير متطابقتين." : p1.Password.Length < minLength ? $"يجب ألا تقل كلمة المرور عن {minLength} أحرف." : null;
        dlg.Loaded += (_, _) => p1.Focus();
        return dlg.ShowDialog() == true ? p1.Password : null;
    }

    public static T? Choose<T>(string title, string label, IEnumerable<T> items, Func<T, string>? display = null) where T : class
    {
        var list = items.ToList();
        var lb = new ListBox { Height = 280, DisplayMemberPath = null };
        foreach (var i in list) lb.Items.Add(new ListBoxItem { Content = display?.Invoke(i) ?? i.ToString(), Tag = i, Padding = new Thickness(6, 4, 6, 4) });
        if (lb.Items.Count > 0) lb.SelectedIndex = 0;
        var dlg = new FormDialog(title, 460);
        if (list.Count > 7)
        {
            // long pickers get a search box (type to filter, Down to move into the list, Enter to choose)
            var search = new TextBox();
            Hint.SetText(search, "بحث…");
            search.TextChanged += (_, _) =>
            {
                var q = search.Text.Trim();
                foreach (ListBoxItem it in lb.Items) it.Visibility = q.Length == 0 || (it.Content as string ?? "").Contains(q, StringComparison.CurrentCultureIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
                if (lb.SelectedItem is ListBoxItem { Visibility: Visibility.Collapsed } || lb.SelectedItem is null)
                    lb.SelectedItem = lb.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Visibility == Visibility.Visible);
            };
            search.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Down && lb.SelectedItem is ListBoxItem sel) { sel.Focus(); e.Handled = true; }
                else if (e.Key == Key.Enter && lb.SelectedItem is not null) { dlg.DialogResult = true; e.Handled = true; }
            };
            dlg.Add(label, search);
            dlg.Loaded += (_, _) => search.Focus();
            dlg.AddElement(lb);
        }
        else dlg.Add(label, lb);
        lb.MouseDoubleClick += (_, _) => { if (lb.SelectedItem is not null) dlg.DialogResult = true; };
        return dlg.ShowDialog() == true ? (lb.SelectedItem as ListBoxItem)?.Tag as T : null;
    }

    public const string FilterAll = "كل الملفات|*.*";
    public static string? OpenFile(string filter, string title = "اختيار ملف")
    {
        var d = new OpenFileDialog { Filter = filter, Title = title, CheckFileExists = true };
        return d.ShowDialog(ActiveWindow) == true ? d.FileName : null;
    }
    public static string? SaveFile(string filter, string defaultName, string title = "حفظ باسم")
    {
        var d = new SaveFileDialog { Filter = filter, FileName = defaultName, Title = title, AddExtension = true, OverwritePrompt = true };
        return d.ShowDialog(ActiveWindow) == true ? d.FileName : null;
    }
    public static string? PickFolder(string title = "اختيار مجلد")
    {
        var d = new OpenFolderDialog { Title = title };
        return d.ShowDialog(ActiveWindow) == true ? d.FolderName : null;
    }

    /// <summary>
    /// Opens a file/folder/URL with its associated external program. Executable and script types are
    /// always refused; unknown types and external links need an explicit confirmation (HH-016 — the
    /// verdict logic itself lives in <see cref="Core.Common.ShellOpenGuard"/> and is unit-tested).
    /// </summary>
    public static void OpenWithShell(string path)
    {
        Run(() =>
        {
            var (verdict, reason) = Core.Common.ShellOpenGuard.Evaluate(path);
            if (verdict == Core.Common.ShellOpenGuard.Verdict.Block)
                throw new HudHudException(ErrorCategory.Security, $"لا يُفتح هذا النوع من العناصر من داخل {Brand.Name} ({reason})\n{path}");
            if (verdict == Core.Common.ShellOpenGuard.Verdict.Confirm &&
                !Confirm($"سيُفتح العنصر التالي بالبرنامج المرتبط به في Windows.\n{reason}\n\n{path}\n\nمتابعة؟", "فتح خارجي", yes: "فتح"))
                return;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }, "فتح ملف");
    }

    // ---------- element builders ----------
    /// <summary>Smallest font size used for any UI text (readability rule, see docs/UI-Report.md). Callers asking for less get this.</summary>
    public const double MinFontSize = DesignMetrics.Minimum;

    public static TextBlock Text(string text, double size = 14, bool bold = false, bool muted = false, bool wrap = true)
    {
        var t = new TextBlock { Text = text, FontSize = Math.Max(size, MinFontSize), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        if (DesignMetrics.Role(size, bold, muted) is { } role) t.SetResourceReference(TextBlock.FontSizeProperty, role);
        t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "Hh.Muted" : "Hh.Text");
        return t;
    }

    /// <summary>Secondary text colour from the theme (contrast-checked). Replaces Opacity-dimmed text, which fails WCAG on dark backgrounds.</summary>
    public static T Muted<T>(T element) where T : FrameworkElement
    {
        element.SetResourceReference(TextElement.ForegroundProperty, "Hh.Muted");
        return element;
    }

    public static TextBlock Title(string text) { var t = Text(text, 21, true, wrap: true); t.Margin = new Thickness(0, 0, 0, 10); return t; }

    public static Button Btn(string text, Action onClick, string? style = null, string? tooltip = null)
    {
        var b = new Button { Content = text == "…" ? "⋯" : text, ToolTip = tooltip };
        if (!string.IsNullOrWhiteSpace(tooltip) && !text.Any(char.IsLetterOrDigit))
            System.Windows.Automation.AutomationProperties.SetName(b, tooltip);
        if (style is not null) b.SetResourceReference(FrameworkElement.StyleProperty, style);
        b.Click += (_, _) => Run(onClick, text);
        return b;
    }

    public static WrapPanel Row(params UIElement[] children)
    {
        var s = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    public static StackPanel Col(params UIElement[] children)
    {
        var s = new StackPanel();
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    public static Border Card(UIElement child, Thickness? margin = null)
    {
        var b = new Border { Child = child };
        b.SetResourceReference(FrameworkElement.StyleProperty, "Hh.Card");
        if (margin is { } m) b.Margin = m;
        return b;
    }

    public static FrameworkElement Labeled(string label, FrameworkElement element, double labelWidth = 150)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = Text(label, 13, muted: true, wrap: true);
        System.Windows.Automation.AutomationProperties.SetLabeledBy(element, l);
        Grid.SetColumn(element, 1);
        g.Children.Add(l); g.Children.Add(element);
        return g;
    }

    public static Brush BrushOf(string key) => (Brush)Application.Current.Resources[key];

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} بايت",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} ك.ب",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} م.ب",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.##} ج.ب"
    };
}

/// <summary>Simple labeled-fields dialog with OK/Cancel and an optional validation callback.</summary>
public sealed class FormDialog : HhWindow
{
    private readonly StackPanel _fields = new() { Margin = new Thickness(18, 16, 18, 8) };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(18, 0, 18, 6), Visibility = Visibility.Collapsed };
    public Func<string?>? Validate { get; set; }
    public Button OkButton { get; }

    public FormDialog(string title, double width = 520, string ok = "موافق") : base(title, width, 300, true)
    {
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        _error.SetResourceReference(TextBlock.StyleProperty, "Hh.TypeError");
        OkButton = Ui.Btn(ok, Accept, "Hh.PrimaryButton"); OkButton.IsDefault = true; OkButton.MinWidth = 90;
        var cancel = Ui.Btn("إلغاء", () => DialogResult = false); cancel.IsCancel = true; cancel.MinWidth = 90;
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(14, 4, 14, 14), Children = { OkButton, cancel } };
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom); DockPanel.SetDock(_error, Dock.Bottom);
        dock.Children.Add(buttons); dock.Children.Add(_error);
        dock.Children.Add(new ScrollViewer { Content = _fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock;
    }

    public T Add<T>(string label, T element) where T : FrameworkElement
    {
        _fields.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 2), TextWrapping = TextWrapping.Wrap });
        _fields.Children.Add(element);
        return element;
    }

    public void AddElement(UIElement element) => _fields.Children.Add(element);

    private void Accept()
    {
        var err = Validate?.Invoke();
        if (err is not null) { _error.Text = err; _error.Visibility = Visibility.Visible; return; }
        DialogResult = true;
    }
}

/// <summary>Fluent helper so theme resources can be attached inside expressions (keeps colours in the central theme).</summary>
public static class ThemeResourceExtensions
{
    public static T WithResource<T>(this T element, DependencyProperty property, string key) where T : FrameworkElement
    {
        element.SetResourceReference(property, key);
        return element;
    }
}
