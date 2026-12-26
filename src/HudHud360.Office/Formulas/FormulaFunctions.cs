using System.Globalization;

namespace HudHud360.Office.Formulas;

/// <summary>A range argument: rectangular values (row-major), blanks are null.</summary>
public sealed record RangeValue(object?[,] Cells)
{
    public int Rows => Cells.GetLength(0);
    public int Cols => Cells.GetLength(1);
    public IEnumerable<object?> All() { foreach (var v in Cells) yield return v; }
}

/// <summary>Whitelisted spreadsheet function library (pure functions only).</summary>
public static class FormulaFunctions
{
    public delegate object? Fn(object?[] args);
    private static readonly Dictionary<string, (int Min, int Max, Fn Impl)> Table = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyCollection<string> Names => Table.Keys;
    public static bool Exists(string name) => Table.ContainsKey(name);

    public static object? Call(string name, object?[] args)
    {
        if (!Table.TryGetValue(name, out var f)) return FormulaError.Name;
        if (args.Length < f.Min || args.Length > f.Max) return FormulaError.Value;
        // IF/IFERROR/ISERROR handle errors themselves; every other function propagates the first error argument
        if (name is not ("IFERROR" or "ISERROR" or "IFNA" or "ISNA" or "IF"))
            foreach (var a in args) if (a is FormulaError e) return e;
        try { return f.Impl(args); }
        catch (InvalidCastException) { return FormulaError.Value; }
        catch (FormatException) { return FormulaError.Value; }
        catch (OverflowException) { return FormulaError.Num; }
        catch (ArgumentException) { return FormulaError.Value; }
    }

    // ---------------------------------------------------------------- coercion
    public static IEnumerable<object?> Flat(object?[] args)
    {
        foreach (var a in args) { if (a is RangeValue r) foreach (var v in r.All()) yield return v; else yield return a; }
    }
    /// <summary>Numbers for aggregate functions: range cells count only when numeric; direct args are coerced.</summary>
    private static IEnumerable<double> Nums(object?[] args)
    {
        foreach (var a in args)
        {
            if (a is RangeValue r) { foreach (var v in r.All()) { if (v is FormulaError e) throw new ErrorSignal(e); if (v is double d) yield return d; } }
            else if (a is not null) yield return Num(a);
        }
    }
    public static double Num(object? v) => v switch
    {
        null => 0, double d => d, bool b => b ? 1 : 0,
        string s when s.Length == 0 => 0,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        RangeValue { Rows: 1, Cols: 1 } r => Num(r.Cells[0, 0]),
        _ => throw new InvalidCastException()
    };
    public static string Text(object? v) => v switch
    {
        null => "", double d => d.ToString("0.###############", CultureInfo.InvariantCulture), bool b => b ? "TRUE" : "FALSE",
        RangeValue { Rows: 1, Cols: 1 } r => Text(r.Cells[0, 0]), RangeValue => throw new InvalidCastException(), _ => v.ToString() ?? ""
    };
    public static bool Bool(object? v) => v switch
    {
        null => false, bool b => b, double d => d != 0,
        string s when bool.TryParse(s, out var b) => b, _ => throw new InvalidCastException()
    };

    internal sealed class ErrorSignal(FormulaError e) : Exception(e.Code) { public FormulaError Error { get; } = e; }

    private static Fn Agg(Func<IEnumerable<double>, object?> f) => a => { try { return f(Nums(a)); } catch (ErrorSignal e) { return e.Error; } };

    // ---------------------------------------------------------------- criteria (COUNTIF/SUMIF): ">5", "<>x", "=a", "a*"
    private static Func<object?, bool> Criteria(object? c)
    {
        if (c is double d) return v => v is double x && x == d;
        var s = Text(c);
        string op = s.StartsWith("<=") || s.StartsWith(">=") || s.StartsWith("<>") ? s[..2] : s.StartsWith('<') || s.StartsWith('>') || s.StartsWith('=') ? s[..1] : "=";
        var rhs = s[(op == "=" && !s.StartsWith('=') ? 0 : op.Length)..];
        var isNum = double.TryParse(rhs, NumberStyles.Float, CultureInfo.InvariantCulture, out var n);
        return v =>
        {
            if (isNum && v is double x) return op switch { "=" => x == n, "<>" => x != n, "<" => x < n, ">" => x > n, "<=" => x <= n, ">=" => x >= n, _ => false };
            var t = Text(v);
            var eq = rhs.Contains('*') || rhs.Contains('?')
                ? global::System.Text.RegularExpressions.Regex.IsMatch(t, "^" + global::System.Text.RegularExpressions.Regex.Escape(rhs).Replace("\\*", ".*").Replace("\\?", ".") + "$", global::System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100))
                : string.Equals(t, rhs, StringComparison.OrdinalIgnoreCase);
            return op switch { "=" => eq, "<>" => !eq, _ => false };
        };
    }

    private static object? IfAgg(object?[] a, bool average)
    {
        if (a[0] is not RangeValue crit) return FormulaError.Value;
        var target = a.Length > 2 ? a[2] as RangeValue ?? crit : crit;
        var pred = Criteria(a[1]);
        double sum = 0; var n = 0;
        for (var r = 0; r < crit.Rows; r++)
            for (var c = 0; c < crit.Cols; c++)
                if (pred(crit.Cells[r, c]) && r < target.Rows && c < target.Cols && target.Cells[r, c] is double v) { sum += v; n++; }
        return average ? (n == 0 ? FormulaError.Div0 : sum / n) : sum;
    }

    /// <summary>
    /// Multi-criteria aggregation (SUMIFS/COUNTIFS/MINIFS/MAXIFS/AVERAGEIFS). <paramref name="target"/> is null for COUNTIFS.
    /// Criteria pairs start at <paramref name="first"/>. All ranges must have the same shape (#VALUE! otherwise).
    /// </summary>
    private static object? MultiIf(object?[] a, RangeValue? target, int first, string mode)
    {
        if ((a.Length - first) % 2 != 0 || a.Length - first < 2) return FormulaError.Value;
        var pairs = new List<(RangeValue Range, Func<object?, bool> Pred)>();
        for (var i = first; i < a.Length; i += 2)
        {
            if (a[i] is not RangeValue r) return FormulaError.Value;
            pairs.Add((r, Criteria(a[i + 1])));
        }
        var rows = pairs[0].Range.Rows; var cols = pairs[0].Range.Cols;
        if (pairs.Any(p => p.Range.Rows != rows || p.Range.Cols != cols)) return FormulaError.Value;
        if (target is not null && (target.Rows != rows || target.Cols != cols)) return FormulaError.Value;
        double sum = 0, min = double.MaxValue, max = double.MinValue; var n = 0;
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                var ok = true;
                foreach (var p in pairs) if (!p.Pred(p.Range.Cells[r, c])) { ok = false; break; }
                if (!ok) continue;
                if (target is null) { n++; continue; }
                if (target.Cells[r, c] is FormulaError e && mode != "count") return e;
                if (target.Cells[r, c] is double v) { sum += v; n++; if (v < min) min = v; if (v > max) max = v; }
            }
        return mode switch
        {
            "count" => (double)n,
            "sum" => sum,
            "avg" => n == 0 ? FormulaError.Div0 : sum / n,
            "min" => n == 0 ? 0d : min,
            "max" => n == 0 ? 0d : max,
            _ => FormulaError.Value
        };
    }

    /// <summary>LOOKUP (vector and array forms): approximate match, largest value ≤ lookup value in an ascending vector.</summary>
    private static object? LookupFn(object?[] a)
    {
        if (a[1] is not RangeValue src) return FormulaError.NA;
        List<object?> keys; List<object?> results;
        if (a.Length > 2)
        {
            if (a[2] is not RangeValue res || (res.Rows != 1 && res.Cols != 1)) return FormulaError.NA;
            if (src.Rows != 1 && src.Cols != 1) return FormulaError.NA;
            keys = src.All().ToList(); results = res.All().ToList();
        }
        else if (src.Rows == 1 || src.Cols == 1) { keys = src.All().ToList(); results = keys; }
        else if (src.Cols > src.Rows)
        {
            keys = Enumerable.Range(0, src.Cols).Select(c => src.Cells[0, c]).ToList();
            results = Enumerable.Range(0, src.Cols).Select(c => src.Cells[src.Rows - 1, c]).ToList();
        }
        else
        {
            keys = Enumerable.Range(0, src.Rows).Select(r => src.Cells[r, 0]).ToList();
            results = Enumerable.Range(0, src.Rows).Select(r => src.Cells[r, src.Cols - 1]).ToList();
        }
        var want = a[0];
        var best = -1;
        for (var i = 0; i < keys.Count; i++)
        {
            var k = keys[i];
            if (k is null || k is FormulaError) continue;
            var sameKind = (k is double) == (want is double) && (k is bool) == (want is bool);
            if (!sameKind) continue;
            if (Compare(k, want) <= 0) best = i; else break;
        }
        if (best < 0) return FormulaError.NA;
        return best < results.Count ? results[best] ?? 0d : FormulaError.NA;
    }

    private static object? Lookup(object?[] a, bool vertical)
    {
        if (a[1] is not RangeValue t) return FormulaError.Value;
        var idx = (int)Num(a[2]) - 1;
        var exact = a.Length < 4 || !Bool(a[3]);
        var len = vertical ? t.Rows : t.Cols;
        if (idx < 0 || idx >= (vertical ? t.Cols : t.Rows)) return FormulaError.Ref;
        int found = -1;
        for (var i = 0; i < len; i++)
        {
            var key = vertical ? t.Cells[i, 0] : t.Cells[0, i];
            if (Compare(key, a[0]) == 0) { found = i; break; }
            if (!exact && Compare(key, a[0]) < 0) found = i;
        }
        if (found < 0) return FormulaError.NA;
        return vertical ? t.Cells[found, idx] : t.Cells[idx, found];
    }

    public static int Compare(object? x, object? y)
    {
        if (x is double a && y is double b) return a.CompareTo(b);
        if (x is null && y is null) return 0;
        if (x is bool p && y is bool q) return p.CompareTo(q);
        if (x is double || y is double) { if (x is null) return Num(0).CompareTo(Num(y)); if (y is null) return Num(x).CompareTo(0d); return x is double ? -1 : 1; }
        return string.Compare(Text(x), Text(y), StringComparison.OrdinalIgnoreCase);
    }

    private static double Serial(DateTime d) => d.ToOADate();
    private static DateTime Date(object? v) => DateTime.FromOADate(Num(v));
    private static double Round(double v, double digits, MidpointRounding mode)
    {
        var f = Math.Pow(10, digits);
        return mode switch
        {
            MidpointRounding.ToPositiveInfinity => Math.Sign(v) * Math.Ceiling(Math.Abs(v) * f) / f,
            MidpointRounding.ToZero => Math.Sign(v) * Math.Floor(Math.Abs(v) * f) / f,
            _ => Math.Round(v * f, MidpointRounding.AwayFromZero) / f
        };
    }

    static FormulaFunctions()
    {
        void Add(string n, int min, int max, Fn f) => Table[n] = (min, max, f);
        // math & aggregates
        Add("SUM", 1, 255, Agg(n => n.Sum()));
        Add("AVERAGE", 1, 255, Agg(n => { var l = n.ToList(); return l.Count == 0 ? FormulaError.Div0 : l.Average(); }));
        Add("MIN", 1, 255, Agg(n => { var l = n.ToList(); return l.Count == 0 ? 0d : l.Min(); }));
        Add("MAX", 1, 255, Agg(n => { var l = n.ToList(); return l.Count == 0 ? 0d : l.Max(); }));
        Add("PRODUCT", 1, 255, Agg(n => n.Aggregate(1d, (x, y) => x * y)));
        Add("MEDIAN", 1, 255, Agg(n => { var l = n.OrderBy(x => x).ToList(); return l.Count == 0 ? FormulaError.Num : l.Count % 2 == 1 ? l[l.Count / 2] : (l[l.Count / 2 - 1] + l[l.Count / 2]) / 2; }));
        Add("COUNT", 1, 255, a => (double)Flat(a).Count(v => v is double));
        Add("COUNTA", 1, 255, a => (double)Flat(a).Count(v => v is not null && !(v is string s && s.Length == 0)));
        Add("COUNTBLANK", 1, 1, a => (double)Flat(a).Count(v => v is null || v is string { Length: 0 }));
        Add("COUNTIF", 2, 2, a => a[0] is RangeValue r ? (double)r.All().Count(Criteria(a[1])) : FormulaError.Value);
        Add("SUMIF", 2, 3, a => IfAgg(a, false));
        Add("AVERAGEIF", 2, 3, a => IfAgg(a, true));
        Add("SUMIFS", 3, 255, a => a[0] is RangeValue t ? MultiIf(a, t, 1, "sum") : FormulaError.Value);
        Add("AVERAGEIFS", 3, 255, a => a[0] is RangeValue t ? MultiIf(a, t, 1, "avg") : FormulaError.Value);
        Add("MINIFS", 3, 255, a => a[0] is RangeValue t ? MultiIf(a, t, 1, "min") : FormulaError.Value);
        Add("MAXIFS", 3, 255, a => a[0] is RangeValue t ? MultiIf(a, t, 1, "max") : FormulaError.Value);
        Add("COUNTIFS", 2, 254, a => MultiIf(a, null, 0, "count"));
        Add("SUMPRODUCT", 1, 30, a =>
        {
            if (a.Any(x => x is not RangeValue)) return FormulaError.Value;
            var rs = a.Cast<RangeValue>().ToList();
            if (rs.Any(r => r.Rows != rs[0].Rows || r.Cols != rs[0].Cols)) return FormulaError.Value;
            double s = 0;
            for (var i = 0; i < rs[0].Rows; i++) for (var j = 0; j < rs[0].Cols; j++) s += rs.Aggregate(1d, (p, r) => p * (r.Cells[i, j] is double d ? d : 0));
            return s;
        });
        Add("ABS", 1, 1, a => Math.Abs(Num(a[0])));
        Add("INT", 1, 1, a => Math.Floor(Num(a[0])));
        Add("ROUND", 1, 2, a => Round(Num(a[0]), a.Length > 1 ? Num(a[1]) : 0, MidpointRounding.AwayFromZero));
        Add("ROUNDUP", 1, 2, a => Round(Num(a[0]), a.Length > 1 ? Num(a[1]) : 0, MidpointRounding.ToPositiveInfinity));
        Add("ROUNDDOWN", 1, 2, a => Round(Num(a[0]), a.Length > 1 ? Num(a[1]) : 0, MidpointRounding.ToZero));
        Add("MOD", 2, 2, a => { var d = Num(a[1]); if (d == 0) return FormulaError.Div0; var n = Num(a[0]); return n - d * Math.Floor(n / d); });
        Add("POWER", 2, 2, a => Math.Pow(Num(a[0]), Num(a[1])));
        Add("SQRT", 1, 1, a => { var n = Num(a[0]); return n < 0 ? FormulaError.Num : Math.Sqrt(n); });
        Add("PI", 0, 0, _ => Math.PI);
        // logic
        Add("IF", 2, 3, a => a[0] is FormulaError e ? e : Bool(a[0]) ? a[1] : a.Length > 2 ? a[2] : false);
        Add("IFERROR", 2, 2, a => a[0] is FormulaError ? a[1] : a[0]);
        Add("IFNA", 2, 2, a => a[0] is FormulaError { Code: "#N/A" } ? a[1] : a[0]);
        Add("ISERROR", 1, 1, a => a[0] is FormulaError);
        Add("ISNA", 1, 1, a => a[0] is FormulaError { Code: "#N/A" });
        Add("AND", 1, 255, a => Flat(a).Where(v => v is not null).All(Bool));
        Add("OR", 1, 255, a => Flat(a).Where(v => v is not null).Any(Bool));
        Add("NOT", 1, 1, a => !Bool(a[0]));
        Add("ISBLANK", 1, 1, a => a[0] is null);
        Add("ISNUMBER", 1, 1, a => a[0] is double);
        Add("ISTEXT", 1, 1, a => a[0] is string);
        // text
        Add("LEN", 1, 1, a => (double)Text(a[0]).Length);
        Add("LEFT", 1, 2, a => { var s = Text(a[0]); var n = a.Length > 1 ? (int)Num(a[1]) : 1; return n < 0 ? FormulaError.Value : s[..Math.Min(n, s.Length)]; });
        Add("RIGHT", 1, 2, a => { var s = Text(a[0]); var n = a.Length > 1 ? (int)Num(a[1]) : 1; return n < 0 ? FormulaError.Value : s[^Math.Min(n, s.Length)..]; });
        Add("MID", 3, 3, a => { var s = Text(a[0]); var st = (int)Num(a[1]) - 1; var n = (int)Num(a[2]); if (st < 0 || n < 0) return FormulaError.Value; return st >= s.Length ? "" : s.Substring(st, Math.Min(n, s.Length - st)); });
        Add("UPPER", 1, 1, a => Text(a[0]).ToUpperInvariant());
        Add("LOWER", 1, 1, a => Text(a[0]).ToLowerInvariant());
        Add("TRIM", 1, 1, a => string.Join(' ', Text(a[0]).Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        Add("CONCAT", 1, 255, a => string.Concat(Flat(a).Select(Text)));
        Add("CONCATENATE", 1, 255, a => string.Concat(Flat(a).Select(Text)));
        Add("TEXTJOIN", 3, 255, a => string.Join(Text(a[0]), Flat(a[2..]).Where(v => !Bool(a[1]) || !string.IsNullOrEmpty(Text(v))).Select(Text)));
        Add("SUBSTITUTE", 3, 3, a => { var old = Text(a[1]); return old.Length == 0 ? Text(a[0]) : Text(a[0]).Replace(old, Text(a[2]), StringComparison.Ordinal); });
        Add("FIND", 2, 3, a => { var i = Text(a[1]).IndexOf(Text(a[0]), a.Length > 2 ? (int)Num(a[2]) - 1 : 0, StringComparison.Ordinal); return i < 0 ? FormulaError.Value : i + 1d; });
        Add("TEXT", 2, 2, a => a[0] is double d ? d.ToString(Text(a[1]).Replace("yyyy", "yyyy"), CultureInfo.InvariantCulture) : Text(a[0]));
        Add("VALUE", 1, 1, a => double.TryParse(Text(a[0]), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : FormulaError.Value);
        // lookup
        Add("VLOOKUP", 3, 4, a => Lookup(a, true));
        Add("HLOOKUP", 3, 4, a => Lookup(a, false));
        Add("LOOKUP", 2, 3, LookupFn);
        Add("INDEX", 2, 3, a =>
        {
            if (a[0] is not RangeValue r) return FormulaError.Value;
            var row = (int)Num(a[1]) - 1; var col = a.Length > 2 ? (int)Num(a[2]) - 1 : 0;
            if (r.Rows == 1 && a.Length == 2) (row, col) = (0, row);
            return row < 0 || col < 0 || row >= r.Rows || col >= r.Cols ? FormulaError.Ref : r.Cells[row, col];
        });
        Add("MATCH", 2, 3, a =>
        {
            if (a[1] is not RangeValue r || (r.Rows != 1 && r.Cols != 1)) return FormulaError.NA;
            var items = r.All().ToList();
            var type = a.Length > 2 ? (int)Num(a[2]) : 1;
            if (type == 0) { var i = items.FindIndex(v => Compare(v, a[0]) == 0); return i < 0 ? FormulaError.NA : i + 1d; }
            var best = -1;
            for (var i = 0; i < items.Count; i++) if (type > 0 ? Compare(items[i], a[0]) <= 0 : Compare(items[i], a[0]) >= 0) best = i;
            return best < 0 ? FormulaError.NA : best + 1d;
        });
        // dates (serial numbers like spreadsheets: days since 1899-12-30)
        Add("TODAY", 0, 0, _ => Serial(DateTime.Today));
        Add("NOW", 0, 0, _ => Serial(DateTime.Now));
        Add("DATE", 3, 3, a => Serial(new DateTime((int)Num(a[0]), 1, 1).AddMonths((int)Num(a[1]) - 1).AddDays(Num(a[2]) - 1)));
        Add("YEAR", 1, 1, a => (double)Date(a[0]).Year);
        Add("MONTH", 1, 1, a => (double)Date(a[0]).Month);
        Add("DAY", 1, 1, a => (double)Date(a[0]).Day);
        Add("WEEKDAY", 1, 1, a => (double)Date(a[0]).DayOfWeek + 1);
        Add("DAYS", 2, 2, a => Math.Floor(Num(a[0])) - Math.Floor(Num(a[1])));
        Add("EDATE", 2, 2, a => Serial(Date(a[0]).AddMonths((int)Num(a[1]))));
    }
}
