using System.Text.RegularExpressions;
using HudHud360.Domain.Data;

namespace HudHud360.Core.Common;

/// <summary>Rules for internal (physical) identifiers. All SQL identifiers MUST pass <see cref="IsValid"/> before use.</summary>
public static partial class Identifiers
{
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,62}$")]
    private static partial Regex IdentifierRegex();

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "rowid", "oid", "_rowid_", "sqlite_master", "sqlite_sequence", "select", "insert", "update", "delete", "drop", "table",
        "index", "from", "where", "group", "order", "by", "and", "or", "not", "null", "primary", "key", "references", "create", "alter"
    };

    public static bool IsValid(string? name) =>
        name is not null && IdentifierRegex().IsMatch(name) && !Reserved.Contains(name)
        && !name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("_hh", StringComparison.OrdinalIgnoreCase)
        && !SystemColumns.All.Contains(name, StringComparer.OrdinalIgnoreCase);

    public static void Ensure(string? name, string what)
    {
        if (!IsValid(name))
            throw new HudHudException(ErrorCategory.Validation,
                $"المعرف الداخلي لـ{what} «{name}» غير صالح. يجب أن يبدأ بحرف إنجليزي ويحتوي على حروف إنجليزية وأرقام و _ فقط، وألا يكون كلمة محجوزة.");
    }

    /// <summary>Quotes an identifier that has already been validated (or is a known system name).</summary>
    public static string Q(string name)
    {
        if (name.Contains('"') || name.Contains('\0')) throw new HudHudException(ErrorCategory.Security, "معرف غير آمن.");
        return "\"" + name + "\"";
    }

    private static readonly Dictionary<char, string> Translit = new()
    {
        ['ا'] = "a", ['أ'] = "a", ['إ'] = "e", ['آ'] = "a", ['ب'] = "b", ['ت'] = "t", ['ث'] = "th", ['ج'] = "j", ['ح'] = "h", ['خ'] = "kh",
        ['د'] = "d", ['ذ'] = "dh", ['ر'] = "r", ['ز'] = "z", ['س'] = "s", ['ش'] = "sh", ['ص'] = "s", ['ض'] = "d", ['ط'] = "t", ['ظ'] = "z",
        ['ع'] = "a", ['غ'] = "gh", ['ف'] = "f", ['ق'] = "q", ['ك'] = "k", ['ل'] = "l", ['م'] = "m", ['ن'] = "n", ['ه'] = "h", ['ة'] = "a",
        ['و'] = "w", ['ي'] = "y", ['ى'] = "a", ['ئ'] = "e", ['ؤ'] = "o", ['ء'] = "a", [' '] = "_", ['-'] = "_"
    };

    /// <summary>Suggests a valid unique identifier from an Arabic or English display name.</summary>
    public static string Suggest(string displayName, IEnumerable<string> existing, string fallbackPrefix = "item")
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in displayName.Trim())
        {
            if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_') sb.Append(ch);
            else if (Translit.TryGetValue(ch, out var t)) sb.Append(t);
        }
        var s = Regex.Replace(sb.ToString(), "_+", "_").Trim('_');
        if (s.Length == 0 || !char.IsLetter(s[0])) s = fallbackPrefix + (s.Length > 0 ? "_" + s : "");
        if (s.Length > 50) s = s[..50];
        if (s.Length > 0) s = char.ToUpperInvariant(s[0]) + s[1..];
        var set = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var candidate = s; var i = 2;
        while (!IsValid(candidate) || set.Contains(candidate)) candidate = $"{s}{i++}";
        return candidate;
    }
}
