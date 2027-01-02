using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using HudHud360.App.Infrastructure;
using HudHud360.Office.Formulas;
using HudHud360.Office.Sheets;
using SortKey = HudHud360.Office.Sheets.SortKey;
using ValidationRule = HudHud360.Office.Sheets.ValidationRule;

namespace HudHud360.App.Office;

/// <summary>Spreadsheet commands and dialogs (structure, data tools, formatting rules, charts, pivots, page setup, protection).</summary>
public sealed partial class SpreadsheetWindow
{
    private void AfterModelChange(bool layout = false)
    {
        MarkDirty();
        if (layout) { EnsureSize(Math.Max(_rowCount, _sheet.UsedRows + 20), Math.Max(_colCount, _sheet.UsedCols + 2)); ApplyViewSettings(); BuildTabs(); }
        RefreshRows();
        OnCurrentCellValue();
    }

    private void OnCurrentCellValue()
    {
        _formula.Text = _wb.GetInput(_sheet, _cur) ?? "";
        _formula.IsReadOnly = !_canEdit || _wb.IsLocked(_sheet, _cur);
    }

    /// <summary>Selection if it spans several cells, otherwise the contiguous data block around the current cell.</summary>
    private CellRange DataRange()
    {
        var sel = SelRange();
        return sel.IsSingleCell ? CurrentRegion(_cur) : sel;
    }

    private CellRange CurrentRegion(CellRef start)
    {
        bool Filled(int r, int c) => r >= 0 && c >= 0 && _sheet.Get(new CellRef(r, c)) is { Input: { Length: > 0 } };
        int top = start.Row, left = start.Col, bottom = start.Row, right = start.Col;
        for (var guard = 0; guard < 10_000; guard++)
        {
            var grew = false;
            for (var c = left - 1; c <= right + 1; c++) { if (Filled(top - 1, c)) { top--; grew = true; break; } }
            for (var c = left - 1; c <= right + 1; c++) { if (Filled(bottom + 1, c)) { bottom++; grew = true; break; } }
            for (var r = top - 1; r <= bottom + 1; r++) { if (Filled(r, left - 1)) { left--; grew = true; break; } }
            for (var r = top - 1; r <= bottom + 1; r++) { if (Filled(r, right + 1)) { right++; grew = true; break; } }
            if (!grew) break;
        }
        return new CellRange(Math.Max(0, top), Math.Max(0, left), bottom, right);
    }

    private string ColLabel(CellRange range, int col, bool header)
    {
        var h = header ? _sheet.Get(new CellRef(range.Top, col))?.Value : null;
        var text = h is null ? "" : Workbook.Display(h, null, _culture);
        return text.Length > 0 ? $"{text} ({CellRef.ColName(col)})" : $"العمود {CellRef.ColName(col)}";
    }

    private static ComboBox Combo<T>(IEnumerable<(T Value, string Label)> items, T? selected = default)
    {
        var cb = new ComboBox { MinWidth = 220 };
        foreach (var (v, l) in items) cb.Items.Add(new ComboBoxItem { Content = l, Tag = v, IsSelected = Equals(v, selected) });
        if (cb.SelectedIndex < 0 && cb.Items.Count > 0) cb.SelectedIndex = 0;
        return cb;
    }
    private static T? Sel<T>(ComboBox cb) => cb.SelectedItem is ComboBoxItem { Tag: T v } ? v : default;

    private static readonly (string? Hex, string Label)[] FillColors = [(null, "بدون"), ("#FFC7CE", "أحمر فاتح"), ("#FFEB9C", "أصفر"), ("#C6EFCE", "أخضر فاتح"), ("#DDEBF7", "أزرق فاتح"), ("#EDEDED", "رمادي")];
    private static readonly (string? Hex, string Label)[] TextColors = [(null, "بدون"), ("#9C0006", "أحمر داكن"), ("#9C5700", "بني"), ("#006100", "أخضر داكن"), ("#1F4E79", "أزرق داكن")];

    // ------------------------------------------------------------------ rows / columns
    private void Structure(bool rows, bool insert)
    {
        var (t, l, b, r) = Bounds();
        int at = rows ? t : l, count = rows ? b - t + 1 : r - l + 1;
        var what = rows ? "صف" : "عمود";
        if (!insert)
        {
            var lost = _sheet.UsedCells.Count(kv => (rows ? kv.Key.Row : kv.Key.Col) is var k && k >= at && k < at + count && kv.Value.Input is not null);
            if (lost > 0 && !Ui.Confirm($"حذف {count} {what} يحذف محتوى {lost} خلية، والصيغ التي تشير إليها ستعطي ‎#REF!. متابعة؟", danger: true, yes: "حذف")) return;
        }
        if (rows) { if (insert) _wb.InsertRows(_sheet, at, count); else _wb.DeleteRows(_sheet, at, count); }
        else { if (insert) _wb.InsertColumns(_sheet, at, count); else _wb.DeleteColumns(_sheet, at, count); }
        if (!rows) { _grid.Columns.Clear(); _frozenGrid.Columns.Clear(); var c = _colCount; _colCount = 0; EnsureSize(_rowCount, c); }
        AfterModelChange(layout: true);
        _status.Text = $"{(insert ? "أُدرج" : "حُذف")} {count} {what}";
    }

    private void HideSel(bool rows, bool hide)
    {
        var (t, l, b, r) = Bounds();
        if (rows) _wb.SetRowsHidden(_sheet, t, b, hide); else _wb.SetColumnsHidden(_sheet, l, r, hide);
        AfterModelChange(layout: true);
    }

    private void ShowAll()
    {
        if (_sheet.HiddenRows.Count > 0) _wb.SetRowsHidden(_sheet, _sheet.HiddenRows.Min(), _sheet.HiddenRows.Max(), false);
        if (_sheet.HiddenCols.Count > 0) _wb.SetColumnsHidden(_sheet, _sheet.HiddenCols.Min(), _sheet.HiddenCols.Max(), false);
        AfterModelChange(layout: true);
    }

    private void SetRowHeight()
    {
        Workbook.GuardFormatting(_sheet);
        var (t, _, b, _) = Bounds();
        var cur = _sheet.RowHeights.TryGetValue(t, out var h) ? h : PrintLayout.DefaultRowHeightPt;
        var input = Ui.Prompt("ارتفاع الصف", "الارتفاع بالنقاط (فارغ = افتراضي 18):", cur.ToString("0.#", CultureInfo.InvariantCulture));
        if (input is null) return;
        for (var r = t; r <= b; r++)
        {
            if (string.IsNullOrWhiteSpace(input)) _sheet.RowHeights.Remove(r);
            else if (double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= 4 and <= 400) _sheet.RowHeights[r] = v;
            else { Ui.Error("أدخل رقماً بين 4 و400."); return; }
        }
        AfterModelChange(layout: true);
    }

    /// <summary>Auto-fits the selected columns to their widest cell (best-fit), bounded to a sane range.</summary>
    private void AutoFitColumns()
    {
        var range = SelRange();
        for (var c = range.Left; c <= range.Right; c++)
        {
            var widest = 8; // characters
            for (var r = 0; r < _rowCount; r++)
            {
                var v = _wb.GetInput(_sheet, new CellRef(r, c)) ?? "";
                if (v.Length > widest) widest = v.Length;
            }
            var px = Math.Clamp(widest * 7 + 14, 28, 400);
            _sheet.ColumnWidths[c] = Math.Round(px / 7.0, 2);
            if (c < _grid.Columns.Count) _grid.Columns[c].Width = px;
        }
        MarkDirty();
    }

    private void SetColWidth()
    {
        Workbook.GuardFormatting(_sheet);
        var (_, l, _, r) = Bounds();
        var cur = _sheet.ColumnWidths.TryGetValue(l, out var w) ? w : DefaultColPx / 7;
        var input = Ui.Prompt("عرض العمود", "العرض بعدد الأحرف (مثل Excel):", cur.ToString("0.##", CultureInfo.InvariantCulture));
        if (input is null) return;
        if (!double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v is < 0.5 or > 255) { Ui.Error("أدخل رقماً بين 0.5 و255."); return; }
        for (var c = l; c <= r; c++) { _sheet.ColumnWidths[c] = v; if (c < _grid.Columns.Count) _grid.Columns[c].Width = v * 7; }
        MarkDirty();
    }

    // ------------------------------------------------------------------ merge
    private void MergeSelection()
    {
        var range = SelRange();
        if (range.IsSingleCell)
        {
            if (_sheet.MergeAt(_cur) is { } m) { _wb.Unmerge(_sheet, m); AfterModelChange(); _status.Text = "أُلغي دمج " + m; }
            return;
        }
        if (_sheet.Merges.Any(m => m.Intersects(range)))
        {
            if (Ui.Confirm("التحديد يحتوي خلايا مدمجة. إلغاء الدمج؟", yes: "إلغاء الدمج")) { _wb.Unmerge(_sheet, range); AfterModelChange(); }
            return;
        }
        try { _wb.Merge(_sheet, range); }
        catch (MergeDataLossException ex)
        {
            if (!Ui.Confirm(ex.Message + "\nمتابعة الدمج؟", danger: true, yes: "دمج")) return;
            _wb.Merge(_sheet, range, discardOtherValues: true);
        }
        AfterModelChange();
        _status.Text = "دُمج " + range;
    }

    // ------------------------------------------------------------------ sort
    private void QuickSort(bool ascending)
    {
        var range = DataRange();
        var header = GuessHeader(range);
        _wb.Sort(_sheet, range, [new SortKey(Math.Clamp(_cur.Col, range.Left, range.Right), ascending)], header);
        AfterModelChange();
        _status.Text = $"فُرز {range}{(header ? " (مع صف عناوين)" : "")}";
    }

    /// <summary>A header row is assumed when the top row is all text and the next row is not.</summary>
    private bool GuessHeader(CellRange range)
    {
        if (range.Rows < 2) return false;
        var top = Enumerable.Range(range.Left, range.Cols).Select(c => _sheet.Get(new CellRef(range.Top, c))?.Value).ToList();
        var next = Enumerable.Range(range.Left, range.Cols).Select(c => _sheet.Get(new CellRef(range.Top + 1, c))?.Value).ToList();
        return top.All(v => v is string { Length: > 0 }) && next.Any(v => v is not string);
    }

    private void SortDialog()
    {
        var range = DataRange();
        var dlg = new FormDialog("فرز البيانات", 480, "فرز");
        dlg.Add("النطاق", new TextBlock { Text = range.ToString(), FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Right });
        var header = dlg.Add("", new CheckBox { Content = "الصف الأول عناوين", IsChecked = GuessHeader(range) || _sheet.Get(range.TopLeft)?.Value is string });
        var keys = new List<(ComboBox Col, ComboBox Dir)>();
        void Fill()
        {
            var h = header.IsChecked == true;
            for (var i = 0; i < keys.Count; i++)
            {
                var col = keys[i].Col;
                var sel = col.SelectedIndex;
                col.Items.Clear();
                if (i > 0) col.Items.Add(new ComboBoxItem { Content = "(بدون)", Tag = -1 });
                for (var c = range.Left; c <= range.Right; c++) col.Items.Add(new ComboBoxItem { Content = ColLabel(range, c, h), Tag = c });
                col.SelectedIndex = Math.Max(0, Math.Min(sel, col.Items.Count - 1));
            }
        }
        foreach (var label in new[] { "فرز حسب", "ثم حسب", "ثم حسب" })
        {
            var col = new ComboBox { MinWidth = 220 };
            var dir = Combo([(true, "تصاعدي (أ→ي، 1→9)"), (false, "تنازلي")], true);
            keys.Add((col, dir));
            dlg.Add(label, Ui.Row(col, dir));
        }
        Fill();
        var current = keys[0].Col.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag! == _cur.Col);
        if (current is not null) keys[0].Col.SelectedItem = current;
        header.Click += (_, _) => Fill();
        if (dlg.ShowDialog() != true) return;
        var sortKeys = keys.Select(k => (Col: Sel<int>(k.Col), Asc: Sel<bool>(k.Dir), Raw: k.Col.SelectedItem)).Where(k => k.Raw is ComboBoxItem { Tag: int c } && c >= 0)
            .Select(k => new SortKey(k.Col, k.Asc)).DistinctBy(k => k.Col).ToList();
        _wb.Sort(_sheet, range, sortKeys, header.IsChecked == true);
        AfterModelChange();
        _status.Text = "تم الفرز";
    }

    // ------------------------------------------------------------------ filter
    private void ToggleFilter()
    {
        if (_sheet.Filter is not null) { _wb.ClearFilter(_sheet); AfterModelChange(layout: true); _status.Text = "أُوقفت التصفية"; return; }
        var range = DataRange();
        _wb.SetFilter(_sheet, range);
        StyleRangeHeader(range);
        AfterModelChange(layout: true);
        _status.Text = $"التصفية مفعلة على {range}. استخدم «تصفية العمود الحالي».";
    }

    private void StyleRangeHeader(CellRange range)
    {
        if (_sheet.Protection.IsProtected) return;
        for (var c = range.Left; c <= range.Right; c++)
        {
            var r = new CellRef(range.Top, c);
            var st = _sheet.Get(r)?.Style?.Clone() ?? new CellStyle();
            if (st.Fill is null) { st.Fill = "#EDEDED"; st.Bold = true; _wb.SetStyle(_sheet, r, st); }
        }
    }

    private void FilterColumnDialog()
    {
        if (_sheet.Filter is not { } f) { ToggleFilter(); if (_sheet.Filter is null) return; f = _sheet.Filter; }
        var col = Math.Clamp(_cur.Col, f.Range.Left, f.Range.Right);
        f.Columns.TryGetValue(col, out var existing);
        var dlg = new FormDialog("تصفية: " + ColLabel(f.Range, col, true), 460, "تطبيق");
        var values = _wb.DistinctValues(_sheet, col, f.Range);
        var all = new CheckBox { Content = "(تحديد الكل)", IsChecked = existing?.Values is null, FontWeight = FontWeights.Bold };
        var list = new StackPanel();
        var boxes = values.Select(v => new CheckBox { Content = v.Length == 0 ? "(فارغ)" : v, Tag = v, IsChecked = existing?.Values is null || existing.Values.Contains(v, StringComparer.OrdinalIgnoreCase), Margin = new Thickness(0, 1, 0, 1) }).ToList();
        foreach (var b in boxes) list.Children.Add(b);
        all.Click += (_, _) => { foreach (var b in boxes) b.IsChecked = all.IsChecked; };
        dlg.Add("القيم", all);
        dlg.AddElement(new ScrollViewer { Content = list, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (values.Count >= 1000) dlg.AddElement(Ui.Text("تُعرض أول 1000 قيمة مختلفة فقط.", 12, muted: true));
        var op = dlg.Add("شرط إضافي", Combo<string?>([(null, "بدون"), ("=", "يساوي"), ("<>", "لا يساوي"), (">", "أكبر من"), ("<", "أصغر من"), (">=", "أكبر من أو يساوي"), ("<=", "أصغر من أو يساوي"), ("contains", "يحتوي"), ("blank", "فارغ"), ("nonblank", "غير فارغ")], existing?.Op));
        var val = dlg.Add("القيمة", new TextBox { Text = existing?.Value ?? "" });
        if (dlg.ShowDialog() != true) return;
        var chosen = boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag!).ToList();
        var crit = new FilterCriterion
        {
            Values = chosen.Count == boxes.Count ? null : chosen,
            Op = Sel<string>(op), Value = string.IsNullOrWhiteSpace(val.Text) ? null : val.Text.Trim()
        };
        _wb.SetFilterCriterion(_sheet, col, crit.Values is null && crit.Op is null ? null : crit);
        AfterModelChange(layout: true);
        _status.Text = $"صفوف مخفية بالتصفية: {_sheet.FilteredRows.Count}";
    }

    private void ClearFilterCriteria()
    {
        if (_sheet.Filter is not { } f) return;
        foreach (var c in f.Columns.Keys.ToList()) _wb.SetFilterCriterion(_sheet, c, null);
        AfterModelChange(layout: true);
    }

    // ------------------------------------------------------------------ find / replace
    private HhWindow? _findWindow;
    private void ShowFind(bool replace)
    {
        if (_findWindow is { IsLoaded: true }) { _findWindow.Activate(); return; }
        var w = new HhWindow(replace ? "بحث واستبدال" : "بحث", 460, 330, true) { Owner = this };
        var find = new TextBox { MinWidth = 260 };
        var with = new TextBox { MinWidth = 260, IsEnabled = _canEdit };
        var matchCase = new CheckBox { Content = "مطابقة حالة الأحرف" };
        var whole = new CheckBox { Content = "مطابقة الخلية بالكامل" };
        var formulas = new CheckBox { Content = "البحث في الصيغ (وليس النتائج)", IsChecked = true };
        var allSheets = new CheckBox { Content = "كل الأوراق" };
        var info = Ui.Text("", 12, muted: true);
        var index = -1;
        FindOptions Opts() => new(matchCase.IsChecked == true, whole.IsChecked == true, formulas.IsChecked == true, allSheets.IsChecked == true);
        void Next()
        {
            var hits = _wb.Find(_sheet, find.Text, Opts());
            if (hits.Count == 0) { info.Text = "لا توجد نتائج."; return; }
            index = (index + 1) % hits.Count;
            var (sh, cell) = hits[index];
            if (sh != _sheet) LoadSheet(sh);
            if (!sh.IsRowVisible(cell.Row) || !sh.IsColVisible(cell.Col)) info.Text = $"النتيجة {index + 1} من {hits.Count}: {cell} (في صف/عمود مخفي)";
            else { Select(cell); info.Text = $"النتيجة {index + 1} من {hits.Count}: {sh.Name}!{cell}"; }
        }
        void ReplaceAll()
        {
            if (string.IsNullOrEmpty(find.Text)) return;
            var (n, skipped) = _wb.Replace(_sheet, find.Text, with.Text, Opts());
            if (n > 0) AfterModelChange();
            info.Text = $"استُبدل {n} خلية" + (skipped > 0 ? $"، وتُخطّيت {skipped} (مقفلة أو تكسر صيغة)" : "");
        }
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(Ui.Labeled("بحث عن", find, 90));
        if (replace) panel.Children.Add(Ui.Labeled("استبدال بـ", with, 90));
        foreach (var c in new UIElement[] { matchCase, whole, formulas, allSheets }) panel.Children.Add(c);
        var buttons = Ui.Row(Ui.Btn("التالي", () => Next(), "Hh.PrimaryButton"));
        if (replace) buttons.Children.Add(Ui.Btn("استبدال الكل", ReplaceAll));
        buttons.Children.Add(Ui.Btn("إغلاق", w.Close));
        buttons.Margin = new Thickness(0, 10, 0, 6);
        panel.Children.Add(buttons);
        panel.Children.Add(info);
        find.TextChanged += (_, _) => index = -1;
        find.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { Ui.Run(Next, "بحث"); e.Handled = true; } };
        w.Content = panel;
        _findWindow = w;
        w.Show();
        find.Focus();
    }

    // ------------------------------------------------------------------ conditional formatting
    private void ConditionalDialog()
    {
        var range = SelRange().IsSingleCell ? DataRange() : SelRange();
        var dlg = new FormDialog("تنسيق شرطي: " + range, 480, "إضافة");
        var kind = dlg.Add("الشرط", Combo(ConditionalRule.ArabicNames.Select(kv => (kv.Key, kv.Value)), CfKind.GreaterThan));
        var v1 = dlg.Add("القيمة", new TextBox());
        var v2 = dlg.Add("القيمة الثانية (للشرط «بين»)", new TextBox());
        var fill = dlg.Add("لون التعبئة", Combo(FillColors, "#FFC7CE"));
        var color = dlg.Add("لون الخط", Combo(TextColors, "#9C0006"));
        var bold = dlg.Add("", new CheckBox { Content = "خط عريض" });
        dlg.Validate = () =>
        {
            var probe = new Workbook();
            try
            {
                probe.AddConditionalRule(probe.Sheets[0], new ConditionalRule { Range = range, Kind = Sel<CfKind>(kind), Value1 = v1.Text.Trim(), Value2 = v2.Text.Trim() });
                return Sel<string>(fill) is null && Sel<string>(color) is null && bold.IsChecked != true ? "اختر تنسيقاً واحداً على الأقل." : null;
            }
            catch (ArgumentException ex) { return ex.Message; }
        };
        if (dlg.ShowDialog() != true) return;
        _wb.AddConditionalRule(_sheet, new ConditionalRule
        {
            Range = range, Kind = Sel<CfKind>(kind), Value1 = NullIfEmpty(v1.Text), Value2 = NullIfEmpty(v2.Text),
            Fill = Sel<string>(fill), Color = Sel<string>(color), Bold = bold.IsChecked == true
        });
        AfterModelChange();
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private void ManageRules()
    {
        var dlg = new FormDialog("قواعد التنسيق الشرطي — " + _sheet.Name, 560, "إغلاق");
        var list = new StackPanel();
        void Fill()
        {
            list.Children.Clear();
            if (_sheet.ConditionalRules.Count == 0) list.Children.Add(Ui.Text("لا توجد قواعد.", 13, muted: true));
            for (var i = 0; i < _sheet.ConditionalRules.Count; i++)
            {
                var rule = _sheet.ConditionalRules[i];
                var label = $"{i + 1}. {rule.Range}: {ConditionalRule.ArabicNames[rule.Kind]} {rule.Value1}{(rule.Value2 is null ? "" : " و" + rule.Value2)}";
                var swatch = new Border { Width = 18, Height = 14, Background = rule.Fill is { } f ? SheetPrinter.Brush(f) : null, BorderBrush = System.Windows.Media.Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(6, 0, 6, 0) };
                var del = Ui.Btn("حذف", () => { Workbook.GuardFormatting(_sheet); _sheet.ConditionalRules.Remove(rule); AfterModelChange(); Fill(); });
                var up = Ui.Btn("▲", () => { var k = _sheet.ConditionalRules.IndexOf(rule); if (k > 0) { _sheet.ConditionalRules.RemoveAt(k); _sheet.ConditionalRules.Insert(k - 1, rule); AfterModelChange(); Fill(); } }, tooltip: "أولوية أعلى");
                del.IsEnabled = up.IsEnabled = _canEdit;
                list.Children.Add(Ui.Row(swatch, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, MinWidth = 330 }, up, del));
            }
        }
        Fill();
        dlg.AddElement(Ui.Text("القاعدة الأعلى لها الأولوية عند تعارض الألوان.", 12, muted: true));
        dlg.AddElement(list);
        dlg.ShowDialog();
    }

    // ------------------------------------------------------------------ data validation
    private void ValidationDialog()
    {
        var range = SelRange();
        var existing = _sheet.Validations.LastOrDefault(v => v.Range.Contains(range.TopLeft));
        var dlg = new FormDialog("التحقق من البيانات: " + range, 480, "تطبيق");
        var kind = dlg.Add("النوع", Combo(ValidationRule.ArabicNames.Select(kv => ((ValidationKind?)kv.Key, kv.Value)).Prepend(((ValidationKind?)null, "(إزالة التحقق من التحديد)")), existing?.Kind ?? ValidationKind.List));
        var items = dlg.Add("عناصر القائمة (سطر لكل عنصر أو مفصولة بفواصل)", new TextBox { AcceptsReturn = true, Height = 70, Text = existing is null ? "" : string.Join("\n", existing.Items), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        string Bound(double? v) => v is null ? "" : existing?.Kind == ValidationKind.Date ? DateTime.FromOADate(v.Value).ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) : v.Value.ToString(CultureInfo.InvariantCulture);
        var min = dlg.Add("الحد الأدنى (رقم، أو تاريخ 2026/01/31)", new TextBox { Text = Bound(existing?.Min) });
        var max = dlg.Add("الحد الأعلى", new TextBox { Text = Bound(existing?.Max) });
        var blank = dlg.Add("", new CheckBox { Content = "السماح بالفراغ", IsChecked = existing?.AllowBlank ?? true });
        var msg = dlg.Add("رسالة الخطأ (اختياري)", new TextBox { Text = existing?.Message ?? "" });
        ValidationRule? rule = null;
        dlg.Validate = () =>
        {
            var k = Sel<ValidationKind?>(kind);
            if (k is null) { rule = null; return null; }
            double? Parse(string s)
            {
                s = s.Trim();
                if (s.Length == 0) return null;
                if (k == ValidationKind.Date && Workbook.TryParseDateInput(s, out var d, out _)) return d;
                return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : throw new FormatException("قيمة حد غير صالحة: " + s);
            }
            try
            {
                rule = new ValidationRule
                {
                    Range = range, Kind = k.Value, AllowBlank = blank.IsChecked == true, Message = NullIfEmpty(msg.Text),
                    Items = items.Text.Split(['\n', ',', '،', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList(),
                    Min = Parse(min.Text), Max = Parse(max.Text)
                };
                new Workbook().AddValidation(new Workbook().Sheets[0], rule);
                return null;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException) { return ex.Message; }
        };
        if (dlg.ShowDialog() != true) return;
        Workbook.GuardFormatting(_sheet);
        _sheet.Validations.RemoveAll(v => range.Contains(v.Range.TopLeft) && range.Contains(new CellRef(v.Range.Bottom, v.Range.Right)));
        if (rule is not null) _wb.AddValidation(_sheet, rule);
        AfterModelChange();
        var bad = _wb.InvalidCells(_sheet);
        _status.Text = rule is null ? "أُزيل التحقق" : bad.Count > 0 ? $"تنبيه: {bad.Count} خلية حالية تخالف قواعد التحقق" : "تم تطبيق التحقق";
    }

    private void ShowInvalid()
    {
        var bad = _wb.InvalidCells(_sheet);
        if (bad.Count == 0) { Ui.Info("كل القيم الحالية مطابقة لقواعد التحقق."); return; }
        Select(bad[0]);
        foreach (var r in bad.Skip(1).Take(5000))
        {
            var (g, item) = Locate(r.Row);
            if (item is not null && item.Row == r.Row && g == _grid) _grid.SelectedCells.Add(new DataGridCellInfo(item, _grid.Columns[r.Col]));
        }
        _status.Text = $"{bad.Count} خلية مخالفة: {string.Join("، ", bad.Take(10))}{(bad.Count > 10 ? "…" : "")}";
    }

    // ------------------------------------------------------------------ notes
    private void EditNote()
    {
        var text = Ui.Prompt("ملاحظة على " + _cur, "نص الملاحظة:", _sheet.Get(_cur)?.Note, multiline: true);
        if (text is null) return;
        SetNote(text);
    }

    private void SetNote(string? text)
    {
        _wb.SetNote(_sheet, _cur, text);
        AfterModelChange();
    }

    // ------------------------------------------------------------------ view
    private void FreezeAt(int rows, int cols)
    {
        _wb.Freeze(_sheet, rows, cols);
        AfterModelChange(layout: true);
        _status.Text = rows + cols == 0 ? "أُلغي التجميد" : $"تجميد {rows} صف و{cols} عمود";
    }

    private void ToggleGridlines()
    {
        _sheet.ShowGridlines = !_sheet.ShowGridlines;
        AfterModelChange(layout: true);
    }

    // ------------------------------------------------------------------ charts
    private void ChartDialog()
    {
        var range = DataRange();
        var dlg = new FormDialog("رسم بياني من " + range, 440, "إنشاء");
        var kind = dlg.Add("النوع", Combo(ChartDef.ArabicNames.Select(kv => (kv.Key, kv.Value)), ChartKind.Column));
        var title = dlg.Add("العنوان", new TextBox());
        var rows = dlg.Add("", new CheckBox { Content = "السلاسل في الصفوف (بدلاً من الأعمدة)" });
        dlg.AddElement(Ui.Text("العمود الأول (أو الصف الأول) النصي يُستخدم كتصنيفات، والصف الأول كأسماء السلاسل.", 12, muted: true, wrap: true));
        if (dlg.ShowDialog() != true) return;
        var chart = _wb.AddChart(_sheet, Sel<ChartKind>(kind), range, NullIfEmpty(title.Text));
        chart.SeriesInRows = rows.IsChecked == true;
        MarkDirty();
        new ChartWindow(_wb, _sheet, chart, _culture) { Owner = this }.Show();
    }

    private void ChartsList()
    {
        if (_sheet.Charts.Count == 0) { Ui.Info("لا توجد رسوم بيانية في هذه الورقة. حدد بيانات ثم «إدراج ← رسم بياني»."); return; }
        var dlg = new FormDialog("الرسوم البيانية — " + _sheet.Name, 520, "إغلاق");
        var list = new StackPanel();
        void Fill()
        {
            list.Children.Clear();
            foreach (var ch in _sheet.Charts.ToList())
            {
                var c = ch;
                var open = Ui.Btn("فتح", () => new ChartWindow(_wb, _sheet, c, _culture) { Owner = this }.Show());
                var del = Ui.Btn("حذف", () => { Workbook.GuardStructure(_sheet); _sheet.Charts.Remove(c); MarkDirty(); Fill(); });
                del.IsEnabled = _canEdit;
                list.Children.Add(Ui.Row(new TextBlock { Text = $"{ChartDef.ArabicNames[c.Kind]} — {c.Title ?? "بدون عنوان"} ({c.Data})", MinWidth = 330, VerticalAlignment = VerticalAlignment.Center }, open, del));
            }
        }
        Fill();
        dlg.AddElement(list);
        dlg.ShowDialog();
    }

    // ------------------------------------------------------------------ pivot tables
    private void PivotDialog()
    {
        var range = DataRange();
        if (range.Rows < 2) { Ui.Error("حدد نطاق بيانات يبدأ بصف عناوين."); return; }
        var headers = Enumerable.Range(range.Left, range.Cols).Select(c => Workbook.Display(_sheet.Get(new CellRef(range.Top, c))?.Value, null, _culture).Trim()).Where(h => h.Length > 0).Distinct().ToList();
        if (headers.Count < 2) { Ui.Error("صف العناوين يجب أن يحتوي اسمين على الأقل."); return; }
        var dlg = new FormDialog("جدول محوري من " + range, 460, "إنشاء");
        var rowF = dlg.Add("حقل الصفوف", Combo(headers.Select(h => (h, h)), headers[0]));
        var colF = dlg.Add("حقل الأعمدة (اختياري)", Combo(headers.Select(h => ((string?)h, h)).Prepend(((string?)null, "(بدون)")), null));
        var valF = dlg.Add("حقل القيم", Combo(headers.Select(h => (h, h)), headers.Count > 1 ? headers[^1] : headers[0]));
        var agg = dlg.Add("التجميع", Combo(PivotDef.ArabicNames.Select(kv => (kv.Key, kv.Value)), PivotAgg.Sum));
        var where = dlg.Add("المكان", Combo([(true, "ورقة جديدة"), (false, "بجانب البيانات في هذه الورقة")], true));
        if (dlg.ShowDialog() != true) return;
        var p = new PivotDef
        {
            SourceSheet = _sheet.Name, Source = range, RowField = Sel<string>(rowF)!, ColumnField = Sel<string>(colF), ValueField = Sel<string>(valF)!,
            Aggregate = Sel<PivotAgg>(agg)
        };
        Sheet target;
        if (Sel<bool>(where))
        {
            var name = "محوري"; var i = 2;
            while (_wb.Sheet(name) is not null) name = $"محوري{i++}";
            target = _wb.AddSheet(name);
            target.RightToLeft = _sheet.RightToLeft;
            p.TargetSheet = target.Name; p.TargetRow = 0; p.TargetCol = 0;
        }
        else
        {
            target = _sheet;
            p.TargetSheet = _sheet.Name; p.TargetRow = range.Top; p.TargetCol = range.Right + 2;
            var area = new CellRange(p.TargetRow, p.TargetCol, p.TargetRow + 200, p.TargetCol + 30);
            if (_sheet.UsedCells.Any(kv => area.Contains(kv.Key) && kv.Value.Input is not null)
                && !Ui.Confirm("توجد بيانات في منطقة الإخراج بجانب المصدر وقد تُستبدل. متابعة؟", danger: true, yes: "متابعة")) return;
        }
        try { _wb.AddPivot(p); }
        catch
        {
            if (target != _sheet && !target.UsedCells.Any()) _wb.RemoveSheet(target.Name);
            throw;
        }
        MarkDirty(); BuildTabs(); LoadSheet(target);
        _status.Text = "أُنشئ الجدول المحوري. حدّثه بعد تعديل البيانات من «إدراج ← تحديث الجداول المحورية».";
    }

    private void RefreshPivots()
    {
        if (_wb.Pivots.Count == 0) { Ui.Info("لا توجد جداول محورية في هذا الملف."); return; }
        var errors = new List<string>();
        foreach (var p in _wb.Pivots)
        {
            try { _wb.RefreshPivot(p); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { errors.Add($"{p.TargetSheet}: {ex.Message}"); }
        }
        AfterModelChange();
        if (errors.Count > 0) Ui.Error("تعذر تحديث بعض الجداول:\n" + string.Join("\n", errors));
        else _status.Text = $"حُدّث {_wb.Pivots.Count} جدول محوري";
    }

    // ------------------------------------------------------------------ page setup & print
    private void PageSetupDialog()
    {
        var p = _sheet.PageSetup;
        var dlg = new FormDialog("إعداد الصفحة — " + _sheet.Name, 480, "حفظ");
        var paper = dlg.Add("حجم الورق", Combo(new[] { "A4", "A3", "A5", "Letter", "Legal" }.Select(x => (x, x)), p.Paper));
        var orient = dlg.Add("الاتجاه", Combo([(false, "عمودي"), (true, "أفقي")], p.Landscape));
        var fit = dlg.Add("", new CheckBox { Content = "احتواء العرض في صفحة واحدة", IsChecked = p.FitToWidth });
        var grid = dlg.Add("", new CheckBox { Content = "طباعة خطوط الشبكة", IsChecked = p.Gridlines });
        var nums = dlg.Add("", new CheckBox { Content = "ترقيم الصفحات في التذييل", IsChecked = p.PageNumbers });
        var repeat = dlg.Add("عدد صفوف العناوين المكررة أعلى كل صفحة", new TextBox { Text = p.RepeatRows.ToString(CultureInfo.InvariantCulture) });
        var area = dlg.Add("نطاق الطباعة (فارغ = كل البيانات)", new TextBox { Text = p.PrintArea?.ToString() ?? "", FlowDirection = FlowDirection.LeftToRight });
        var margins = dlg.Add("الهوامش بالملم: أعلى، أسفل، يمين، يسار", new TextBox { Text = string.Join(", ", new[] { p.MarginTopMm, p.MarginBottomMm, p.MarginRightMm, p.MarginLeftMm }.Select(v => v.ToString(CultureInfo.InvariantCulture))), FlowDirection = FlowDirection.LeftToRight });
        var header = dlg.Add("رأس الصفحة (يدعم &[Page] و&[Pages])", new TextBox { Text = p.Header ?? "" });
        var footer = dlg.Add("تذييل الصفحة", new TextBox { Text = p.Footer ?? "" });
        double[] m = [];
        dlg.Validate = () =>
        {
            if (!int.TryParse(repeat.Text.Trim(), out var rr) || rr is < 0 or > 50) return "عدد الصفوف المكررة بين 0 و50.";
            if (area.Text.Trim().Length > 0 && !CellRange.TryParse(area.Text.Trim(), out _)) return "نطاق طباعة غير صالح (مثال A1:F40).";
            var parts = margins.Text.Split([',', '،'], StringSplitOptions.TrimEntries);
            if (parts.Length != 4 || parts.Any(x => !double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v is < 0 or > 80)) return "أدخل أربع هوامش بين 0 و80 ملم.";
            m = parts.Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            return null;
        };
        if (dlg.ShowDialog() != true) return;
        Workbook.GuardFormatting(_sheet);
        p.Paper = Sel<string>(paper) ?? "A4"; p.Landscape = Sel<bool>(orient); p.FitToWidth = fit.IsChecked == true;
        p.Gridlines = grid.IsChecked == true; p.PageNumbers = nums.IsChecked == true; p.RepeatRows = int.Parse(repeat.Text.Trim(), CultureInfo.InvariantCulture);
        p.PrintArea = CellRange.TryParse(area.Text.Trim(), out var pa) ? pa : null;
        (p.MarginTopMm, p.MarginBottomMm, p.MarginRightMm, p.MarginLeftMm) = (m[0], m[1], m[2], m[3]);
        p.Header = NullIfEmpty(header.Text); p.Footer = NullIfEmpty(footer.Text);
        MarkDirty();
        _status.Text = $"إعداد الصفحة: {PrintLayout.Paginate(_sheet).Pages.Count} صفحة";
    }

    private void SetPrintArea()
    {
        Workbook.GuardFormatting(_sheet);
        var range = SelRange();
        _sheet.PageSetup.PrintArea = range.IsSingleCell ? null : range;
        MarkDirty();
        _status.Text = range.IsSingleCell ? "أُلغي نطاق الطباعة" : "نطاق الطباعة: " + range;
    }

    private void Print()
    {
        CommitIfEditing();
        var doc = SheetPrinter.Build(_wb, _sheet, _culture, out var plan);
        if (plan.Pages.Count == 0 || !_sheet.UsedCells.Any()) { Ui.Info("الورقة فارغة."); return; }
        var preview = new HhWindow($"معاينة الطباعة — {_sheet.Name} ({plan.Pages.Count} صفحة)", 900, 800) { Owner = this };
        var viewer = new DocumentViewer { Document = doc, FlowDirection = FlowDirection.LeftToRight };
        var bar = Ui.Row(
            Ui.Btn("🖨 طباعة…", () =>
            {
                var pd = new PrintDialog();
                if (pd.ShowDialog() != true) return;
                pd.PrintDocument(doc.DocumentPaginator, _name + " - " + _sheet.Name);
                _s.Sys.Audit.Write(_s.User, "طباعة جدول", newValues: new { _name, sheet = _sheet.Name, pages = plan.Pages.Count }, source: "المستندات والجداول");
            }, "Hh.PrimaryButton"),
            Ui.Text(plan.Scale < 1 ? $"  مقياس الطباعة {plan.Scale:P0} (احتواء العرض)" : "", 12, muted: true),
            Ui.Text(plan.Truncated ? $"  عُرضت أول {PrintLayout.MaxPages} صفحة فقط" : "", 12, muted: true),
            Ui.Text("  للحفظ PDF اختر طابعة «Microsoft Print to PDF».", 12, muted: true));
        bar.Margin = new Thickness(10, 8, 10, 6);
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar); dock.Children.Add(viewer);
        preview.Content = dock;
        preview.Show();
    }

    // ------------------------------------------------------------------ protection
    private void ProtectDialog()
    {
        if (_sheet.Protection.IsProtected) { Ui.Info("الورقة محمية بالفعل."); return; }
        var dlg = new FormDialog("حماية الورقة — " + _sheet.Name, 460, "حماية");
        dlg.AddElement(Ui.Text("الحماية تمنع تعديل الخلايا المقفلة (كل الخلايا مقفلة افتراضياً؛ استخدم «تبديل قفل الخلايا المحددة» قبل الحماية لترك خلايا للإدخال). هي حماية من التعديل غير المقصود وليست تشفيراً للملف.", 12, muted: true, wrap: true));
        var pw = dlg.Add("كلمة المرور (اختيارية)", new PasswordBox());
        var pw2 = dlg.Add("تأكيد كلمة المرور", new PasswordBox());
        var fmt = dlg.Add("", new CheckBox { Content = "السماح بتغيير التنسيق" });
        var sort = dlg.Add("", new CheckBox { Content = "السماح بالفرز والتصفية" });
        dlg.Validate = () => pw.Password != pw2.Password ? "كلمتا المرور غير متطابقتين." : null;
        if (dlg.ShowDialog() != true) return;
        _wb.Protect(_sheet, pw.Password.Length == 0 ? null : pw.Password, fmt.IsChecked == true, sort.IsChecked == true);
        AfterModelChange(layout: true);
        _s.Sys.Audit.Write(_s.User, "حماية ورقة", newValues: new { _name, sheet = _sheet.Name }, source: "المستندات والجداول");
    }

    private void UnprotectDialog()
    {
        if (!_sheet.Protection.IsProtected) { Ui.Info("الورقة غير محمية."); return; }
        string? pw = null;
        if (_sheet.Protection.PasswordHash is not null)
        {
            pw = Ui.PromptPassword("إلغاء الحماية", "كلمة مرور الورقة:");
            if (pw is null) return;
        }
        if (!_wb.Unprotect(_sheet, pw)) { Ui.Error("كلمة المرور غير صحيحة."); return; }
        AfterModelChange(layout: true);
        _s.Sys.Audit.Write(_s.User, "إلغاء حماية ورقة", newValues: new { _name, sheet = _sheet.Name }, source: "المستندات والجداول");
    }

    private void ToggleLock()
    {
        if (_sheet.Protection.IsProtected) { Ui.Error("ألغِ حماية الورقة أولاً لتغيير قفل الخلايا."); return; }
        var refs = SelectedRefs().ToList();
        var unlock = refs.Any(r => _sheet.Get(r)?.Style?.Unlocked != true);
        foreach (var r in refs)
        {
            var st = _sheet.Get(r)?.Style?.Clone() ?? new CellStyle();
            st.Unlocked = unlock;
            _wb.SetStyle(_sheet, r, st);
        }
        MarkDirty();
        _status.Text = unlock ? $"{refs.Count} خلية غير مقفلة (قابلة للتعديل بعد الحماية)" : $"{refs.Count} خلية مقفلة";
    }
    /// <summary>Phase 3 local formula helper (ƒx): explains the current formula in Arabic and offers common
    /// starters; choosing one writes it into the formula bar through the normal commit path. Fully local.</summary>
    private void ShowFormulaHelper()
    {
        var copilot = HudHud360.Engines.Design.CopilotService.ForDesigner(() => new HudHud360.Domain.Platform.SystemDesign());
        var explain = copilot.ExplainFormulaAr(_formula.Text);
        var common = copilot.CommonFormulas();
        var chosen = Ui.Choose("مساعد الصيغ (ƒx) — محلي 100%",
            explain + "\n\nاختر صيغة شائعة للإدراج في شريط الصيغة، أو ألغِ للكتابة يدوياً.\n" + HudHud360.Engines.Design.CopilotProposal.PrivacyBadgeAr,
            common.Select(c => c.Formula).ToList(),
            f => common.First(c => c.Formula == f).LabelAr + " — " + f);
        if (chosen is null) return;
        _formula.Text = chosen;
        _formula.Focus();
        _formula.CaretIndex = _formula.Text.Length;
        Commit();
    }

}
