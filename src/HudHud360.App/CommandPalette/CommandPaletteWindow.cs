using Microsoft.Extensions.Logging;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Localization;

namespace HudHud360.App.CommandPalette;

/// <summary>
/// Command Palette overlay (Phase 2, Ctrl+K): transparent frame + elevated card (MaxWidth 640) over a modal
/// owner, debounced (150ms) provider search with cancellation, full keyboard flow (↑/↓/Enter/Esc),
/// matched-text highlighting, and a smart empty state (recent commands ≤6 + shortcut hints).
/// Execution happens in the caller after the dialog closes, so actions may open modal forms freely.
/// </summary>
public sealed class CommandPaletteWindow : HhWindow
{
    private readonly IReadOnlyList<ICommandPaletteProvider> _providers;
    private readonly TextBox _input = new() { Padding = new Thickness(14, 12, 14, 12), MinHeight = 46, FontSize = 15 };
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, Margin = new Thickness(0, 8, 0, 0), MaxHeight = 420 };
    private readonly TextBlock _hints = new() { FontSize = 12, Margin = new Thickness(4, 8, 4, 0) };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private CancellationTokenSource? _cts;
    private readonly List<CommandPaletteItem?> _rows = [];
    private IReadOnlyList<CommandPaletteItem> _browseSnapshot = [];

    /// <summary>The item chosen with Enter/double-click (executed by the caller after close).</summary>
    public CommandPaletteItem? Chosen { get; private set; }

    public CommandPaletteWindow(IReadOnlyList<ICommandPaletteProvider> providers) : base("بحث شامل", 680, 580, dialog: true)
    {
        _providers = providers;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        FlowDirection = FlowDirection.RightToLeft;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MaxWidth = 680;

        Hint.SetText(_input, "بحث شامل… اكتب اسم شاشة أو أمر أو سجل");
        AutomationProperties.SetName(_input, "بحث شامل في المنصة");
        _hints.SetResourceReference(TextBlock.ForegroundProperty, DesignTokens.TextSecondary);
        _hints.Text = "Ctrl+K بحث شامل  •  ↑↓ للتنقل  •  Enter للتنفيذ  •  Esc للإغلاق";

        var cardBody = new StackPanel { Margin = new Thickness(14) };
        cardBody.Children.Add(_input);
        cardBody.Children.Add(_list);
        cardBody.Children.Add(_hints);
        var card = new Border
        {
            Child = cardBody,
            MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 56, 0, 0),
            Padding = new Thickness(2)
        };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Hh.CardElevated");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.35, Color = Colors.Black };
        Content = card;

        _input.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await RefreshAsync(_input.Text); };
        _list.MouseDoubleClick += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_list, e.OriginalSource as DependencyObject) is ListBoxItem li
                && li.Tag is CommandPaletteItem item) Accept(item);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down) { MoveSelection(e.Key == Key.Down ? 1 : -1); e.Handled = true; }
            else if (e.Key == Key.Enter && _list.SelectedItem is ListBoxItem { Tag: CommandPaletteItem chosen }) { Accept(chosen); e.Handled = true; }
        };
        Loaded += async (_, _) => { _input.Focus(); await RefreshAsync(""); };
        Closed += (_, _) => _cts?.Cancel();
    }

    private void Accept(CommandPaletteItem item)
    {
        Chosen = item;
        DialogResult = true;
    }

    private void MoveSelection(int delta)
    {
        if (_rows.Count == 0) return;
        var index = _list.SelectedIndex;
        if (index < 0) index = delta > 0 ? -1 : _rows.Count;
        do
        {
            index += delta;
            if (index < 0 || index >= _rows.Count) return;
        } while (_rows[index] is null); // skip category headers
        _list.SelectedIndex = index;
        _list.ScrollIntoView(_list.Items[index]);
    }

    private async Task RefreshAsync(string rawQuery)
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var query = rawQuery?.Trim() ?? "";
        try
        {
            var perProvider = await Task.WhenAll(_providers.Select(p => p.SearchAsync(query, cts.Token)));
            if (cts.Token.IsCancellationRequested) return;
            var flat = perProvider
                .SelectMany(list => list)
                .OrderByDescending(i => i.Score)
                .ToList();
            if (query.Length == 0) _browseSnapshot = flat;
            Render(query, flat);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppHost.Log("Palette").LogWarning(ex, "تعذر تحديث نتائج لوحة الأوامر");
        }
    }

    private void Render(string query, IReadOnlyList<CommandPaletteItem> items)
    {
        _list.Items.Clear();
        _rows.Clear();
        void Header(string text)
        {
            var tb = Ui.Text(text, 12, true);
            tb.SetResourceReference(TextBlock.ForegroundProperty, DesignTokens.TextSecondary);
            tb.Margin = new Thickness(8, 6, 8, 2);
            _list.Items.Add(new ListBoxItem { Content = tb, IsEnabled = false, Focusable = false, Padding = new Thickness(0) });
            _rows.Add(null);
        }
        void Row(CommandPaletteItem item)
        {
            _list.Items.Add(new ListBoxItem { Content = BuildRow(item, query), Tag = item, Padding = new Thickness(10, 7, 10, 7) });
            _rows.Add(item);
        }

        if (query.Length == 0)
        {
            var recents = CommandPaletteRecent.Load();
            if (recents.Count > 0)
            {
                Header("آخر الأوامر المستخدمة");
                foreach (var recent in recents)
                {
                    var resolved = _browseSnapshot.FirstOrDefault(i => i.Id == recent.Id);
                    if (resolved is not null) Row(resolved);
                    else
                    {
                        var stale = Ui.Text(recent.Title, 13, muted: true);
                        _list.Items.Add(new ListBoxItem { Content = stale, IsEnabled = false, Focusable = false, Padding = new Thickness(10, 7, 10, 7), ToolTip = "لم يعد هذا الأمر متاحًا" });
                        _rows.Add(null);
                    }
                }
            }
            Header(PaletteCategories.Actions);
            foreach (var item in items.Where(i => i.Category == PaletteCategories.Actions).Take(8)) Row(item);
            Header(PaletteCategories.Screens);
            foreach (var item in items.Where(i => i.Category == PaletteCategories.Screens).Take(8)) Row(item);
            if (_rows.All(r => r is null))
            {
                _list.Items.Add(new ListBoxItem { Content = Ui.Text("ابدأ بالكتابة للبحث في الشاشات والأوامر والسجلات…", 13, muted: true), IsEnabled = false, Focusable = false });
                _rows.Add(null);
            }
        }
        else
        {
            var groups = items.GroupBy(i => i.Category).OrderBy(g => g.Key, StringComparer.Ordinal);
            // Stable category order: actions, screens, studio, records.
            var ordered = groups.OrderBy(g => g.Key switch
            {
                PaletteCategories.Actions => 0,
                PaletteCategories.Screens => 1,
                PaletteCategories.Studio => 2,
                PaletteCategories.RecentRecords => 3,
                _ => 4
            }).ToList();
            foreach (var group in ordered)
            {
                Header(group.Key);
                foreach (var item in group) Row(item);
            }
            if (items.Count == 0)
            {
                _list.Items.Add(new ListBoxItem { Content = Ui.Text("لا توجد نتائج مطابقة — جرّب كلمات أقصر أو أرقامًا غربية (123).", 13, muted: true), IsEnabled = false, Focusable = false });
                _rows.Add(null);
            }
        }
        var first = _rows.FindIndex(r => r is not null);
        _list.SelectedIndex = first;
        if (first >= 0) _list.ScrollIntoView(_list.Items[first]);
    }

    private static UIElement BuildRow(CommandPaletteItem item, string query)
    {
        var grid = new Grid { FlowDirection = FlowDirection.LeftToRight };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        var title = new TextBlock { TextWrapping = TextWrapping.NoWrap, FontSize = 14 };
        foreach (var run in HighlightRuns(item.Title, query)) title.Inlines.Add(run);
        textCol.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(item.Subtitle))
        {
            var sub = Ui.Text(item.Subtitle!, 12, muted: true);
            textCol.Children.Add(sub);
        }
        Grid.SetColumn(textCol, 1);
        grid.Children.Add(textCol);

        if (!string.IsNullOrEmpty(item.IconKey))
        {
            try
            {
                var icon = UiKit.Icon(item.IconKey.TrimStart('#'), 18);
                icon.VerticalAlignment = VerticalAlignment.Center;
                grid.Children.Add(icon);
            }
            catch (Exception) { /* unknown icon key: row still works */ }
        }
        if (!string.IsNullOrWhiteSpace(item.ShortcutText))
        {
            var sc = new TextBlock
            {
                Text = item.ShortcutText,
                FontFamily = new FontFamily("Consolas, Courier New"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };
            sc.SetResourceReference(TextBlock.ForegroundProperty, DesignTokens.TextSecondary);
            Grid.SetColumn(sc, 2);
            grid.Children.Add(sc);
        }
        return grid;
    }

    /// <summary>Bold+brand highlight runs for the matched spans of the title (Arabic-normalizer index mapping).</summary>
    private static IReadOnlyList<System.Windows.Documents.Run> HighlightRuns(string title, string query)
    {
        var plain = new System.Windows.Documents.Run(title);
        if (string.IsNullOrWhiteSpace(query)) return [plain];

        // Build normalized title with a per-character map back to original indices.
        var norm = new System.Text.StringBuilder(title.Length);
        var map = new List<int>(title.Length);
        for (var i = 0; i < title.Length; i++)
        {
            var c = title[i];
            if (c == 'ـ' || (c >= 'ً' && c <= 'ٟ') || c == 'ٰ') continue;
            var m = c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                'ؤ' => 'و',
                'ئ' => 'ي',
                >= '٠' and <= '٩' => (char)('0' + c - '٠'),
                >= '۰' and <= '۹' => (char)('0' + c - '۰'),
                _ => char.ToLowerInvariant(c)
            };
            if (char.IsWhiteSpace(m)) continue;
            norm.Append(m);
            map.Add(i);
        }
        var normText = norm.ToString();
        var spans = new List<(int Start, int End)>();
        foreach (var token in ArabicSearchNormalizer.Tokens(query))
        {
            var from = 0;
            while (from < normText.Length)
            {
                var hit = normText.IndexOf(token, from, StringComparison.Ordinal);
                if (hit < 0) break;
                spans.Add((map[hit], map[Math.Min(hit + token.Length - 1, map.Count - 1)] + 1));
                from = hit + Math.Max(1, token.Length);
            }
        }
        if (spans.Count == 0) return [plain];
        spans.Sort();
        var merged = new List<(int Start, int End)>();
        foreach (var span in spans)
        {
            if (merged.Count > 0 && span.Start <= merged[^1].End)
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, span.End));
            else merged.Add(span);
        }
        var runs = new List<System.Windows.Documents.Run>();
        var pos = 0;
        foreach (var (start, end) in merged)
        {
            if (start > pos) runs.Add(new System.Windows.Documents.Run(title[pos..start]));
            var hot = new System.Windows.Documents.Run(title[start..end]) { FontWeight = FontWeights.Bold };
            hot.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, DesignTokens.BrandText);
            runs.Add(hot);
            pos = end;
        }
        if (pos < title.Length) runs.Add(new System.Windows.Documents.Run(title[pos..]));
        return runs;
    }
}
