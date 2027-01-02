using HudHud360.App.Infrastructure.Layout;
using HudHud360.Domain.Ui;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using HudHud360.App.Infrastructure;

namespace HudHud360.App.Studio;

/// <summary>Small factory of inspector editors. Each editor reads with <c>get</c> and commits with <c>set</c> inside
/// <see cref="StudioWindow.Change"/> (one undo step per commit). Text commits on Enter/focus loss, not per keystroke.</summary>
public static class Kit
{
    internal static void LiveStatus(TextBlock text)
    {
        text.SetResourceReference(FrameworkElement.StyleProperty, "Hh.StudioStatus");
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
        if (descriptor is null) return;
        void Announce(object? sender, EventArgs e)
        {
            if (text.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                UIElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        text.Loaded += (_, _) => descriptor.AddValueChanged(text, Announce);
        text.Unloaded += (_, _) => descriptor.RemoveValueChanged(text, Announce);
    }

    internal static WrapPanel Tools(params UIElement[] buttons)
    {
        var row = new WrapPanel();
        foreach (var button in buttons)
        {
            if (button is FrameworkElement element) element.Margin = new Thickness(3);
            row.Children.Add(button);
        }
        return row;
    }

    internal static string SearchKey(string value) => Core.Localization.CaptionSearch.Key(value);

    public static FrameworkElement Row(string label, FrameworkElement editor, string? help = null)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 3, 0, 5) };
        var l = Ui.Text(label, 13, muted: true, wrap: true);
        l.SetResourceReference(TextBlock.FontSizeProperty, "Hh.LabelSize");
        AutomationProperties.SetLabeledBy(editor, l);
        if (help is not null) AutomationProperties.SetHelpText(editor, help);
        sp.Children.Add(l);
        sp.Children.Add(editor);
        if (help is not null) sp.Children.Add(Ui.Text(help, 13, muted: true, wrap: true));
        return sp;
    }

    public static TextBox Text(StudioWindow w, string what, Func<string?> get, Action<string?> set, bool multiline = false, bool ltr = false, Action? after = null)
    {
        var tb = new TextBox { Text = get() ?? "", AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multiline ? 68 : 34, MaxHeight = multiline ? 220 : double.PositiveInfinity, VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled };
        if (ltr) { tb.FlowDirection = FlowDirection.LeftToRight; tb.FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"); }
        void Commit()
        {
            var v = string.IsNullOrEmpty(tb.Text) ? null : tb.Text;
            if (v == (get() is { Length: > 0 } g ? g : null)) return;
            Ui.Run(() => { w.Change(what, () => set(v)); after?.Invoke(); }, what);
            tb.Text = get() ?? "";
        }
        tb.LostKeyboardFocus += (_, _) => Commit();
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter && !multiline) { Commit(); e.Handled = true; } };
        return tb;
    }

    public static TextBox Number(StudioWindow w, string what, Func<double?> get, Action<double?> set, Action? after = null)
    {
        var tb = new TextBox { Text = Fmt(get()), FlowDirection = FlowDirection.LeftToRight, FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"), Width = 160, HorizontalAlignment = HorizontalAlignment.Right };
        void Commit()
        {
            double? v = null;
            if (!string.IsNullOrWhiteSpace(tb.Text))
            {
                var input = new string(tb.Text.Trim().Replace('٫', '.').Select(c => char.IsDigit(c) ? (char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c)) : c).ToArray());
                if (!double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || !double.IsFinite(d)) { tb.Text = Fmt(get()); return; }
                v = d;
            }
            if (tb.Text == Fmt(get()) || v == get()) return;
            Ui.Run(() => { w.Change(what, () => set(v)); after?.Invoke(); }, what);
            tb.Text = Fmt(get());
        }
        tb.LostKeyboardFocus += (_, _) => Commit();
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key is Key.Up or Key.Down && get() is { } cur) { var step = Keyboard.Modifiers == ModifierKeys.Shift ? 10 : 1; tb.Text = Fmt(cur + (e.Key == Key.Up ? step : -step)); Commit(); e.Handled = true; }
        };
        return tb;
    }

    private static string Fmt(double? d) => d?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";

    public static CheckBox Check(StudioWindow w, string label, Func<bool> get, Action<bool> set, Action? after = null)
    {
        var cb = new CheckBox { Content = label, IsChecked = get(), Margin = new Thickness(0, 4, 0, 4) };
        cb.Click += (_, _) => { var v = cb.IsChecked == true; Ui.Run(() => { w.Change(label, () => set(v)); after?.Invoke(); }, label); cb.IsChecked = get(); };
        return cb;
    }

    public static ComboBox Combo<T>(StudioWindow w, string what, IEnumerable<(T Value, string Label)> items, Func<T> get, Action<T> set, Action? after = null)
    {
        var list = items.ToList();
        var cb = new ComboBox { DisplayMemberPath = "Item2", ItemsSource = list.Select(i => Tuple.Create(i.Value, i.Label)).ToList() };
        cb.SelectedIndex = list.FindIndex(i => Equals(i.Value, get()));
        cb.SelectionChanged += (_, _) =>
        {
            if (cb.SelectedItem is not Tuple<T, string> t || Equals(t.Item1, get())) return;
            Ui.Run(() => { w.Change(what, () => set(t.Item1)); after?.Invoke(); }, what);
        };
        return cb;
    }

    public static IEnumerable<(T, string)> EnumItems<T>(Func<T, string> label) where T : struct, Enum => Enum.GetValues<T>().Select(v => (v, label(v)));

    /// <summary>Table picker over the working design (with an optional "none" entry).</summary>
    public static IEnumerable<(string?, string)> Tables(StudioWindow w, bool allowNone = true, bool includeJunction = true)
    {
        if (allowNone) yield return (null, "— بدون —");
        foreach (var t in w.Design.Tables.Where(t => includeJunction || !t.IsJunction)) yield return (t.Id, t.DisplayName);
    }

    public static IEnumerable<(string?, string)> Fields(Domain.Data.TableDef? t, bool allowNone = true, Func<Domain.Data.FieldDef, bool>? where = null)
    {
        if (allowNone) yield return (null, "— بدون —");
        if (t is null) yield break;
        foreach (var f in t.OrderedFields.Where(where ?? (_ => true))) yield return (f.Id, f.DisplayName);
    }

    public static Border Panel(UIElement child, double width = double.NaN)
    {
        var b = new Border { Child = child, Padding = new Thickness(10), Margin = new Thickness(6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Width = width, Tag = KitPanelTag };
        b.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        b.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        return b;
    }

    public static ScrollViewer Scroll(UIElement child) => new() { Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    internal static readonly object KitPanelTag = new();

    /// <summary>
    /// Flexible three-pane work area: list | editor | inspector (list/inspector may be null). Built on <see cref="PanelHost"/>:
    /// side panels can be resized (splitters, also with the keyboard), minimised, maximised, hidden, closed/re-opened,
    /// pinned, moved to the other side by dragging their title bar, or detached into a floating window. The layout is
    /// saved per system and per designer (<paramref name="key"/>).
    /// </summary>
    public static Grid ThreePane(string key, string? listTitle, string? inspectorTitle, UIElement? list, UIElement center, UIElement? inspector, double listWidth = 250, double inspectorWidth = 320)
    {
        var host = new PanelHost("studio." + key, center);
        if (list is not null) host.Add(new HhPanel("list", listTitle ?? "القائمة", Unwrap(list), "☰", PanelDock.Start), listWidth, PanelDock.Start);
        if (inspector is not null) host.Add(new HhPanel("inspector", inspectorTitle ?? "الخصائص", Unwrap(inspector), "⚙", PanelDock.End), inspectorWidth, PanelDock.End);
        return host;
    }

    /// <summary>Kit.Panel borders become the body of an HhPanel (the panel already draws the card), so their chrome is removed.</summary>
    private static UIElement Unwrap(UIElement e)
    {
        if (e is Border { Tag: var t } b && ReferenceEquals(t, KitPanelTag) && b.Child is { } child)
        {
            b.Child = null;
            return new Border { Child = child, Padding = new Thickness(10, 8, 10, 10) };
        }
        return e;
    }

    /// <summary>A titled list box with add/remove/up/down buttons.</summary>
    public static (DockPanel Panel, ListBox List) ListWithTools(string title, params (string Text, Action Click, string? Tip)[] tools)
    {
        var list = new ListBox { MinHeight = 120 };
        var dp = new DockPanel();
        AutomationProperties.SetName(list, title);
        var head = new StackPanel { Children = { Ui.Text(title, 15, bold: true, wrap: true) } };
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 6) };
        foreach (var (text, click, tip) in tools) { var b = Ui.Btn(text, click, tooltip: tip); b.Margin = new Thickness(0, 0, 4, 4); wrap.Children.Add(b); }
        head.Children.Add(wrap);
        head.Children.Add(FindIn(list, title));
        DockPanel.SetDock(head, Dock.Top);
        dp.Children.Add(head); dp.Children.Add(list);
        return (dp, list);
    }

    // Match without altering Items or its order: designers use indexes for reordering and deletion.
    internal static FrameworkElement FindIn(ListBox list, string title)
    {
        var query = new TextBox { ToolTip = "Enter للتالي، Shift+Enter للسابق، Esc للمسح" };
        Hint.SetText(query, "🔍 بحث في " + title);
        AutomationProperties.SetName(query, "بحث في " + title);
        var status = Ui.Text("", 12, muted: true, wrap: true);
        LiveStatus(status);
        status.Visibility = Visibility.Collapsed;
        void Find(int step)
        {
            var term = SearchKey(query.Text);
            status.Visibility = term.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (term.Length == 0) return;
            var hits = list.Items.OfType<ListBoxItem>().Where(x => SearchKey(x.Content is TextBlock label ? label.Text : x.Content?.ToString() ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
            status.Text = hits.Count == 0 ? "لا توجد نتائج" : $"{hits.Count} مطابقة • Enter للتنقل";
            if (step == 0 || hits.Count == 0) return;
            int i = hits.FindIndex(x => x.IsSelected);
            var next = hits[i < 0 ? (step > 0 ? 0 : hits.Count-1) : (i+step+hits.Count)%hits.Count];
            list.SelectedItem = next; list.ScrollIntoView(next);
        }
        Ui.Debounce(query, () => Find(0), 140);
        query.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Find(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1); e.Handled = true; }
            else if (e.Key == Key.Escape) { query.Clear(); Find(0); e.Handled = true; }
        };
        return Ui.Col(query, status);
    }

    public static void Move<T>(List<T> list, T item, int delta)
    {
        var i = list.IndexOf(item); var j = i + delta;
        if (i < 0 || j < 0 || j >= list.Count) return;
        list.RemoveAt(i); list.Insert(j, item);
    }

    /// <summary>Re-selects an item by predicate after a list rebuild.</summary>
    public static void Select(ListBox list, Func<object?, bool> match)
    {
        foreach (var it in list.Items) if (match(it is ListBoxItem li ? li.Tag : it)) { list.SelectedItem = it; list.ScrollIntoView(it); return; }
        if (list.Items.Count > 0 && list.SelectedIndex < 0) list.SelectedIndex = 0;
    }

    public static ListBoxItem Item(string text, object tag, string? tip = null) => new() { Content = text, Tag = tag, ToolTip = tip, Padding = new Thickness(6, 4, 6, 4) };

    public static string? Ask(string title, string prompt, string? initial = null) => Ui.Prompt(title, prompt, initial);
}
