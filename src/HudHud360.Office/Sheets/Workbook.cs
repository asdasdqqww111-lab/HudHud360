using System.Globalization;
using HudHud360.Office.Formulas;

namespace HudHud360.Office.Sheets;

public sealed class CellStyle
{
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    /// <summary>.NET numeric/date format, e.g. "N2", "0%", "yyyy/MM/dd". Empty = general.</summary>
    public string? Format { get; set; }
    /// <summary>"start" | "center" | "end" (direction-aware).</summary>
    public string? Align { get; set; }
    public string? Fill { get; set; }
    public string? Color { get; set; }
    public bool Underline { get; set; }
    public bool Strike { get; set; }
    public double? FontSize { get; set; }
    public string? FontName { get; set; }
    /// <summary>"top" | "middle" | "bottom" (default bottom like spreadsheets).</summary>
    public string? VAlign { get; set; }
    public bool Wrap { get; set; }
    /// <summary>Border sides: any of "T" (top), "B" (bottom), "S" (start), "E" (end) – direction-aware like alignment.</summary>
    public string? Border { get; set; }
    public string? BorderColor { get; set; }
    /// <summary>1 = thin, 2 = medium, 3 = thick.</summary>
    public int BorderWeight { get; set; }
    /// <summary>Cells are locked by default; unlocked cells stay editable when the sheet is protected.</summary>
    public bool Unlocked { get; set; }

    public bool IsEmpty => !Bold && !Italic && Format is null && Align is null && Fill is null && Color is null && !Underline && !Strike
        && FontSize is null && FontName is null && VAlign is null && !Wrap && string.IsNullOrEmpty(Border) && BorderColor is null && BorderWeight == 0 && !Unlocked;

    public CellStyle Clone() => (CellStyle)MemberwiseClone();
}

public sealed class Cell
{
    /// <summary>What the user typed: "=SUM(A1:A3)", "12.5", "TRUE", "نص".</summary>
    public string? Input { get; internal set; }
    /// <summary>Computed value: double, string, bool, FormulaError or null.</summary>
    public object? Value { get; internal set; }
    public CellStyle? Style { get; set; }
    /// <summary>Cell comment/note (plain text).</summary>
    public string? Note { get; set; }
    internal FNode? Ast;
    public bool IsFormula => Ast is not null;
}

public sealed class Sheet
{
    internal Sheet(int id, string name) { Id = id; Name = name; }
    internal int Id { get; }
    public string Name { get; internal set; }
    public bool RightToLeft { get; set; } = true;
    public Dictionary<int, double> ColumnWidths { get; } = [];
    /// <summary>Row heights in points (default 20).</summary>
    public Dictionary<int, double> RowHeights { get; } = [];
    public HashSet<int> HiddenRows { get; } = [];
    public HashSet<int> HiddenCols { get; } = [];
    /// <summary>Rows hidden by the auto filter (recomputed by <see cref="Workbook.ApplyFilter"/>).</summary>
    public HashSet<int> FilteredRows { get; } = [];
    public int FrozenRows { get; set; }
    public int FrozenCols { get; set; }
    public bool ShowGridlines { get; set; } = true;
    public List<CellRange> Merges { get; } = [];
    public List<ConditionalRule> ConditionalRules { get; } = [];
    public List<ValidationRule> Validations { get; } = [];
    public SheetFilter? Filter { get; set; }
    public List<ChartDef> Charts { get; } = [];
    public PageSetup PageSetup { get; set; } = new();
    public SheetProtection Protection { get; set; } = new();
    internal readonly Dictionary<CellRef, Cell> Cells = [];
    public bool IsRowVisible(int row) => !HiddenRows.Contains(row) && !FilteredRows.Contains(row);
    public bool IsColVisible(int col) => !HiddenCols.Contains(col);
    /// <summary>The merged area containing the cell, if any.</summary>
    public CellRange? MergeAt(CellRef r) { foreach (var m in Merges) if (m.Contains(r)) return m; return null; }
    public IEnumerable<KeyValuePair<CellRef, Cell>> UsedCells => Cells;
    public int UsedRows => Cells.Count == 0 ? 0 : Cells.Keys.Max(k => k.Row) + 1;
    public int UsedCols => Cells.Count == 0 ? 0 : Cells.Keys.Max(k => k.Col) + 1;
    public Cell? Get(CellRef r) => Cells.GetValueOrDefault(r);
}

/// <summary>
/// Spreadsheet workbook with a standalone formula engine: Excel-style formulas, cross-sheet references, a dependency graph
/// with incremental recalculation (only dependents of an edited cell are recomputed, in topological order) and cycle detection.
/// </summary>
public sealed partial class Workbook
{
    public const long MaxRangeCells = 2_000_000;
    private readonly List<Sheet> _sheets = [];
    private int _nextSheetId = 1;
    private readonly Dictionary<CellKey, HashSet<CellKey>> _dependents = [];
    private readonly Dictionary<CellKey, List<CellKey>> _precedents = [];

    private readonly record struct CellKey(int SheetId, CellRef Cell);

    public IReadOnlyList<Sheet> Sheets => _sheets;
    /// <summary>Pivot tables (definitions; output is written as values into the target sheet).</summary>
    public List<PivotDef> Pivots { get; } = [];
    /// <summary>Incremented on every change of values (used to invalidate conditional-format caches).</summary>
    public int Version { get; private set; }
    /// <summary>Number of formula cells evaluated by the last edit/recalculation (for tests and diagnostics).</summary>
    public int LastRecalcCount { get; private set; }

    public Workbook(bool withDefaultSheet = true) { if (withDefaultSheet) AddSheet("ورقة1"); }

    public Sheet AddSheet(string? name = null)
    {
        name = string.IsNullOrWhiteSpace(name) ? $"ورقة{_sheets.Count + 1}" : name.Trim();
        if (Sheet(name) is not null) throw new ArgumentException($"توجد ورقة بالاسم «{name}».");
        if (name.IndexOfAny(['!', '\'', '[', ']', '*', '?', '/', '\\', ':']) >= 0) throw new ArgumentException("اسم الورقة يحتوي رموزاً غير مسموحة.");
        var s = new Sheet(_nextSheetId++, name);
        _sheets.Add(s);
        RecalculateAll(); // formulas that referenced a missing sheet (#REF!) may now resolve
        return s;
    }

    public void RemoveSheet(string name)
    {
        var s = Sheet(name) ?? throw new ArgumentException("الورقة غير موجودة.");
        if (_sheets.Count == 1) throw new ArgumentException("لا يمكن حذف الورقة الوحيدة.");
        _sheets.Remove(s);
        RecalculateAll();
    }

    /// <summary>Renames a sheet and rewrites every formula that refers to it (like spreadsheet apps do).</summary>
    public void RenameSheet(Sheet sheet, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0) throw new ArgumentException("اسم الورقة مطلوب.");
        if (newName.IndexOfAny(['!', '\'', '[', ']', '*', '?', '/', '\\', ':']) >= 0) throw new ArgumentException("اسم الورقة يحتوي رموزاً غير مسموحة.");
        if (Sheet(newName) is { } other && other != sheet) throw new ArgumentException($"توجد ورقة بالاسم «{newName}».");
        var old = sheet.Name;
        sheet.Name = newName;
        foreach (var p in Pivots)
        {
            if (p.SourceSheet.Equals(old, StringComparison.OrdinalIgnoreCase)) p.SourceSheet = newName;
            if (p.TargetSheet.Equals(old, StringComparison.OrdinalIgnoreCase)) p.TargetSheet = newName;
        }
        foreach (var s in _sheets)
            foreach (var (r, c) in s.Cells.ToList())
                if (c.IsFormula && c.Input is { } input)
                {
                    var rewritten = FormulaShift.RenameSheet(input, old, newName);
                    if (rewritten != input) SetRaw(s, r, rewritten);
                }
        RecalculateAll();
    }

    public Sheet? Sheet(string name) => _sheets.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    private Sheet SheetOrThrow(string name) => Sheet(name) ?? throw new ArgumentException($"الورقة «{name}» غير موجودة.");

    public object? GetValue(string sheet, string cell) => SheetOrThrow(sheet).Get(CellRef.Parse(cell))?.Value;
    public object? GetValue(Sheet sheet, CellRef cell) => sheet.Get(cell)?.Value;
    public string? GetInput(Sheet sheet, CellRef cell) => sheet.Get(cell)?.Input;

    public void Set(string sheet, string cell, string? input) => Set(SheetOrThrow(sheet), CellRef.Parse(cell), input);

    /// <summary>Sets a cell's input and recalculates the cell and everything that depends on it.</summary>
    public void Set(Sheet sheet, CellRef r, string? input)
    {
        GuardCell(sheet, r);
        if (ValidateInput(sheet, r, input) is { } error) throw new CellValidationException(error);
        SetRaw(sheet, r, input);
        Recalculate([new CellKey(sheet.Id, r)]);
    }

    /// <summary>Bulk load (import/open): set many cells, then call <see cref="RecalculateAll"/> once.</summary>
    public void SetNoRecalc(Sheet sheet, CellRef r, string? input)
    {
        GuardCell(sheet, r);
        SetRaw(sheet, r, input);
    }

    /// <summary>Internal write without protection/validation checks (loading files, structural moves, sheet renames).</summary>
    internal void SetRaw(Sheet sheet, CellRef r, string? input)
    {
        var key = new CellKey(sheet.Id, r);
        Unlink(key);
        if (string.IsNullOrEmpty(input))
        {
            if (sheet.Cells.TryGetValue(r, out var old)) { if ((old.Style is null || old.Style.IsEmpty) && old.Note is null) sheet.Cells.Remove(r); else { old.Input = null; old.Value = null; old.Ast = null; } }
            return;
        }
        if (!sheet.Cells.TryGetValue(r, out var cell)) sheet.Cells[r] = cell = new Cell();
        cell.Input = input;
        cell.Ast = null;
        if (input.Length > 1 && input[0] == '=')
        {
            try { cell.Ast = FormulaParser.Parse(input); }
            catch (FormulaSyntaxException) { cell.Ast = new FErrorLit(FormulaError.Parse); }
            Link(key, cell.Ast, sheet);
        }
        else cell.Value = Literal(input);
    }

    public static object? Literal(string input)
    {
        if (input.StartsWith('\'')) return input[1..]; // forced text
        if (double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        if (input.EndsWith('%') && double.TryParse(input[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return p / 100;
        if (input.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return true;
        if (input.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return false;
        return input;
    }

    // ---------------------------------------------------------------- dependency graph
    private void Link(CellKey key, FNode ast, Sheet ctx)
    {
        var precs = new List<CellKey>();
        void Walk(FNode n)
        {
            switch (n)
            {
                case FRef rf when Resolve(rf.Sheet, ctx) is { } s: precs.Add(new CellKey(s.Id, rf.Cell)); break;
                case FRange rg when Resolve(rg.Sheet, ctx) is { } s && rg.Count <= MaxRangeCells:
                    for (var row = rg.Top; row <= rg.Bottom; row++) for (var col = rg.Left; col <= rg.Right; col++) precs.Add(new CellKey(s.Id, new CellRef(row, col)));
                    break;
                case FUnary u: Walk(u.Operand); break;
                case FBinary b: Walk(b.Left); Walk(b.Right); break;
                case FCall c: foreach (var a in c.Args) Walk(a); break;
            }
        }
        Walk(ast);
        _precedents[key] = precs;
        foreach (var p in precs)
        {
            if (!_dependents.TryGetValue(p, out var set)) _dependents[p] = set = [];
            set.Add(key);
        }
    }

    private void Unlink(CellKey key)
    {
        if (!_precedents.Remove(key, out var precs)) return;
        foreach (var p in precs) if (_dependents.TryGetValue(p, out var set)) { set.Remove(key); if (set.Count == 0) _dependents.Remove(p); }
    }

    private Sheet? Resolve(string? name, Sheet ctx) => name is null ? ctx : Sheet(name);
    private Sheet? ById(int id) => _sheets.FirstOrDefault(s => s.Id == id);

    public void RecalculateAll()
    {
        // rebuild links (sheet names may have changed) then evaluate every formula
        _dependents.Clear(); _precedents.Clear();
        var all = new List<CellKey>();
        foreach (var s in _sheets)
            foreach (var (r, c) in s.Cells)
                if (c.Ast is not null) { var k = new CellKey(s.Id, r); Link(k, c.Ast, s); all.Add(k); }
        Recalculate(all);
    }

    private void Recalculate(IEnumerable<CellKey> changed)
    {
        Version++;
        // 1) affected = changed formula cells + all transitive dependents
        var affected = new HashSet<CellKey>();
        var queue = new Queue<CellKey>(changed);
        while (queue.Count > 0)
        {
            var k = queue.Dequeue();
            if (IsFormula(k) && !affected.Add(k)) continue;
            if (_dependents.TryGetValue(k, out var deps)) foreach (var d in deps) if (!affected.Contains(d)) queue.Enqueue(d);
        }
        // 2) topological order (Kahn) restricted to affected; leftovers are in a cycle
        var indeg = affected.ToDictionary(k => k, k => _precedents.TryGetValue(k, out var p) ? p.Count(affected.Contains) : 0);
        var ready = new Queue<CellKey>(indeg.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        var done = 0;
        while (ready.Count > 0)
        {
            var k = ready.Dequeue();
            Evaluate(k);
            done++;
            if (_dependents.TryGetValue(k, out var deps))
                foreach (var d in deps) if (indeg.ContainsKey(d) && --indeg[d] == 0) ready.Enqueue(d);
        }
        foreach (var kv in indeg.Where(kv => kv.Value > 0)) if (Cell(kv.Key) is { } c) c.Value = FormulaError.Cycle;
        LastRecalcCount = done + indeg.Count(kv => kv.Value > 0);
    }

    private Cell? Cell(CellKey k) => ById(k.SheetId)?.Cells.GetValueOrDefault(k.Cell);
    private bool IsFormula(CellKey k) => Cell(k)?.Ast is not null;

    private void Evaluate(CellKey k)
    {
        var sheet = ById(k.SheetId);
        if (sheet?.Cells.GetValueOrDefault(k.Cell) is not { Ast: { } ast } cell) return;
        var v = Eval(ast, sheet);
        cell.Value = (v is RangeValue rv ? (rv.Rows == 1 && rv.Cols == 1 ? rv.Cells[0, 0] : FormulaError.Value) : v) ?? 0d; // like Excel: =EmptyCell shows 0
    }

    // ---------------------------------------------------------------- evaluator
    private object? Eval(FNode n, Sheet ctx)
    {
        switch (n)
        {
            case FNumber x: return x.Value;
            case FText t: return t.Value;
            case FBool b: return b.Value;
            case FErrorLit e: return e.Error;
            case FRef rf: return Resolve(rf.Sheet, ctx) is { } rs ? rs.Get(rf.Cell)?.Value : FormulaError.Ref;
            case FRange rg:
            {
                if (Resolve(rg.Sheet, ctx) is not { } s) return FormulaError.Ref;
                if (rg.Count > MaxRangeCells) return FormulaError.Ref;
                var arr = new object?[rg.Bottom - rg.Top + 1, rg.Right - rg.Left + 1];
                if (s.Cells.Count < rg.Count)
                {   // sparse: walk used cells only
                    foreach (var (r, c) in s.Cells)
                        if (r.Row >= rg.Top && r.Row <= rg.Bottom && r.Col >= rg.Left && r.Col <= rg.Right) arr[r.Row - rg.Top, r.Col - rg.Left] = c.Value;
                }
                else for (var row = rg.Top; row <= rg.Bottom; row++) for (var col = rg.Left; col <= rg.Right; col++) arr[row - rg.Top, col - rg.Left] = s.Get(new CellRef(row, col))?.Value;
                return new RangeValue(arr);
            }
            case FUnary u:
            {
                var v = Scalar(Eval(u.Operand, ctx));
                if (v is FormulaError) return v;
                try { return -FormulaFunctions.Num(v); } catch (InvalidCastException) { return FormulaError.Value; }
            }
            case FBinary b:
            {
                var l = Scalar(Eval(b.Left, ctx)); var r = Scalar(Eval(b.Right, ctx));
                if (l is FormulaError) return l;
                if (r is FormulaError) return r;
                try
                {
                    switch (b.Op)
                    {
                        case "&": return FormulaFunctions.Text(l) + FormulaFunctions.Text(r);
                        case "=": return FormulaFunctions.Compare(l, r) == 0;
                        case "<>": return FormulaFunctions.Compare(l, r) != 0;
                        case "<": return FormulaFunctions.Compare(l, r) < 0;
                        case ">": return FormulaFunctions.Compare(l, r) > 0;
                        case "<=": return FormulaFunctions.Compare(l, r) <= 0;
                        case ">=": return FormulaFunctions.Compare(l, r) >= 0;
                    }
                    double x = FormulaFunctions.Num(l), y = FormulaFunctions.Num(r);
                    var res = b.Op switch { "+" => x + y, "-" => x - y, "*" => x * y, "/" => y == 0 ? double.NaN : x / y, "^" => Math.Pow(x, y), _ => double.NaN };
                    if (b.Op == "/" && y == 0) return FormulaError.Div0;
                    return double.IsNaN(res) || double.IsInfinity(res) ? FormulaError.Num : res;
                }
                catch (InvalidCastException) { return FormulaError.Value; }
            }
            case FCall c:
            {
                if (!FormulaFunctions.Exists(c.Name)) return FormulaError.Name;
                var args = new object?[c.Args.Count];
                for (var i = 0; i < args.Length; i++) args[i] = Eval(c.Args[i], ctx);
                return FormulaFunctions.Call(c.Name, args);
            }
            default: return FormulaError.Value;
        }
    }

    private static object? Scalar(object? v) => v is RangeValue r ? (r.Rows == 1 && r.Cols == 1 ? r.Cells[0, 0] : FormulaError.Value) : v;

    /// <summary>Display text for a value (numbers formatted with the cell style format or general).</summary>
    public static string Display(object? v, CellStyle? style = null, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.InvariantCulture;
        return v switch
        {
            null => "",
            double d when style?.Format is { Length: > 0 } f && (f.Contains('y') || f.Contains('d') && !f.StartsWith('N')) && d is > -657435 and < 2958466 => DateTime.FromOADate(d).ToString(f, culture),
            double d when style?.Format is { Length: > 0 } f => d.ToString(f, culture),
            double d => d.ToString("0.##########", culture),
            bool b => b ? "TRUE" : "FALSE",
            _ => v.ToString() ?? ""
        };
    }
}
