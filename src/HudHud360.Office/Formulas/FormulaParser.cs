using System.Globalization;
using System.Text;

namespace HudHud360.Office.Formulas;

/// <summary>Zero-based cell address. Row 0 = "1", Col 0 = "A".</summary>
public readonly record struct CellRef(int Row, int Col)
{
    public const int MaxRows = 1_048_576, MaxCols = 16_384;
    public override string ToString() => ColName(Col) + (Row + 1).ToString(CultureInfo.InvariantCulture);

    public static string ColName(int col)
    {
        var sb = new StringBuilder();
        for (var c = col + 1; c > 0; c = (c - 1) / 26) sb.Insert(0, (char)('A' + (c - 1) % 26));
        return sb.ToString();
    }

    public static bool TryParse(string text, out CellRef r)
    {
        r = default;
        var s = text.Replace("$", "").Trim().ToUpperInvariant();
        var i = 0; var col = 0;
        while (i < s.Length && s[i] is >= 'A' and <= 'Z') { col = col * 26 + (s[i] - 'A' + 1); i++; if (col > MaxCols) return false; }
        if (i == 0 || i == s.Length || !int.TryParse(s.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture, out var row) || row < 1 || row > MaxRows) return false;
        r = new CellRef(row - 1, col - 1);
        return true;
    }

    public static CellRef Parse(string text) => TryParse(text, out var r) ? r : throw new FormatException("Invalid cell reference: " + text);
}

/// <summary>Formula error values (displayed like spreadsheet errors).</summary>
public sealed record FormulaError(string Code)
{
    public static readonly FormulaError Div0 = new("#DIV/0!"), Value = new("#VALUE!"), Ref = new("#REF!"), Name = new("#NAME?"),
        NA = new("#N/A"), Num = new("#NUM!"), Cycle = new("#CYCLE!"), Parse = new("#ERROR!");
    public override string ToString() => Code;
}

public abstract record FNode;
public sealed record FNumber(double Value) : FNode;
public sealed record FText(string Value) : FNode;
public sealed record FBool(bool Value) : FNode;
public sealed record FErrorLit(FormulaError Error) : FNode;
public sealed record FRef(string? Sheet, CellRef Cell) : FNode;
public sealed record FRange(string? Sheet, CellRef From, CellRef To) : FNode
{
    public int Top => Math.Min(From.Row, To.Row); public int Bottom => Math.Max(From.Row, To.Row);
    public int Left => Math.Min(From.Col, To.Col); public int Right => Math.Max(From.Col, To.Col);
    public long Count => (long)(Bottom - Top + 1) * (Right - Left + 1);
}
public sealed record FUnary(char Op, FNode Operand) : FNode;
public sealed record FBinary(string Op, FNode Left, FNode Right) : FNode;
public sealed record FCall(string Name, IReadOnlyList<FNode> Args) : FNode;

public sealed class FormulaSyntaxException(string message) : Exception(message);

/// <summary>
/// Parser for spreadsheet formulas (text after '='). Grammar (lowest → highest precedence):
/// comparison (= &lt;&gt; &lt; &gt; &lt;= &gt;=) → concat (&amp;) → additive → multiplicative → power (^) → unary (- +) → percent (%) → primary.
/// Primary: number, "text", TRUE/FALSE, A1, $A$1, A1:B2, Sheet!A1, 'My Sheet'!A1:B2, NAME(args), (expr). Argument separators: ',' or ';' or '،'.
/// Nothing in a formula can execute code: only whitelisted functions are callable.
/// </summary>
public sealed class FormulaParser
{
    private readonly string _s;
    private int _i;
    private FormulaParser(string s) => _s = s;

    public static FNode Parse(string formula)
    {
        var p = new FormulaParser(formula.StartsWith('=') ? formula[1..] : formula);
        var n = p.Comparison();
        p.Ws();
        if (p._i < p._s.Length) throw new FormulaSyntaxException($"رمز غير متوقع «{p._s[p._i]}» في الموضع {p._i + 1}");
        return n;
    }

    private void Ws() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
    private bool Eat(string tok)
    {
        Ws();
        if (string.CompareOrdinal(_s, _i, tok, 0, tok.Length) != 0) return false;
        _i += tok.Length; return true;
    }

    private FNode Comparison()
    {
        var l = Concat();
        while (true)
        {
            string? op = Eat("<=") ? "<=" : Eat(">=") ? ">=" : Eat("<>") ? "<>" : Eat("=") ? "=" : Eat("<") ? "<" : Eat(">") ? ">" : null;
            if (op is null) return l;
            l = new FBinary(op, l, Concat());
        }
    }
    private FNode Concat() { var l = Additive(); while (Eat("&")) l = new FBinary("&", l, Additive()); return l; }
    private FNode Additive()
    {
        var l = Multiplicative();
        while (true) { if (Eat("+")) l = new FBinary("+", l, Multiplicative()); else if (Eat("-")) l = new FBinary("-", l, Multiplicative()); else return l; }
    }
    private FNode Multiplicative()
    {
        var l = Power();
        while (true) { if (Eat("*")) l = new FBinary("*", l, Power()); else if (Eat("/")) l = new FBinary("/", l, Power()); else return l; }
    }
    private FNode Power() { var l = Unary(); while (Eat("^")) l = new FBinary("^", l, Unary()); return l; }
    private FNode Unary()
    {
        if (Eat("-")) return new FUnary('-', Unary());
        if (Eat("+")) return Unary();
        var n = Primary();
        while (Eat("%")) n = new FBinary("/", n, new FNumber(100));
        return n;
    }

    private FNode Primary()
    {
        Ws();
        if (_i >= _s.Length) throw new FormulaSyntaxException("الصيغة غير مكتملة");
        var c = _s[_i];
        if (c == '(') { _i++; var e = Comparison(); if (!Eat(")")) throw new FormulaSyntaxException("قوس إغلاق مفقود"); return e; }
        if (c == '"')
        {
            var sb = new StringBuilder(); _i++;
            while (true)
            {
                if (_i >= _s.Length) throw new FormulaSyntaxException("نص غير مغلق");
                if (_s[_i] == '"') { if (_i + 1 < _s.Length && _s[_i + 1] == '"') { sb.Append('"'); _i += 2; continue; } _i++; break; }
                sb.Append(_s[_i++]);
            }
            return new FText(sb.ToString());
        }
        if (char.IsAsciiDigit(c) || (c == '.' && _i + 1 < _s.Length && char.IsAsciiDigit(_s[_i + 1])))
        {
            var start = _i;
            while (_i < _s.Length && (char.IsAsciiDigit(_s[_i]) || _s[_i] == '.')) _i++;
            if (_i < _s.Length && _s[_i] is 'e' or 'E' && _i + 1 < _s.Length && (char.IsAsciiDigit(_s[_i + 1]) || _s[_i + 1] is '+' or '-'))
            { _i += 2; while (_i < _s.Length && char.IsAsciiDigit(_s[_i])) _i++; }
            if (!double.TryParse(_s.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) throw new FormulaSyntaxException("رقم غير صالح");
            return new FNumber(d);
        }
        if (c == '#')
        {
            foreach (var err in new[] { FormulaError.Div0, FormulaError.Value, FormulaError.Ref, FormulaError.Name, FormulaError.NA, FormulaError.Num })
                if (Eat(err.Code)) return new FErrorLit(err);
            throw new FormulaSyntaxException("قيمة خطأ غير معروفة");
        }
        string? sheet = null;
        if (c == '\'')
        {
            var end = _s.IndexOf("'!", _i + 1, StringComparison.Ordinal);
            if (end < 0) throw new FormulaSyntaxException("اسم ورقة غير مغلق");
            sheet = _s[(_i + 1)..end]; _i = end + 2;
            return RefOrRange(sheet, Ident() ?? throw new FormulaSyntaxException("مرجع خلية متوقع بعد اسم الورقة"));
        }
        var id = Ident() ?? throw new FormulaSyntaxException($"رمز غير متوقع «{c}»");
        if (_i < _s.Length && _s[_i] == '!') { _i++; return RefOrRange(id, Ident() ?? throw new FormulaSyntaxException("مرجع خلية متوقع")); }
        Ws();
        if (_i < _s.Length && _s[_i] == '(')
        {
            _i++;
            var args = new List<FNode>();
            if (!Eat(")"))
            {
                do args.Add(Comparison()); while (Eat(",") || Eat(";") || Eat("،"));
                if (!Eat(")")) throw new FormulaSyntaxException($"قوس إغلاق مفقود في الدالة {id}");
            }
            return new FCall(id.ToUpperInvariant(), args);
        }
        if (id.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return new FBool(true);
        if (id.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return new FBool(false);
        return RefOrRange(null, id);
    }

    private FNode RefOrRange(string? sheet, string first)
    {
        if (!CellRef.TryParse(first, out var a)) return new FErrorLit(FormulaError.Name);
        if (_i < _s.Length && _s[_i] == ':')
        {
            _i++;
            var second = Ident() ?? throw new FormulaSyntaxException("نهاية النطاق مفقودة");
            if (!CellRef.TryParse(second, out var b)) throw new FormulaSyntaxException("نهاية النطاق غير صالحة");
            return new FRange(sheet, a, b);
        }
        return new FRef(sheet, a);
    }

    private string? Ident()
    {
        Ws();
        var start = _i;
        while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] is '_' or '$' or '.')) _i++;
        return _i > start ? _s[start.._i] : null;
    }
}
