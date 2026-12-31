using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;

namespace HudHud360.App.Studio;

/// <summary>
/// SQL editor for the query studio: RichTextBox-based with keyword/string/comment coloring,
/// a synced line-number gutter, completion popup (tables/columns/keywords/parameters supplied
/// by the host through <see cref="CompletionProvider"/>), find &amp; replace, one-click formatting,
/// font zoom and built-in undo/redo. Text is plain SQL over LTR layout; the host owns execution
/// (always parameterized and read-only — see QueryService.RunSql).
/// </summary>
public sealed class QuerySqlEditor : DockPanel
{
    private const string Keywords = "SELECT|FROM|WHERE|GROUP|BY|ORDER|HAVING|LIMIT|OFFSET|JOIN|LEFT|RIGHT|INNER|OUTER|FULL|CROSS|ON|AS|DISTINCT|AND|OR|NOT|IN|IS|NULL|LIKE|BETWEEN|EXISTS|CASE|WHEN|THEN|ELSE|END|ASC|DESC|UNION|ALL|INTERSECT|EXCEPT|WITH|RECURSIVE|COUNT|SUM|AVG|MIN|MAX|CAST|COALESCE";
    private static readonly Regex KeywordRx = new(@"\b(?:" + Keywords + @")\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex StringRx = new(@"'(?:[^']|'')*'", RegexOptions.Compiled);
    private static readonly Regex CommentRx = new(@"--[^\n]*|/\*[\s\S]*?\*/", RegexOptions.Compiled);
    private static readonly Regex NumberRx = new(@"\b\d+(?:\.\d+)?\b", RegexOptions.Compiled);

    private readonly RichTextBox _box = new()
    {
        AcceptsReturn = true,
        AcceptsTab = true,
        FlowDirection = FlowDirection.LeftToRight,
        FontFamily = new FontFamily("Consolas, Courier New"),
        FontSize = 14,
        Padding = new Thickness(8, 6, 8, 6),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly TextBlock _gutterText = new()
    {
        FontFamily = new FontFamily("Consolas, Courier New"),
        FontSize = 14,
        TextAlignment = TextAlignment.Right,
        Padding = new Thickness(4, 6, 8, 6)
    };
    private readonly TranslateTransform _gutterTransform = new();
    private readonly Popup _popup = new() { StaysOpen = false };
    private readonly ListBox _choices = new() { MaxHeight = 190, MinWidth = 280 };
    private readonly DispatcherTimer _highlightTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer _completeTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private readonly TextBox _findBox = new() { Width = 170 };
    private readonly TextBox _replaceBox = new() { Width = 170 };
    private readonly WrapPanel _findRow;
    private bool _suppress;

    /// <summary>Host-supplied completion source: given the current token, returns candidate completions.</summary>
    public Func<string, IEnumerable<string>>? CompletionProvider { get; set; }
    /// <summary>Raised after user edits (not for programmatic sets).</summary>
    public event Action? TextEdited;

    public QuerySqlEditor()
    {
        SpellCheck.SetIsEnabled(_box, false);
        _gutterText.RenderTransform = _gutterTransform;
        _gutterText.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Muted"); // the muted *brush* (Hh.MutedText is a TextBlock Style key)
        var gutterBorder = new Border { Child = _gutterText, ClipToBounds = true, MinWidth = 46 };
        gutterBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        gutterBorder.BorderThickness = new Thickness(0, 0, 1, 0);
        gutterBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");

        var toolbar = Ui.Row(
            Ui.Btn("✨ تنسيق SQL", Format),
            Ui.Btn("💡 إكمال (Ctrl+Space)", () => ShowCompletions()),
            Ui.Btn("🔍 بحث واستبدال", ToggleFind),
            Ui.Btn("↩ تراجع", () => { if (_box.CanUndo) _box.Undo(); }),
            Ui.Btn("↪ إعادة", () => { if (_box.CanRedo) _box.Redo(); }),
            Ui.Btn("أ+", () => Zoom(1)),
            Ui.Btn("أ−", () => Zoom(-1)));
        DockPanel.SetDock(toolbar, Dock.Top);
        Children.Add(toolbar);

        _findRow = Ui.Row(
            Ui.Text("بحث:", 12.5),
            _findBox,
            Ui.Btn("التالي", () => FindNext(true)),
            Ui.Btn("السابق", () => FindNext(false)),
            Ui.Text("استبدال بـ:", 12.5),
            _replaceBox,
            Ui.Btn("استبدال", ReplaceOne),
            Ui.Btn("استبدال الكل", ReplaceAll),
            Ui.Btn("✕", () => { if (_findRow is { } r) r.Visibility = Visibility.Collapsed; }));
        _findRow.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_findRow, Dock.Bottom);
        Children.Add(_findRow);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(gutterBorder);
        Grid.SetColumn(_box, 0);
        grid.Children.Add(_box);
        Grid.SetColumn(_box, 1);
        Children.Add(grid);

        _popup.Child = _choices;
        _popup.PlacementTarget = _box;
        _popup.Placement = PlacementMode.Relative;
        _choices.MouseLeftButtonUp += (_, _) => { if (_choices.SelectedItem is string s) ApplyCompletion(s); };
        _choices.PreviewMouseLeftButtonDown += (_, _) => { if (_choices.SelectedItem is string s) ApplyCompletion(s); };

        _highlightTimer.Tick += (_, _) => { _highlightTimer.Stop(); Highlight(); };
        _completeTimer.Tick += (_, _) =>
        {
            _completeTimer.Stop();
            if (CompletionProvider is null || _popup.IsOpen) return;
            var text = GetText();
            var caret = Math.Min(CaretOffset(), text.Length);
            if (caret > 0 && (text[caret - 1] == '.' || text[caret - 1] == '@')) ShowCompletions();
        };

        _box.TextChanged += (_, _) =>
        {
            UpdateGutter(GetText());
            if (_suppress) return;
            _highlightTimer.Stop(); _highlightTimer.Start();
            _completeTimer.Stop(); _completeTimer.Start();
            TextEdited?.Invoke();
        };
        _box.LayoutUpdated += (_, _) =>
        {
            var y = -_box.VerticalOffset;
            if (Math.Abs(_gutterTransform.Y - y) > 0.5) _gutterTransform.Y = y;
        };
        _box.PreviewKeyDown += OnPreviewKeyDown;
        ApplyParagraphMetrics();
    }

    // -------------------------------------------------------------------------------- public surface

    public string Sql
    {
        get => GetText();
        set => SetText(value ?? "");
    }

    public int CaretLine
    {
        get
        {
            var text = GetText();
            var caret = Math.Min(CaretOffset(), text.Length);
            var line = 1;
            for (var i = 0; i < caret; i++) if (text[i] == '\n') line++;
            return line;
        }
    }

    public int CaretColumn
    {
        get
        {
            var text = GetText();
            var caret = Math.Min(CaretOffset(), text.Length);
            var start = text.LastIndexOf('\n', Math.Max(0, Math.Min(caret, text.Length) - 1));
            return caret - start;
        }
    }

    public void FocusEditor() => _box.Focus();

    public void SetText(string text)
    {
        _suppress = true;
        try
        {
            _box.Document.Blocks.Clear();
            _box.Document.Blocks.Add(new Paragraph(new Run(text)) { Margin = new Thickness(0) });
            ApplyParagraphMetrics();
        }
        finally { _suppress = false; }
        _popup.IsOpen = false;
        Highlight();
        UpdateGutter(GetText());
    }

    // -------------------------------------------------------------------------------- text helpers

    private string GetText() =>
        new TextRange(_box.Document.ContentStart, _box.Document.ContentEnd).Text.TrimEnd('\r', '\n');

    private int CaretOffset()
    {
        try { return _box.Document.ContentStart.GetOffsetToPosition(_box.CaretPosition); }
        catch { return 0; }
    }

    private TextPointer PointAt(int offset)
    {
        var doc = _box.Document.ContentStart;
        var len = doc.GetOffsetToPosition(_box.Document.ContentEnd);
        return doc.GetPositionAtOffset(Math.Clamp(offset, 0, len));
    }

    private void ApplyParagraphMetrics()
    {
        var lh = _box.FontSize * 1.35;
        _gutterText.FontSize = _box.FontSize;
        _gutterText.LineHeight = lh;
        foreach (var p in _box.Document.Blocks.OfType<Paragraph>()) { p.LineHeight = lh; p.Margin = new Thickness(0); }
    }

    private static Brush Res(string key, Color fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    private void Highlight()
    {
        var text = GetText();
        if (text.Length > 80000) { UpdateGutter(text); return; }
        var caret = CaretOffset();
        var whole = new TextRange(_box.Document.ContentStart, _box.Document.ContentEnd);
        whole.ApplyPropertyValue(TextElement.ForegroundProperty, Res("Hh.PrimaryText", Color.FromRgb(0x1F, 0x23, 0x28)));
        var protectedSpans = new List<(int, int)>();
        foreach (Match m in CommentRx.Matches(text)) { Colorize(m, Res("Hh.Muted", Colors.Gray)); protectedSpans.Add((m.Index, m.Index + m.Length)); }
        foreach (Match m in StringRx.Matches(text)) { Colorize(m, Res("Hh.Success", Color.FromRgb(0x1E, 0x8E, 0x3E))); protectedSpans.Add((m.Index, m.Index + m.Length)); }
        bool InsideProtected(Match m) => protectedSpans.Any(s => m.Index >= s.Item1 && m.Index < s.Item2);
        foreach (Match m in NumberRx.Matches(text)) if (!InsideProtected(m)) Colorize(m, Res("Hh.Warning", Color.FromRgb(0xB2, 0x6A, 0x00)));
        foreach (Match m in KeywordRx.Matches(text)) if (!InsideProtected(m)) Colorize(m, Res("Hh.Accent", Color.FromRgb(0x1D, 0x6F, 0xDB)));
        try { _box.CaretPosition = PointAt(caret); } catch { /* caret caret beyond replaced text */ }
        UpdateGutter(text);
    }

    private void Colorize(Match m, Brush brush)
    {
        try { new TextRange(PointAt(m.Index), PointAt(m.Index + m.Length)).ApplyPropertyValue(TextElement.ForegroundProperty, brush); }
        catch { /* offset drift after edits — next highlight pass fixes it */ }
    }

    private void UpdateGutter(string text)
    {
        var lines = Math.Max(1, text.Count(c => c == '\n') + 1);
        var sb = new StringBuilder();
        for (var i = 1; i <= lines; i++) { if (i > 1) sb.Append('\n'); sb.Append(i); }
        if (_gutterText.Text != sb.ToString()) _gutterText.Text = sb.ToString();
    }

    // -------------------------------------------------------------------------------- completion

    private string CurrentToken(out int start)
    {
        var text = GetText();
        var caret = Math.Min(CaretOffset(), text.Length);
        start = caret;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '@' or '.')) start--;
        return text[start..caret];
    }

    private void ShowCompletions()
    {
        if (CompletionProvider is null) return;
        var token = CurrentToken(out _);
        var items = CompletionProvider(token).Distinct(StringComparer.OrdinalIgnoreCase).Take(80).ToList();
        if (items.Count == 0) { _popup.IsOpen = false; return; }
        _choices.ItemsSource = items;
        _choices.SelectedIndex = 0;
        try
        {
            var rect = _box.CaretPosition.GetCharacterRect(LogicalDirection.Forward);
            _popup.HorizontalOffset = rect.X;
            _popup.VerticalOffset = rect.Bottom + 2;
        }
        catch { _popup.HorizontalOffset = 12; _popup.VerticalOffset = 24; }
        _popup.IsOpen = true;
        _box.Focus();
    }

    private void ApplyCompletion(string item)
    {
        var token = CurrentToken(out var start);
        var caret = Math.Min(CaretOffset(), GetText().Length);
        _suppress = true;
        try { new TextRange(PointAt(start), PointAt(caret)).Text = item; }
        finally { _suppress = false; }
        _popup.IsOpen = false;
        try { _box.CaretPosition = PointAt(start + item.Length); } catch { }
        _box.Focus();
        Highlight();
        TextEdited?.Invoke();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ShowCompletions();
            e.Handled = true;
            return;
        }
        if (!_popup.IsOpen) return;
        if (e.Key is Key.Down or Key.Up)
        {
            var idx = Math.Clamp((_choices.SelectedIndex < 0 ? 0 : _choices.SelectedIndex) + (e.Key == Key.Down ? 1 : -1), 0, _choices.Items.Count - 1);
            _choices.SelectedIndex = idx;
            _choices.ScrollIntoView(_choices.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _choices.SelectedItem is string s)
        {
            ApplyCompletion(s);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _popup.IsOpen = false;
            e.Handled = true;
        }
    }

    // -------------------------------------------------------------------------------- find / replace

    private void ToggleFind()
    {
        _findRow.Visibility = _findRow.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (_findRow.Visibility == Visibility.Visible) _findBox.Focus();
    }

    private bool TrySelectMatch(int index, string term)
    {
        try
        {
            var start = PointAt(index);
            var end = PointAt(index + term.Length);
            _box.Selection.Select(start, end);
            _box.CaretPosition = end;
            _box.Focus();
            return true;
        }
        catch { return false; }
    }

    private void FindNext(bool forward)
    {
        var term = _findBox.Text;
        if (string.IsNullOrEmpty(term)) return;
        var text = GetText();
        var caret = Math.Clamp(CaretOffset(), 0, text.Length);
        var selStart = caret;
        var selEnd = caret;
        try
        {
            selStart = _box.Document.ContentStart.GetOffsetToPosition(_box.Selection.Start);
            selEnd = _box.Document.ContentStart.GetOffsetToPosition(_box.Selection.End);
        }
        catch { /* keep caret fallbacks */ }
        var hasSelection = selEnd > selStart;
        var maxStart = Math.Max(0, text.Length - term.Length);
        int found;
        if (forward)
        {
            var from = Math.Clamp(hasSelection ? selEnd : caret, 0, text.Length);
            found = text.IndexOf(term, from, StringComparison.OrdinalIgnoreCase);
            if (found < 0) found = text.IndexOf(term, 0, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            var from = Math.Clamp(hasSelection ? selStart - 1 : caret - 1, 0, maxStart);
            found = from >= 0 ? text.LastIndexOf(term, from, StringComparison.OrdinalIgnoreCase) : -1;
            if (found < 0) found = text.LastIndexOf(term, maxStart, StringComparison.OrdinalIgnoreCase);
        }
        if (found < 0) { System.Windows.MessageBox.Show("لا توجد نتائج مطابقة.", "بحث"); return; }
        TrySelectMatch(found, term);
    }

    private void ReplaceOne()
    {
        if (string.IsNullOrEmpty(_findBox.Text)) return;
        var selected = _box.Selection.Text;
        if (string.Equals(selected, _findBox.Text, StringComparison.OrdinalIgnoreCase))
        {
            _suppress = true;
            try { _box.Selection.Text = _replaceBox.Text; } finally { _suppress = false; }
            Highlight();
            TextEdited?.Invoke();
        }
        FindNext(true);
    }

    private void ReplaceAll()
    {
        var term = _findBox.Text;
        if (string.IsNullOrEmpty(term)) return;
        var text = GetText();
        var replaced = Regex.Replace(text, Regex.Escape(term), _ => _replaceBox.Text, RegexOptions.IgnoreCase);
        if (replaced == text) { System.Windows.MessageBox.Show("لا توجد نتائج مطابقة.", "بحث واستبدال"); return; }
        SetText(replaced);
        TextEdited?.Invoke();
    }

    // -------------------------------------------------------------------------------- format / zoom

    private void Format()
    {
        var formatted = FormatSqlText(GetText());
        if (formatted != GetText()) { SetText(formatted); TextEdited?.Invoke(); }
        _box.Focus();
    }

    private void Zoom(int delta)
    {
        _box.FontSize = Math.Clamp(_box.FontSize + delta, 12, 26);
        ApplyParagraphMetrics();
        Highlight();
    }

    /// <summary>Conservative formatter: uppercases keywords outside literals/comments, puts clause
    /// keywords on their own lines, and splits the SELECT list one column per line.</summary>
    internal static string FormatSqlText(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return sql;
        var spans = new List<(int, int)>();
        foreach (Match m in CommentRx.Matches(sql)) spans.Add((m.Index, m.Index + m.Length));
        foreach (Match m in StringRx.Matches(sql)) spans.Add((m.Index, m.Index + m.Length));
        bool Inside(int index, int len) => spans.Any(s => index >= s.Item1 && index < s.Item2 && index + len <= s.Item2 + len);

        var text = KeywordRx.Replace(sql, m => Inside(m.Index, m.Length) ? m.Value : m.Value.ToUpperInvariant());
        var clauseRx = new Regex(@"\s+(FROM|WHERE|GROUP BY|ORDER BY|HAVING|LIMIT|OFFSET|LEFT JOIN|INNER JOIN|RIGHT JOIN|FULL OUTER JOIN|FULL JOIN|CROSS JOIN|JOIN|UNION ALL|UNION|INTERSECT|EXCEPT)\s+", RegexOptions.IgnoreCase);
        text = clauseRx.Replace(text, "\n$1 ");
        text = Regex.Replace(text, @"(?i)\bSELECT\s+", "SELECT\n    ");
        // split top-level commas of the select list (between the SELECT line and the FROM line)
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) continue;
            var j = i + 1;
            while (j < lines.Length && !lines[j].TrimStart().StartsWith("FROM", StringComparison.OrdinalIgnoreCase)) j++;
            if (j >= lines.Length || j == i + 1) continue;
            var listText = string.Join("\n", lines.Skip(i + 1).Take(j - i - 1));
            if (listText.Contains('(')) continue; // keep function calls intact
            var items = listText.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            if (items.Count < 2) continue;
            var rebuilt = items.Select(s => "    " + s).ToList();
            lines = lines.Take(i + 1).Concat(rebuilt).Concat(lines.Skip(j)).ToArray();
            break;
        }
        return string.Join("\n", lines).Trim();
    }
}
