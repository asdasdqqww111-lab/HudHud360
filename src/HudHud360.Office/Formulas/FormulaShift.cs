using System.Globalization;
using System.Text;

namespace HudHud360.Office.Formulas;

/// <summary>
/// Lexical rewriting of references inside formula text (string literals are never touched):
/// shifting relative references when copying/filling (absolute "$" parts stay), and renaming sheet prefixes.
/// </summary>
public static class FormulaShift
{
    /// <summary>Shifts relative references by (rows, cols). References pushed off the grid become #REF!.</summary>
    public static string Shift(string input, int rows, int cols) =>
        input.StartsWith('=') ? "=" + Rewrite(input[1..], null, rows, cols) : input;

    /// <summary>Renames the sheet prefix <paramref name="oldName"/> to <paramref name="newName"/> in a formula.</summary>
    public static string RenameSheet(string input, string oldName, string newName) =>
        input.StartsWith('=') ? "=" + Rewrite(input[1..], s => s is not null && s.Equals(oldName, StringComparison.OrdinalIgnoreCase) ? newName : s, 0, 0) : input;

    /// <summary>
    /// Adjusts references after inserting (delta &gt; 0) or deleting (delta &lt; 0) rows/columns at index <paramref name="at"/> (0-based)
    /// of the sheet selected by <paramref name="targetsSheet"/> (argument: the explicit sheet prefix, or null for "the formula's own sheet").
    /// Both relative and absolute parts move (like Excel). Ranges grow/shrink; references entirely inside a deleted block become #REF!.
    /// </summary>
    public static string AdjustStructure(string input, Func<string?, bool> targetsSheet, bool rows, int at, int delta)
    {
        if (!input.StartsWith('=') || delta == 0) return input;
        var segs = Tokenize(input[1..]);
        var sb = new StringBuilder("=", input.Length + 8);
        for (var i = 0; i < segs.Count; i++)
        {
            if (segs[i] is not RefSeg a) { sb.Append(((TextSeg)segs[i]).Text); continue; }
            var isRange = i + 2 < segs.Count && segs[i + 1] is TextSeg { Text: ":" } && segs[i + 2] is RefSeg { HadSheet: false };
            if (!targetsSheet(a.HadSheet ? a.Sheet : null))
            {
                AppendRef(sb, a, a.Word);
                if (isRange) { sb.Append(':').Append(((RefSeg)segs[i + 2]).Word); i += 2; }
                continue;
            }
            TryRef(a.Word, out var ac1, out var c1, out var ar1, out var r1);
            if (isRange)
            {
                var b = (RefSeg)segs[i + 2];
                TryRef(b.Word, out var ac2, out var c2, out var ar2, out var r2);
                int lo = rows ? Math.Min(r1, r2) - 1 : Math.Min(c1, c2) - 1, hi = rows ? Math.Max(r1, r2) - 1 : Math.Max(c1, c2) - 1;
                var adj = AdjustSpan(lo, hi, at, delta, rows ? CellRef.MaxRows : CellRef.MaxCols);
                i += 2;
                if (adj is null) { sb.Append("#REF!"); continue; }
                var (nlo, nhi) = adj.Value;
                // keep the original orientation of the two corners
                var firstIsLo = rows ? r1 <= r2 : c1 <= c2;
                int n1 = firstIsLo ? nlo : nhi, n2 = firstIsLo ? nhi : nlo;
                var w1 = rows ? Format(ac1, c1, ar1, n1 + 1) : Format(ac1, n1 + 1, ar1, r1);
                var w2 = rows ? Format(ac2, c2, ar2, n2 + 1) : Format(ac2, n2 + 1, ar2, r2);
                AppendRef(sb, a, w1);
                sb.Append(':').Append(w2);
                continue;
            }
            var idx = (rows ? r1 : c1) - 1;
            var single = AdjustSpan(idx, idx, at, delta, rows ? CellRef.MaxRows : CellRef.MaxCols);
            if (single is null) { sb.Append("#REF!"); continue; }
            AppendRef(sb, a, rows ? Format(ac1, c1, ar1, single.Value.Lo + 1) : Format(ac1, single.Value.Lo + 1, ar1, r1));
        }
        return sb.ToString();
    }

    /// <summary>Adjusts the inclusive span [lo, hi] for an insert/delete; null when the whole span is deleted or pushed off the grid.</summary>
    public static (int Lo, int Hi)? AdjustSpan(int lo, int hi, int at, int delta, int max)
    {
        if (delta > 0)
        {
            if (lo >= at) lo += delta;
            if (hi >= at) hi += delta;
            if (lo >= max) return null;
            return (lo, Math.Min(hi, max - 1));
        }
        var del = -delta; var end = at + del - 1;
        if (lo >= at && hi <= end) return null;
        var nlo = lo < at ? lo : lo > end ? lo - del : at;
        var nhi = hi < at ? hi : hi > end ? hi - del : at - 1;
        return nhi < nlo ? null : (nlo, nhi);
    }

    private static string Format(bool absCol, int col1, bool absRow, int row1) =>
        (absCol ? "$" : "") + CellRef.ColName(col1 - 1) + (absRow ? "$" : "") + row1.ToString(CultureInfo.InvariantCulture);

    private static void AppendRef(StringBuilder sb, RefSeg r, string word)
    {
        if (r.HadSheet) sb.Append(QuoteSheet(r.Sheet!)).Append('!');
        sb.Append(word);
    }

    private abstract record Seg;
    private sealed record TextSeg(string Text) : Seg;
    private sealed record RefSeg(string? Sheet, bool HadSheet, string Word) : Seg;

    /// <summary>Splits formula text into literal text and cell references (same lexical rules as <see cref="Rewrite"/>).</summary>
    private static List<Seg> Tokenize(string f)
    {
        var segs = new List<Seg>();
        var text = new StringBuilder();
        void Flush() { if (text.Length > 0) { segs.Add(new TextSeg(text.ToString())); text.Clear(); } }
        var i = 0;
        while (i < f.Length)
        {
            var c = f[i];
            if (c == '"')
            {
                var start = i++;
                while (i < f.Length) { if (f[i] == '"') { if (i + 1 < f.Length && f[i + 1] == '"') { i += 2; continue; } i++; break; } i++; }
                text.Append(f, start, i - start);
                continue;
            }
            string? sheet = null; var hadSheet = false; var tokenStart = i;
            if (c == '\'')
            {
                var name = new StringBuilder(); var j = i + 1;
                while (j < f.Length) { if (f[j] == '\'') { if (j + 1 < f.Length && f[j + 1] == '\'') { name.Append('\''); j += 2; continue; } break; } name.Append(f[j++]); }
                if (j + 1 < f.Length && f[j] == '\'' && f[j + 1] == '!') { sheet = name.ToString(); hadSheet = true; i = j + 2; }
                else { text.Append(c); i++; continue; }
            }
            else if ((char.IsLetter(c) || c is '_' or '$') && (i == 0 || !WordChar(f[i - 1])))
            {
                var j = i; while (j < f.Length && WordChar(f[j])) j++;
                if (j < f.Length && f[j] == '!') { sheet = f[i..j]; hadSheet = true; i = j + 1; }
            }
            else { text.Append(c); i++; continue; }

            var k = i; while (k < f.Length && WordChar(f[k])) k++;
            var word = f[i..k];
            var isRef = word.Length > 0 && (k == f.Length || f[k] != '(') && TryRef(word, out _, out _, out _, out _);
            if (!isRef) { text.Append(f, tokenStart, k - tokenStart); i = k; continue; }
            Flush();
            segs.Add(new RefSeg(sheet, hadSheet, word));
            i = k;
        }
        Flush();
        return segs;
    }

    /// <summary>
    /// Canonical Excel text: argument separators ";" and "،" become ",", and Excel storage prefixes (_xlfn., _xlws.) are removed.
    /// String literals are not touched. Accepts input with or without the leading "=".
    /// </summary>
    public static string Canonical(string formula)
    {
        var sb = new StringBuilder(formula.Length);
        var i = 0;
        while (i < formula.Length)
        {
            var c = formula[i];
            if (c == '"')
            {
                var start = i++;
                while (i < formula.Length) { if (formula[i] == '"') { if (i + 1 < formula.Length && formula[i + 1] == '"') { i += 2; continue; } i++; break; } i++; }
                sb.Append(formula, start, i - start);
                continue;
            }
            if (c is ';' or '،') { sb.Append(','); i++; continue; }
            if (c == '_' && (i == 0 || !WordChar(formula[i - 1])))
            {
                if (string.Compare(formula, i, "_xlfn.", 0, 6, StringComparison.OrdinalIgnoreCase) == 0) { i += 6; continue; }
                if (string.Compare(formula, i, "_xlws.", 0, 6, StringComparison.OrdinalIgnoreCase) == 0) { i += 6; continue; }
            }
            sb.Append(c); i++;
        }
        return sb.ToString();
    }

    public static string QuoteSheet(string name) =>
        name.All(ch => char.IsLetterOrDigit(ch) || ch == '_') && !char.IsDigit(name[0]) && !CellRef.TryParse(name + "1", out _) ? name : "'" + name.Replace("'", "''") + "'";

    private static bool WordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '$';

    private static string Rewrite(string f, Func<string?, string?>? sheetMap, int dr, int dc)
    {
        var sb = new StringBuilder(f.Length + 8);
        var i = 0;
        while (i < f.Length)
        {
            var c = f[i];
            if (c == '"')
            {   // string literal: copy verbatim
                var start = i++;
                while (i < f.Length) { if (f[i] == '"') { if (i + 1 < f.Length && f[i + 1] == '"') { i += 2; continue; } i++; break; } i++; }
                sb.Append(f, start, i - start);
                continue;
            }
            string? sheet = null; var hadSheet = false;
            var tokenStart = i;
            if (c == '\'')
            {
                var name = new StringBuilder(); var j = i + 1;
                while (j < f.Length) { if (f[j] == '\'') { if (j + 1 < f.Length && f[j + 1] == '\'') { name.Append('\''); j += 2; continue; } break; } name.Append(f[j++]); }
                if (j + 1 < f.Length && f[j] == '\'' && f[j + 1] == '!') { sheet = name.ToString(); hadSheet = true; i = j + 2; }
                else { sb.Append(c); i++; continue; }
            }
            else if ((char.IsLetter(c) || c is '_' or '$') && (i == 0 || !WordChar(f[i - 1])))
            {
                var j = i; while (j < f.Length && WordChar(f[j])) j++;
                if (j < f.Length && f[j] == '!') { sheet = f[i..j]; hadSheet = true; i = j + 1; }
            }
            else { sb.Append(c); i++; continue; }

            // the reference after an optional sheet prefix
            var k = i; while (k < f.Length && WordChar(f[k])) k++;
            var word = f[i..k];
            var isRef = word.Length > 0 && k <= f.Length && (k == f.Length || f[k] != '(') && TryRef(word, out _, out _, out _, out _);
            if (!isRef)
            {
                sb.Append(f, tokenStart, k - tokenStart);
                i = k;
                continue;
            }
            if (hadSheet)
            {
                var mapped = sheetMap?.Invoke(sheet) ?? sheet!;
                sb.Append(QuoteSheet(mapped)).Append('!');
            }
            sb.Append(ShiftRef(word, dr, dc));
            i = k;
        }
        return sb.ToString();
    }

    private static bool TryRef(string w, out bool absCol, out int col, out bool absRow, out int row)
    {
        absCol = absRow = false; col = row = 0;
        var i = 0;
        if (i < w.Length && w[i] == '$') { absCol = true; i++; }
        var cs = i;
        while (i < w.Length && char.IsAsciiLetter(w[i])) i++;
        if (i == cs || i - cs > 3) return false;
        var letters = w[cs..i].ToUpperInvariant();
        if (i < w.Length && w[i] == '$') { absRow = true; i++; }
        var rs = i;
        while (i < w.Length && char.IsAsciiDigit(w[i])) i++;
        if (i == rs || i != w.Length) return false;
        if (!int.TryParse(w.AsSpan(rs), NumberStyles.None, CultureInfo.InvariantCulture, out row) || row < 1 || row > CellRef.MaxRows) return false;
        foreach (var ch in letters) col = col * 26 + (ch - 'A' + 1);
        if (col > CellRef.MaxCols) return false;
        return true;
    }

    private static string ShiftRef(string w, int dr, int dc)
    {
        TryRef(w, out var absCol, out var col, out var absRow, out var row);
        if (!absCol) col += dc;
        if (!absRow) row += dr;
        if (col < 1 || row < 1 || col > CellRef.MaxCols || row > CellRef.MaxRows) return "#REF!";
        return (absCol ? "$" : "") + CellRef.ColName(col - 1) + (absRow ? "$" : "") + row.ToString(CultureInfo.InvariantCulture);
    }
}
