using System.Globalization;
using System.Security.Cryptography;
using HudHud360.Office.Formulas;

namespace HudHud360.Office.Sheets;

/// <summary>Spreadsheet features beyond values/formulas: protection, validation, merges, structure edits, sort/filter,
/// find/replace, conditional formats, charts, pivot tables, notes and visibility.</summary>
public sealed partial class Workbook
{
    // ================================================================ protection
    public bool IsLocked(Sheet s, CellRef r) => s.Protection.IsProtected && s.Get(r)?.Style?.Unlocked != true;

    private void GuardCell(Sheet s, CellRef r)
    {
        if (IsLocked(s, r)) throw new SheetProtectedException($"الخلية {r} مقفلة لأن الورقة «{s.Name}» محمية. ألغِ الحماية أولاً.");
    }

    public static void GuardStructure(Sheet s, bool sortFilter = false)
    {
        if (!s.Protection.IsProtected) return;
        if (sortFilter && s.Protection.AllowSortFilter) return;
        throw new SheetProtectedException($"الورقة «{s.Name}» محمية ولا تسمح بهذا التعديل. ألغِ الحماية أولاً.");
    }

    public static void GuardFormatting(Sheet s)
    {
        if (s.Protection.IsProtected && !s.Protection.AllowFormatting)
            throw new SheetProtectedException($"الورقة «{s.Name}» محمية ولا تسمح بتغيير التنسيق.");
    }

    public void Protect(Sheet s, string? password, bool allowFormatting = false, bool allowSortFilter = false)
    {
        var p = new SheetProtection { IsProtected = true, AllowFormatting = allowFormatting, AllowSortFilter = allowSortFilter };
        if (!string.IsNullOrEmpty(password))
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            p.Salt = Convert.ToBase64String(salt);
            p.PasswordHash = Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32));
        }
        s.Protection = p;
    }

    /// <summary>Returns false when the password is wrong (the sheet stays protected).</summary>
    public bool Unprotect(Sheet s, string? password)
    {
        var p = s.Protection;
        if (!p.IsProtected) return true;
        if (p.PasswordHash is not null)
        {
            if (string.IsNullOrEmpty(password) || p.Salt is null) return false;
            var hash = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(p.Salt), 100_000, HashAlgorithmName.SHA256, 32);
            if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromBase64String(p.PasswordHash))) return false;
        }
        s.Protection = new SheetProtection();
        return true;
    }

    // ================================================================ data validation
    /// <summary>Parses typed dates "yyyy/MM/dd", "yyyy-MM-dd" (optionally " HH:mm[:ss]") into a serial number.</summary>
    public static bool TryParseDateInput(string input, out double serial, out bool hasTime)
    {
        serial = 0; hasTime = false;
        string[] formats = ["yyyy/M/d", "yyyy-M-d", "yyyy/M/d H:mm", "yyyy-M-d H:mm", "yyyy/M/d H:mm:ss", "yyyy-M-d H:mm:ss"];
        if (!DateTime.TryParseExact(input.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        serial = d.ToOADate();
        hasTime = d.TimeOfDay != TimeSpan.Zero || input.Contains(':');
        return true;
    }

    /// <summary>Validates a typed input against the cell's validation rule. Formulas are not validated (like most spreadsheets).</summary>
    public string? ValidateInput(Sheet s, CellRef r, string? input)
    {
        ValidationRule? rule = null;
        foreach (var v in s.Validations) if (v.Range.Contains(r)) rule = v;
        if (rule is null) return null;
        if (string.IsNullOrEmpty(input)) return rule.AllowBlank ? null : rule.Message ?? "هذه الخلية لا تقبل قيمة فارغة.";
        if (input.Length > 1 && input[0] == '=') return null;
        var value = Literal(input);
        bool InRange(double d) => (rule.Min is null || d >= rule.Min) && (rule.Max is null || d <= rule.Max);
        var ok = rule.Kind switch
        {
            ValidationKind.List => rule.Items.Any(i => string.Equals(i.Trim(), FormulaFunctions.Text(value).Trim(), StringComparison.OrdinalIgnoreCase)),
            ValidationKind.WholeNumber => value is double d && d == Math.Floor(d) && InRange(d),
            ValidationKind.Decimal => value is double d && InRange(d),
            ValidationKind.Date => (value is double d ? d : TryParseDateInput(input, out var sd, out _) ? sd : double.NaN) is var dv && !double.IsNaN(dv) && InRange(Math.Floor(dv)),
            ValidationKind.TextLength => InRange(FormulaFunctions.Text(value).Length),
            _ => true
        };
        return ok ? null : rule.Message ?? Describe(rule);
    }

    private static string Describe(ValidationRule r)
    {
        static string N(double? v) => v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
        string Bounds() => (r.Min, r.Max) switch
        {
            ({ }, { }) => $" بين {N(r.Min)} و{N(r.Max)}",
            ({ }, null) => $" لا تقل عن {N(r.Min)}",
            (null, { }) => $" لا تزيد عن {N(r.Max)}",
            _ => ""
        };
        string DateBounds() => (r.Min, r.Max) switch
        {
            ({ } a, { } b) => $" بين {DateTime.FromOADate(a):yyyy/MM/dd} و{DateTime.FromOADate(b):yyyy/MM/dd}",
            ({ } a, null) => $" من {DateTime.FromOADate(a):yyyy/MM/dd}",
            (null, { } b) => $" حتى {DateTime.FromOADate(b):yyyy/MM/dd}",
            _ => ""
        };
        return r.Kind switch
        {
            ValidationKind.List => "القيمة يجب أن تكون من القائمة: " + string.Join("، ", r.Items.Take(12)),
            ValidationKind.WholeNumber => "أدخل عدداً صحيحاً" + Bounds() + ".",
            ValidationKind.Decimal => "أدخل رقماً" + Bounds() + ".",
            ValidationKind.Date => "أدخل تاريخاً (مثل 2026/12/02)" + DateBounds() + ".",
            ValidationKind.TextLength => "طول النص يجب أن يكون" + Bounds() + " حرفاً.",
            _ => "قيمة غير مسموحة."
        };
    }

    public void AddValidation(Sheet s, ValidationRule rule)
    {
        GuardFormatting(s);
        if (rule.Kind == ValidationKind.List && rule.Items.Count == 0) throw new ArgumentException("أدخل عناصر القائمة.");
        if (rule.Min is { } a && rule.Max is { } b && a > b) throw new ArgumentException("الحد الأدنى أكبر من الحد الأعلى.");
        s.Validations.RemoveAll(v => v.Range == rule.Range);
        s.Validations.Add(rule);
    }

    /// <summary>Cells in the range whose current values violate their validation rule (Excel "circle invalid data").</summary>
    public List<CellRef> InvalidCells(Sheet s)
    {
        var bad = new List<CellRef>();
        foreach (var rule in s.Validations)
            foreach (var (r, c) in s.Cells)
                if (rule.Range.Contains(r) && c.Input is { } input && !c.IsFormula && ValidateInput(s, r, input) is not null) bad.Add(r);
        return bad.Distinct().OrderBy(r => r.Row).ThenBy(r => r.Col).ToList();
    }

    // ================================================================ merges
    public void Merge(Sheet s, CellRange range, bool discardOtherValues = false)
    {
        GuardStructure(s);
        if (range.IsSingleCell) return;
        if (range.Count > 1_000_000) throw new ArgumentException("نطاق الدمج كبير جداً.");
        if (s.Merges.Any(m => m.Intersects(range))) throw new ArgumentException("النطاق يتداخل مع خلايا مدمجة. ألغِ الدمج الحالي أولاً.");
        var others = s.Cells.Where(kv => range.Contains(kv.Key) && kv.Key != range.TopLeft && !string.IsNullOrEmpty(kv.Value.Input)).Select(kv => kv.Key).ToList();
        if (others.Count > 0 && !discardOtherValues) throw new MergeDataLossException(others.Count);
        foreach (var o in others) SetRaw(s, o, null);
        s.Merges.Add(range);
        Recalculate(others.Select(o => new CellKey(s.Id, o)));
    }

    public int Unmerge(Sheet s, CellRange range)
    {
        GuardStructure(s);
        return s.Merges.RemoveAll(m => m.Intersects(range));
    }

    // ================================================================ rows / columns
    public void InsertRows(Sheet s, int at, int count) => Structural(s, true, at, count);
    public void DeleteRows(Sheet s, int at, int count) => Structural(s, true, at, -count);
    public void InsertColumns(Sheet s, int at, int count) => Structural(s, false, at, count);
    public void DeleteColumns(Sheet s, int at, int count) => Structural(s, false, at, -count);

    private void Structural(Sheet s, bool rows, int at, int delta)
    {
        GuardStructure(s);
        if (delta == 0) return;
        var max = rows ? CellRef.MaxRows : CellRef.MaxCols;
        if (at < 0 || at >= max) throw new ArgumentOutOfRangeException(nameof(at));
        if (delta > 0 && s.Cells.Keys.Any(k => (rows ? k.Row : k.Col) >= max - delta))
            throw new InvalidOperationException("لا يمكن الإدراج: ستُدفع بيانات خارج حدود الورقة.");

        // 1) move cells (formula text is fixed in step 2)
        var moved = new Dictionary<CellRef, Cell>(s.Cells.Count);
        foreach (var (r, c) in s.Cells)
        {
            var idx = rows ? r.Row : r.Col;
            var span = FormulaShift.AdjustSpan(idx, idx, at, delta, max);
            if (span is null) continue; // deleted
            moved[rows ? new CellRef(span.Value.Lo, r.Col) : new CellRef(r.Row, span.Value.Lo)] = c;
        }
        s.Cells.Clear();
        foreach (var (r, c) in moved) s.Cells[r] = c;

        // 2) rewrite references in every sheet that point into this sheet
        foreach (var t in _sheets)
            foreach (var (r, c) in t.Cells.ToList())
            {
                if (!c.IsFormula || c.Input is null) continue;
                var owner = t;
                var adjusted = FormulaShift.AdjustStructure(c.Input, name => name is null ? owner == s : Sheet(name) == s, rows, at, delta);
                if (adjusted != c.Input) { c.Input = adjusted; ReparseRaw(c); }
            }

        // 3) sizes, visibility and ranges
        ShiftKeys(rows ? s.RowHeights : s.ColumnWidths, at, delta, max);
        ShiftSet(rows ? s.HiddenRows : s.HiddenCols, at, delta, max);
        if (rows) ShiftSet(s.FilteredRows, at, delta, max);
        CellRange? Adj(CellRange r) => AdjustRange(r, rows, at, delta, max);
        ReplaceRanges(s.Merges, Adj, keepSingle: false);
        s.ConditionalRules.RemoveAll(rule => { var n = Adj(rule.Range); if (n is null) return true; rule.Range = n.Value; return false; });
        s.Validations.RemoveAll(v => { var n = Adj(v.Range); if (n is null) return true; v.Range = n.Value; return false; });
        if (s.Filter is { } f)
        {
            if (Adj(f.Range) is { } nf)
            {
                var cols = new Dictionary<int, FilterCriterion>();
                foreach (var (col, crit) in f.Columns)
                {
                    if (rows) { cols[col] = crit; continue; }
                    if (FormulaShift.AdjustSpan(col, col, at, delta, max) is { } nc) cols[nc.Lo] = crit;
                }
                f.Range = nf; f.Columns = cols;
            }
            else { s.Filter = null; s.FilteredRows.Clear(); }
        }
        s.Charts.RemoveAll(ch =>
        {
            var n = Adj(ch.Data); if (n is null) return true; ch.Data = n.Value;
            var anchor = FormulaShift.AdjustSpan(rows ? ch.AnchorRow : ch.AnchorCol, rows ? ch.AnchorRow : ch.AnchorCol, at, delta, max);
            if (anchor is { } a) { if (rows) ch.AnchorRow = a.Lo; else ch.AnchorCol = a.Lo; }
            return false;
        });
        if (s.PageSetup.PrintArea is { } pa) s.PageSetup.PrintArea = Adj(pa);
        foreach (var p in Pivots)
        {
            if (Sheet(p.SourceSheet) == s && Adj(p.Source) is { } ns) p.Source = ns;
            if (Sheet(p.TargetSheet) == s)
            {
                var t = FormulaShift.AdjustSpan(rows ? p.TargetRow : p.TargetCol, rows ? p.TargetRow : p.TargetCol, at, delta, max);
                if (t is { } tv) { if (rows) p.TargetRow = tv.Lo; else p.TargetCol = tv.Lo; }
                p.LastOutput = p.LastOutput is { } lo ? Adj(lo) : null;
            }
        }
        RecalculateAll();
    }

    private void ReparseRaw(Cell c)
    {
        try { c.Ast = FormulaParser.Parse(c.Input!); }
        catch (FormulaSyntaxException) { c.Ast = new FErrorLit(FormulaError.Parse); }
    }

    public static CellRange? AdjustRange(CellRange r, bool rows, int at, int delta, int max)
    {
        var span = FormulaShift.AdjustSpan(rows ? r.Top : r.Left, rows ? r.Bottom : r.Right, at, delta, max);
        if (span is null) return null;
        return rows ? r with { Top = span.Value.Lo, Bottom = span.Value.Hi } : r with { Left = span.Value.Lo, Right = span.Value.Hi };
    }

    private static void ReplaceRanges(List<CellRange> list, Func<CellRange, CellRange?> adj, bool keepSingle)
    {
        var result = new List<CellRange>();
        foreach (var r in list) if (adj(r) is { } n && (keepSingle || !n.IsSingleCell)) result.Add(n);
        list.Clear(); list.AddRange(result);
    }

    private static void ShiftKeys(Dictionary<int, double> d, int at, int delta, int max)
    {
        var copy = d.ToList(); d.Clear();
        foreach (var (k, v) in copy) if (FormulaShift.AdjustSpan(k, k, at, delta, max) is { } n) d[n.Lo] = v;
    }

    private static void ShiftSet(HashSet<int> set, int at, int delta, int max)
    {
        var copy = set.ToList(); set.Clear();
        foreach (var k in copy) if (FormulaShift.AdjustSpan(k, k, at, delta, max) is { } n) set.Add(n.Lo);
    }

    // ================================================================ sort
    /// <summary>Sorts the rows of a range (stable). Numbers &lt; text &lt; logical &lt; errors; blanks always last.
    /// Relative references inside moved formulas move with their row (like Excel).</summary>
    public void Sort(Sheet s, CellRange range, IReadOnlyList<SortKey> keys, bool hasHeader)
    {
        GuardStructure(s, sortFilter: true);
        if (keys.Count == 0) throw new ArgumentException("حدد عموداً للفرز.");
        if (keys.Any(k => k.Col < range.Left || k.Col > range.Right)) throw new ArgumentException("عمود الفرز خارج النطاق.");
        if (s.Merges.Any(m => m.Intersects(range))) throw new InvalidOperationException("لا يمكن فرز نطاق يحتوي خلايا مدمجة.");
        var top = range.Top + (hasHeader ? 1 : 0);
        if (top >= range.Bottom) return;
        var rowsIdx = Enumerable.Range(top, range.Bottom - top + 1).ToList();
        var snapshot = rowsIdx.ToDictionary(r => r, r => Enumerable.Range(range.Left, range.Cols)
            .Select(c => s.Get(new CellRef(r, c)) is { } cell ? (cell.Input, cell.Style, cell.Note) : ((string?)null, (CellStyle?)null, (string?)null)).ToArray());

        int CompareRows(int a, int b)
        {
            foreach (var k in keys)
            {
                var va = s.Get(new CellRef(a, k.Col))?.Value; var vb = s.Get(new CellRef(b, k.Col))?.Value;
                var blankA = va is null or string { Length: 0 }; var blankB = vb is null or string { Length: 0 };
                if (blankA || blankB) { if (blankA && blankB) continue; return blankA ? 1 : -1; }
                var c = SortCompare(va, vb);
                if (c != 0) return k.Ascending ? c : -c;
            }
            return 0;
        }
        var ordered = rowsIdx.Order(Comparer<int>.Create(CompareRows)).ToList(); // LINQ ordering is stable

        foreach (var r in rowsIdx) for (var c = range.Left; c <= range.Right; c++) { var cr = new CellRef(r, c); SetRaw(s, cr, null); s.Cells.Remove(cr); }
        for (var i = 0; i < ordered.Count; i++)
        {
            var src = ordered[i]; var dst = top + i;
            var cells = snapshot[src];
            for (var j = 0; j < cells.Length; j++)
            {
                var (input, style, note) = cells[j];
                if (input is null && style is null && note is null) continue;
                var cr = new CellRef(dst, range.Left + j);
                SetRaw(s, cr, input is not null && input.StartsWith('=') ? FormulaShift.Shift(input, dst - src, 0) : input);
                if (style is not null || note is not null)
                {
                    if (s.Get(cr) is not { } cell) s.Cells[cr] = cell = new Cell();
                    cell.Style = style; cell.Note = note;
                }
            }
        }
        RecalculateAll();
    }

    private static int SortCompare(object? a, object? b)
    {
        static int Rank(object? v) => v switch { double => 0, string => 1, bool => 2, FormulaError => 3, _ => 4 };
        var ra = Rank(a); var rb = Rank(b);
        if (ra != rb) return ra.CompareTo(rb);
        return a switch
        {
            double x => x.CompareTo((double)b!),
            string x => string.Compare(x, (string)b!, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase),
            bool x => x.CompareTo((bool)b!),
            _ => 0
        };
    }

    // ================================================================ auto filter
    public void SetFilter(Sheet s, CellRange range)
    {
        GuardStructure(s, sortFilter: true);
        if (range.Rows < 2) throw new ArgumentException("النطاق يجب أن يحتوي صف عناوين وصف بيانات على الأقل.");
        s.Filter = new SheetFilter { Range = range };
        s.FilteredRows.Clear();
    }

    public void ClearFilter(Sheet s)
    {
        s.Filter = null;
        s.FilteredRows.Clear();
    }

    public void SetFilterCriterion(Sheet s, int col, FilterCriterion? criterion)
    {
        GuardStructure(s, sortFilter: true);
        var f = s.Filter ?? throw new InvalidOperationException("فعّل التصفية أولاً.");
        if (col < f.Range.Left || col > f.Range.Right) throw new ArgumentException("العمود خارج نطاق التصفية.");
        if (criterion is null) f.Columns.Remove(col); else f.Columns[col] = criterion;
        ApplyFilter(s);
    }

    /// <summary>Recomputes rows hidden by the filter. The range grows to include rows added below it.</summary>
    public void ApplyFilter(Sheet s)
    {
        s.FilteredRows.Clear();
        if (s.Filter is not { } f) return;
        // grow over contiguous rows added directly below the range (a separated total row is not swallowed)
        var rowsWithData = s.Cells.Where(kv => kv.Key.Col >= f.Range.Left && kv.Key.Col <= f.Range.Right && !string.IsNullOrEmpty(kv.Value.Input)).Select(kv => kv.Key.Row).ToHashSet();
        var bottom = f.Range.Bottom;
        while (bottom + 1 < CellRef.MaxRows && rowsWithData.Contains(bottom + 1)) bottom++;
        if (bottom > f.Range.Bottom) f.Range = f.Range with { Bottom = bottom };
        if (f.Columns.Count == 0) return;
        for (var r = f.Range.Top + 1; r <= f.Range.Bottom; r++)
            foreach (var (col, crit) in f.Columns)
            {
                var cell = s.Get(new CellRef(r, col));
                if (!FilterMatch(cell, crit)) { s.FilteredRows.Add(r); break; }
            }
    }

    private static bool FilterMatch(Cell? cell, FilterCriterion c)
    {
        var v = cell?.Value;
        var blank = v is null or string { Length: 0 };
        if (c.Values is { } allowed && !allowed.Contains(blank ? "" : Display(v, cell?.Style), StringComparer.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrEmpty(c.Op)) return true;
        switch (c.Op)
        {
            case "blank": return blank;
            case "nonblank": return !blank;
            case "contains": return !blank && FormulaFunctions.Text(v).Contains(c.Value ?? "", StringComparison.OrdinalIgnoreCase);
        }
        if (blank) return false;
        var rhs = Literal(c.Value ?? "");
        if ((v is double) != (rhs is double)) return c.Op == "<>";
        var cmp = FormulaFunctions.Compare(v, rhs);
        return c.Op switch { "=" => cmp == 0, "<>" => cmp != 0, ">" => cmp > 0, "<" => cmp < 0, ">=" => cmp >= 0, "<=" => cmp <= 0, _ => true };
    }

    /// <summary>Distinct display values of a column inside the filter range (for the value checklist).</summary>
    public List<string> DistinctValues(Sheet s, int col, CellRange range, int limit = 1000)
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var r = range.Top + 1; r <= range.Bottom && set.Count < limit; r++)
        {
            var cell = s.Get(new CellRef(r, col));
            set.Add(cell?.Value is null or string { Length: 0 } ? "" : Display(cell.Value, cell.Style));
        }
        return [.. set];
    }

    // ================================================================ find / replace
    public List<(Sheet Sheet, CellRef Cell)> Find(Sheet current, string text, FindOptions o)
    {
        var result = new List<(Sheet, CellRef)>();
        if (string.IsNullOrEmpty(text)) return result;
        foreach (var s in o.AllSheets ? _sheets : [current])
            foreach (var (r, c) in s.Cells.OrderBy(k => k.Key.Row).ThenBy(k => k.Key.Col))
                if (Matches(SearchText(c, o), text, o)) result.Add((s, r));
        return result;
    }

    /// <summary>Replaces text in cell inputs. Locked cells on protected sheets and replacements that would break a formula are skipped.</summary>
    public (int Replaced, int Skipped) Replace(Sheet current, string find, string replacement, FindOptions o)
    {
        if (string.IsNullOrEmpty(find)) return (0, 0);
        int done = 0, skipped = 0;
        var cmp = o.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (var (s, r) in Find(current, find, o))
        {
            var c = s.Get(r)!;
            if (c.Input is null || (c.IsFormula && !o.InFormulas)) continue;
            if (IsLocked(s, r)) { skipped++; continue; }
            var updated = o.WholeCell ? replacement : c.Input.Replace(find, replacement, cmp);
            if (updated == c.Input) continue;
            if (updated.Length > 1 && updated[0] == '=')
            {
                try { FormulaParser.Parse(updated); } catch (FormulaSyntaxException) { skipped++; continue; }
            }
            SetRaw(s, r, updated);
            done++;
        }
        if (done > 0) RecalculateAll();
        return (done, skipped);
    }

    private static string SearchText(Cell c, FindOptions o) =>
        o.InFormulas || !c.IsFormula ? c.Input ?? "" : Display(c.Value, c.Style);

    private static bool Matches(string hay, string needle, FindOptions o)
    {
        var cmp = o.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return o.WholeCell ? string.Equals(hay.Trim(), needle.Trim(), cmp) : hay.Contains(needle, cmp);
    }

    // ================================================================ conditional formatting
    private readonly Dictionary<string, (int Version, object Data)> _cfCache = [];

    public void AddConditionalRule(Sheet s, ConditionalRule rule)
    {
        GuardFormatting(s);
        if (rule.Kind is CfKind.GreaterThan or CfKind.LessThan or CfKind.EqualTo or CfKind.NotEqualTo or CfKind.TextContains && string.IsNullOrWhiteSpace(rule.Value1))
            throw new ArgumentException("أدخل القيمة المطلوبة للقاعدة.");
        if (rule.Kind == CfKind.Between && (string.IsNullOrWhiteSpace(rule.Value1) || string.IsNullOrWhiteSpace(rule.Value2)))
            throw new ArgumentException("أدخل القيمتين.");
        if (rule.Kind is CfKind.Top or CfKind.Bottom && (!int.TryParse(rule.Value1, out var n) || n < 1))
            throw new ArgumentException("أدخل عدداً صحيحاً موجباً.");
        s.ConditionalRules.Add(rule);
    }

    /// <summary>Base style overlaid by the first matching conditional rule.</summary>
    public CellStyle? EffectiveStyle(Sheet s, CellRef r)
    {
        // Like Excel: every matching rule applies; for a conflicting property the earlier (higher priority) rule wins.
        var baseStyle = s.Get(r)?.Style;
        CellStyle? st = null;
        bool fillSet = false, colorSet = false;
        foreach (var rule in s.ConditionalRules)
        {
            if (!rule.Range.Contains(r) || !RuleMatches(s, rule, r)) continue;
            st ??= baseStyle?.Clone() ?? new CellStyle();
            if (rule.Fill is not null && !fillSet) { st.Fill = rule.Fill; fillSet = true; }
            if (rule.Color is not null && !colorSet) { st.Color = rule.Color; colorSet = true; }
            if (rule.Bold) st.Bold = true;
        }
        return st ?? baseStyle;
    }

    public bool RuleMatches(Sheet s, ConditionalRule rule, CellRef r)
    {
        var v = s.Get(r)?.Value;
        var blank = v is null or string { Length: 0 };
        switch (rule.Kind)
        {
            case CfKind.Blank: return blank;
            case CfKind.NotBlank: return !blank;
            case CfKind.TextContains: return !blank && FormulaFunctions.Text(v).Contains(rule.Value1 ?? "", StringComparison.OrdinalIgnoreCase);
        }
        if (blank || v is FormulaError) return false;
        switch (rule.Kind)
        {
            case CfKind.Duplicate or CfKind.Unique:
            {
                var counts = (Dictionary<string, int>)CfData(s, rule, () =>
                {
                    var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (k, c) in s.Cells)
                        if (rule.Range.Contains(k) && c.Value is not (null or string { Length: 0 })) { var t = FormulaFunctions.Text(c.Value); d[t] = d.GetValueOrDefault(t) + 1; }
                    return d;
                });
                var dup = counts.GetValueOrDefault(FormulaFunctions.Text(v)) > 1;
                return rule.Kind == CfKind.Duplicate ? dup : !dup;
            }
            case CfKind.AboveAverage or CfKind.BelowAverage or CfKind.Top or CfKind.Bottom:
            {
                if (v is not double d) return false;
                var nums = (List<double>)CfData(s, rule, () => s.Cells.Where(kv => rule.Range.Contains(kv.Key) && kv.Value.Value is double).Select(kv => (double)kv.Value.Value!).OrderDescending().ToList());
                if (nums.Count == 0) return false;
                if (rule.Kind == CfKind.AboveAverage) return d > nums.Average();
                if (rule.Kind == CfKind.BelowAverage) return d < nums.Average();
                var n = Math.Min(int.TryParse(rule.Value1, out var k) ? k : 10, nums.Count);
                return rule.Kind == CfKind.Top ? d >= nums[n - 1] : d <= nums[^n];
            }
        }
        var a = Literal(rule.Value1 ?? "");
        if ((v is double) != (a is double)) return rule.Kind == CfKind.NotEqualTo;
        var cmp = FormulaFunctions.Compare(v, a);
        return rule.Kind switch
        {
            CfKind.GreaterThan => cmp > 0,
            CfKind.LessThan => cmp < 0,
            CfKind.EqualTo => cmp == 0,
            CfKind.NotEqualTo => cmp != 0,
            CfKind.Between => cmp >= 0 && FormulaFunctions.Compare(v, Literal(rule.Value2 ?? "")) <= 0,
            _ => false
        };
    }

    private object CfData(Sheet s, ConditionalRule rule, Func<object> build)
    {
        var key = s.Id + ":" + rule.Id;
        if (_cfCache.TryGetValue(key, out var e) && e.Version == Version) return e.Data;
        var data = build();
        _cfCache[key] = (Version, data);
        return data;
    }

    // ================================================================ charts
    public ChartDef AddChart(Sheet s, ChartKind kind, CellRange data, string? title = null)
    {
        GuardStructure(s);
        if (data.Count < 2) throw new ArgumentException("حدد نطاق بيانات من خليتين على الأقل.");
        var ch = new ChartDef { Kind = kind, Data = data, Title = title, AnchorRow = data.Top, AnchorCol = data.Right + 2 };
        if (GetChartData(s, ch).Series.Count == 0) throw new ArgumentException("لا توجد أرقام في النطاق المحدد.");
        s.Charts.Add(ch);
        return ch;
    }

    /// <summary>Categories and numeric series of a chart. Hidden/filtered rows and columns are not plotted (like Excel).</summary>
    public ChartData GetChartData(Sheet s, ChartDef c)
    {
        var data = new ChartData();
        var r = c.Data;
        var visRows = Enumerable.Range(r.Top, r.Rows).Where(s.IsRowVisible).ToList();
        var visCols = Enumerable.Range(r.Left, r.Cols).Where(s.IsColVisible).ToList();
        // orient so that "lines" are categories and "series" are the other axis
        var lines = c.SeriesInRows ? visCols : visRows;
        var series = c.SeriesInRows ? visRows : visCols;
        object? At(int line, int ser) => (c.SeriesInRows ? s.Get(new CellRef(ser, line)) : s.Get(new CellRef(line, ser)))?.Value;
        var header = c.HasHeader && lines.Count > 1 ? lines[0] : (int?)null;
        var dataLines = header is null ? lines : lines.Skip(1).ToList();
        // the first series column is used as categories when it is not numeric or when there are several columns
        int? catSer = series.Count > 1 && dataLines.Any(l => At(l, series[0]) is string) ? series[0] : null;
        if (catSer is null && series.Count > 1 && c.Kind != ChartKind.Scatter && dataLines.All(l => At(l, series[0]) is not double)) catSer = series[0];
        if (dataLines.Count > ChartData.MaxPoints) { dataLines = dataLines.Take(ChartData.MaxPoints).ToList(); data.Truncated = true; }
        foreach (var l in dataLines)
            data.Categories.Add(catSer is { } cs ? Display(At(l, cs), null) : (c.SeriesInRows ? CellRef.ColName(l) : (l + 1).ToString(CultureInfo.InvariantCulture)));
        var n = 0;
        foreach (var ser in series)
        {
            if (ser == catSer) continue;
            var values = dataLines.Select(l => At(l, ser) is double d ? d : (double?)null).ToArray();
            if (values.All(v => v is null)) continue;
            n++;
            var name = header is { } h && At(h, ser) is { } hv ? Display(hv, null) : "سلسلة " + n;
            data.Series.Add(new ChartSeries(name, values));
        }
        return data;
    }

    // ================================================================ pivot tables
    public const int MaxPivotRows = 10_000, MaxPivotCols = 500;

    public PivotResult ComputePivot(PivotDef p)
    {
        var src = Sheet(p.SourceSheet) ?? throw new ArgumentException($"الورقة «{p.SourceSheet}» غير موجودة.");
        var r = p.Source;
        if (r.Rows < 2) throw new ArgumentException("نطاق المصدر يجب أن يحتوي صف عناوين وبيانات.");
        int Field(string? name, bool required)
        {
            if (string.IsNullOrWhiteSpace(name)) return required ? throw new ArgumentException("حدد الحقل.") : -1;
            for (var c = r.Left; c <= r.Right; c++)
                if (string.Equals(Display(src.Get(new CellRef(r.Top, c))?.Value, null).Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) return c;
            throw new ArgumentException($"الحقل «{name}» غير موجود في صف العناوين.");
        }
        int rowF = Field(p.RowField, true), colF = Field(p.ColumnField, false), valF = Field(p.ValueField, true);
        var acc = new Dictionary<(string R, string C), Acc>();
        var rowKeys = new HashSet<string>(); var colKeys = new HashSet<string>();
        static string Key(object? v) => v is null or string { Length: 0 } ? "(فارغ)" : Display(v, null);
        for (var row = r.Top + 1; row <= r.Bottom; row++)
        {
            var rk = Key(src.Get(new CellRef(row, rowF))?.Value);
            var ck = colF < 0 ? "" : Key(src.Get(new CellRef(row, colF))?.Value);
            var v = src.Get(new CellRef(row, valF))?.Value;
            if (rk == "(فارغ)" && (colF < 0 || ck == "(فارغ)") && v is null) continue; // empty row
            rowKeys.Add(rk); colKeys.Add(ck);
            if (rowKeys.Count > MaxPivotRows || colKeys.Count > MaxPivotCols) throw new InvalidOperationException("الجدول المحوري كبير جداً (عدد القيم المختلفة يتجاوز الحد).");
            foreach (var k in new[] { (rk, ck), (rk, "\u0001"), ("\u0001", ck), ("\u0001", "\u0001") })
            {
                if (!acc.TryGetValue(k, out var a)) acc[k] = a = new Acc();
                a.Add(v);
            }
        }
        var rks = SortKeys(rowKeys); var cks = SortKeys(colKeys);
        var result = new PivotResult
        {
            Values = new double?[rks.Count, cks.Count], RowTotals = new double?[rks.Count], ColumnTotals = new double?[cks.Count]
        };
        result.RowKeys.AddRange(rks); result.ColumnKeys.AddRange(cks);
        double? Get((string, string) k) => acc.TryGetValue(k, out var a) ? a.Result(p.Aggregate) : null;
        for (var i = 0; i < rks.Count; i++)
        {
            for (var j = 0; j < cks.Count; j++) result.Values[i, j] = Get((rks[i], cks[j]));
            result.RowTotals[i] = Get((rks[i], "\u0001"));
        }
        for (var j = 0; j < cks.Count; j++) result.ColumnTotals[j] = Get(("\u0001", cks[j]));
        result.GrandTotal = Get(("\u0001", "\u0001"));
        return result;
    }

    private static List<string> SortKeys(IEnumerable<string> keys)
    {
        var list = keys.ToList();
        var allNum = list.All(k => k == "(فارغ)" || double.TryParse(k, NumberStyles.Float, CultureInfo.InvariantCulture, out _));
        return allNum
            ? list.OrderBy(k => k == "(فارغ)" ? double.MaxValue : double.Parse(k, CultureInfo.InvariantCulture)).ToList()
            : list.OrderBy(k => k == "(فارغ)" ? 1 : 0).ThenBy(k => k, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private sealed class Acc
    {
        public double Sum; public int Count; public int NumCount; public double Min = double.MaxValue; public double Max = double.MinValue;
        public void Add(object? v)
        {
            if (v is null or string { Length: 0 }) return;
            Count++;
            if (v is double d) { Sum += d; NumCount++; Min = Math.Min(Min, d); Max = Math.Max(Max, d); }
        }
        public double? Result(PivotAgg agg) => agg switch
        {
            PivotAgg.Count => Count,
            PivotAgg.Sum => NumCount == 0 ? null : Sum,
            PivotAgg.Average => NumCount == 0 ? null : Sum / NumCount,
            PivotAgg.Min => NumCount == 0 ? null : Min,
            PivotAgg.Max => NumCount == 0 ? null : Max,
            _ => null
        };
    }

    /// <summary>Adds a pivot table and writes it to the target sheet.</summary>
    public PivotDef AddPivot(PivotDef p)
    {
        ComputePivot(p); // validates fields before anything is written
        Pivots.Add(p);
        try { RefreshPivot(p); }
        catch { Pivots.Remove(p); throw; }
        return p;
    }

    /// <summary>Recomputes the pivot and rewrites its output area (as values). Returns the written range.</summary>
    public CellRange RefreshPivot(PivotDef p)
    {
        var target = Sheet(p.TargetSheet) ?? throw new ArgumentException($"الورقة «{p.TargetSheet}» غير موجودة.");
        GuardStructure(target);
        var res = ComputePivot(p);
        var hasCols = !string.IsNullOrWhiteSpace(p.ColumnField);
        var width = 1 + (hasCols ? res.ColumnKeys.Count + 1 : 1);
        var height = 1 + res.RowKeys.Count + 1;
        var output = new CellRange(p.TargetRow, p.TargetCol, p.TargetRow + height - 1, p.TargetCol + width - 1);
        if (output.Bottom >= CellRef.MaxRows || output.Right >= CellRef.MaxCols) throw new InvalidOperationException("الجدول المحوري يتجاوز حدود الورقة.");
        if (Sheet(p.SourceSheet) == target && output.Intersects(p.Source)) throw new InvalidOperationException("موضع الجدول المحوري يتداخل مع بيانات المصدر.");
        if (p.LastOutput is { } old)
            foreach (var c in old.Cells().ToList())
            {
                SetRaw(target, c, null);
                if (target.Get(c) is { } cc) { cc.Style = null; if (cc.Note is null) target.Cells.Remove(c); }
            }
        var bold = new CellStyle { Bold = true, Fill = "#DDEBF7" };
        void W(int dr, int dc, string? text, bool header = false)
        {
            var cr = new CellRef(p.TargetRow + dr, p.TargetCol + dc);
            SetRaw(target, cr, text);
            if (header) this.SetStyle(target, cr, bold.Clone());
        }
        static string? Num(double? v) => v?.ToString("R", CultureInfo.InvariantCulture);
        var label = $"{PivotDef.ArabicNames[p.Aggregate]} {p.ValueField}";
        W(0, 0, hasCols ? $"{p.RowField} \\ {p.ColumnField}" : p.RowField, true);
        if (hasCols)
        {
            for (var j = 0; j < res.ColumnKeys.Count; j++) W(0, 1 + j, "'" + res.ColumnKeys[j], true);
            W(0, width - 1, "الإجمالي", true);
        }
        else W(0, 1, label, true);
        for (var i = 0; i < res.RowKeys.Count; i++)
        {
            W(1 + i, 0, "'" + res.RowKeys[i]);
            if (hasCols) { for (var j = 0; j < res.ColumnKeys.Count; j++) W(1 + i, 1 + j, Num(res.Values[i, j])); W(1 + i, width - 1, Num(res.RowTotals[i])); }
            else W(1 + i, 1, Num(res.RowTotals[i]));
        }
        W(height - 1, 0, "الإجمالي", true);
        if (hasCols) for (var j = 0; j < res.ColumnKeys.Count; j++) W(height - 1, 1 + j, Num(res.ColumnTotals[j]), true);
        W(height - 1, width - 1, Num(res.GrandTotal), true);
        p.LastOutput = output;
        RecalculateAll();
        return output;
    }

    /// <summary>Function names used in formulas that the engine does not implement (for compatibility reports).</summary>
    public IEnumerable<string> UnknownFunctions()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(FNode n)
        {
            switch (n)
            {
                case FCall c: if (!FormulaFunctions.Exists(c.Name)) names.Add(c.Name.ToUpperInvariant()); foreach (var a in c.Args) Walk(a); break;
                case FUnary u: Walk(u.Operand); break;
                case FBinary b: Walk(b.Left); Walk(b.Right); break;
            }
        }
        foreach (var s in _sheets) foreach (var c in s.Cells.Values) if (c.Ast is not null) Walk(c.Ast);
        return names;
    }

    // ================================================================ notes, visibility, sizes, freeze
    public void SetNote(Sheet s, CellRef r, string? note)
    {
        GuardFormatting(s);
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (s.Get(r) is { } c) { c.Note = note; if (note is null && c.Input is null && (c.Style is null || c.Style.IsEmpty)) s.Cells.Remove(r); }
        else if (note is not null) s.Cells[r] = new Cell { Note = note };
    }

    public void SetRowsHidden(Sheet s, int from, int to, bool hidden)
    {
        GuardFormatting(s);
        for (var r = from; r <= to; r++) { if (hidden) s.HiddenRows.Add(r); else s.HiddenRows.Remove(r); }
    }

    public void SetColumnsHidden(Sheet s, int from, int to, bool hidden)
    {
        GuardFormatting(s);
        for (var c = from; c <= to; c++) { if (hidden) s.HiddenCols.Add(c); else s.HiddenCols.Remove(c); }
    }

    public void Freeze(Sheet s, int rows, int cols)
    {
        s.FrozenRows = Math.Clamp(rows, 0, 1000);
        s.FrozenCols = Math.Clamp(cols, 0, 200);
    }

    /// <summary>Applies a style change to every cell of a range (creates styles where needed).</summary>
    public void StyleRange(Sheet s, CellRange range, Action<CellStyle> change)
    {
        GuardFormatting(s);
        if (range.Count > 2_000_000) throw new ArgumentException("النطاق كبير جداً.");
        foreach (var r in range.Cells())
        {
            var st = s.Get(r)?.Style?.Clone() ?? new CellStyle();
            change(st);
            if (s.Get(r) is { } c) c.Style = st.IsEmpty ? null : st;
            else if (!st.IsEmpty) s.Cells[r] = new Cell { Style = st };
        }
    }

    /// <summary>Outline/all borders on a range: "all" | "outline" | "none".</summary>
    public void SetBorders(Sheet s, CellRange range, string mode, string? color = null, int weight = 1)
    {
        GuardFormatting(s);
        if (range.Count > 2_000_000) throw new ArgumentException("النطاق كبير جداً.");
        foreach (var r in range.Cells())
        {
            if (s.Get(r) is null) { if (mode == "none") continue; s.Cells[r] = new Cell(); }
            var st = s.Get(r)!.Style?.Clone() ?? new CellStyle();
            string sides = mode switch
            {
                "all" => "TBSE",
                "outline" => (r.Row == range.Top ? "T" : "") + (r.Row == range.Bottom ? "B" : "") + (r.Col == range.Left ? "S" : "") + (r.Col == range.Right ? "E" : ""),
                _ => ""
            };
            if (mode == "outline") sides = string.Concat(((st.Border ?? "") + sides).Distinct());
            st.Border = sides.Length == 0 ? null : sides;
            st.BorderColor = sides.Length == 0 ? null : color;
            st.BorderWeight = sides.Length == 0 ? 0 : weight;
            var cell = s.Get(r)!;
            cell.Style = st.IsEmpty ? null : st;
            if (cell.Style is null && cell.Input is null && cell.Note is null) s.Cells.Remove(r);
        }
    }
}
