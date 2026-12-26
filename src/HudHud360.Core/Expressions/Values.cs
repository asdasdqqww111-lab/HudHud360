using System.Collections;
using System.Globalization;

namespace HudHud360.Core.Expressions;

/// <summary>Type coercion helpers shared by the expression evaluator, conditions and validation.</summary>
public static class Values
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static bool IsEmpty(object? v) => v switch
    {
        null => true,
        DBNull => true,
        string s => string.IsNullOrWhiteSpace(s) || s == "[]",
        ICollection c => c.Count == 0,
        _ => false
    };

    public static bool TryNumber(object? v, out decimal d)
    {
        switch (v)
        {
            case null or DBNull: d = 0; return false;
            case decimal m: d = m; return true;
            case int i: d = i; return true;
            case long l: d = l; return true;
            case short s: d = s; return true;
            case byte b: d = b; return true;
            case double db when !double.IsNaN(db) && !double.IsInfinity(db) && Math.Abs(db) < 7.9e27: d = (decimal)db; return true;
            case float f when !float.IsNaN(f) && !float.IsInfinity(f): d = (decimal)f; return true;
            case bool bo: d = bo ? 1 : 0; return true;
            case string str:
                var t = NormalizeDigits(str.Trim()).Replace("٫", ".").Replace("،", "");
                return decimal.TryParse(t, NumberStyles.Number | NumberStyles.AllowExponent, Inv, out d);
            default: d = 0; return false;
        }
    }

    /// <summary>Converts Arabic-Indic digits to ASCII digits.</summary>
    public static string NormalizeDigits(string s)
    {
        if (s.All(c => c < 0x0660)) return s;
        var chars = s.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c is >= '\u0660' and <= '\u0669') chars[i] = (char)('0' + (c - '\u0660'));
            else if (c is >= '\u06F0' and <= '\u06F9') chars[i] = (char)('0' + (c - '\u06F0'));
        }
        return new string(chars);
    }

    public static decimal Number(object? v) => TryNumber(v, out var d) ? d : throw new FormatException($"القيمة «{v}» ليست رقماً.");

    public static bool TryDate(object? v, out DateTime dt)
    {
        switch (v)
        {
            case DateTime d: dt = d; return true;
            case DateTimeOffset o: dt = o.LocalDateTime; return true;
            case DateOnly d0: dt = d0.ToDateTime(TimeOnly.MinValue); return true;
            case string s when !string.IsNullOrWhiteSpace(s):
                var n = NormalizeDigits(s.Trim());
                string[] formats = ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm", "yyyy/MM/dd", "dd/MM/yyyy", "yyyy-MM-ddTHH:mm:ss.fffffffK", "o"];
                if (DateTime.TryParseExact(n, formats, Inv, DateTimeStyles.AllowWhiteSpaces, out dt)) return true;
                return DateTime.TryParse(n, Inv, DateTimeStyles.AllowWhiteSpaces, out dt);
            default: dt = default; return false;
        }
    }

    public static bool Truthy(object? v) => v switch
    {
        null or DBNull => false,
        bool b => b,
        string s => s.Length > 0 && !s.Equals("false", StringComparison.OrdinalIgnoreCase) && s != "0" && s != "لا",
        _ when TryNumber(v, out var d) => d != 0,
        _ => true
    };

    public static string Text(object? v) => v switch
    {
        null or DBNull => "",
        string s => s,
        bool b => b ? "true" : "false",
        DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", Inv) : d.ToString("yyyy-MM-dd HH:mm:ss", Inv),
        decimal m => m.ToString("0.############", Inv),
        double db => db.ToString("0.############", Inv),
        IFormattable f => f.ToString(null, Inv),
        _ => v.ToString() ?? ""
    };

    /// <summary>Compares two values with numeric, date and text semantics. Returns null when incomparable.</summary>
    public static int? Compare(object? a, object? b)
    {
        if (IsEmpty(a) && IsEmpty(b)) return 0;
        if (IsEmpty(a)) return -1;
        if (IsEmpty(b)) return 1;
        if (a is bool || b is bool) return Truthy(a).CompareTo(Truthy(b));
        if (TryNumber(a, out var x) && TryNumber(b, out var y) && !(a is string sa && LooksLikeDate(sa))) return x.CompareTo(y);
        if ((a is DateTime || b is DateTime || a is string s1 && LooksLikeDate(s1) || b is string s2 && LooksLikeDate(s2))
            && TryDate(a, out var da) && TryDate(b, out var dbt)) return da.CompareTo(dbt);
        return string.Compare(Text(a), Text(b), StringComparison.CurrentCultureIgnoreCase);
    }

    public static new bool Equals(object? a, object? b) => Compare(a, b) == 0;

    private static bool LooksLikeDate(string s) => s.Length >= 8 && s.Length <= 33 && (s[4] == '-' || s[4] == '/') && char.IsDigit(s[0]);
}
