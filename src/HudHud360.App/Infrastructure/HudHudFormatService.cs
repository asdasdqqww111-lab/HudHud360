using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// One number-formatting policy for the whole platform (Phase 3).
/// Rules enforced here (never mix scripts inside one control or screen):
///  * Versions, paths, GUIDs, dimensions, cell references and zoom percentages always render with western
///    digits (0-9) in the invariant culture, inside a left-to-right BiDi-isolated run — they are machine
///    identifiers, not localized prose, and a western digit run keeps them unambiguous in both directions.
///  * User-facing counts respect ONE user choice (<see cref="UseArabicIndicDigits"/>): either western digits
///    everywhere or Arabic-Indic digits (٠١٢٣٤٥٦٧٨٩) everywhere — never both on the same screen, and never a
///    mid-dot separator next to Arabic-Indic digits (use <see cref="JoinCounts"/> instead).
/// The service is intentionally culture-explicit: callers pass the already-resolved display culture rather than
/// relying on the thread culture, which made mixed-script screens appear nondeterministically.
/// </summary>
public static class HudHudFormatService
{
    /// <summary>User setting: render display counts with Arabic-Indic digits (٠-٩) instead of western digits.</summary>
    public static bool UseArabicIndicDigits { get; set; }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A version string: western digits only, invariant culture ("1.5.0").</summary>
    public static string Version(Version? version) => version?.ToString(3) ?? "";

    /// <summary>A zoom/percentage value for machine-style readouts (sliders, editors): western digits, invariant.</summary>
    public static string Percent(double value) => value.ToString("0.#%", Inv);

    /// <summary>A zoom factor readout such as "100%": western digits, invariant.</summary>
    public static string Zoom(double factor) => $"{Math.Round(factor * 100):0}%";

    /// <summary>A dimension ("640 × 520", "1920×1080"): western digits, invariant, times sign between runs.</summary>
    public static string Dimension(double width, double height) => $"{width:0}×{height:0}";

    /// <summary>A spreadsheet-style cell reference ("B12"): latin letters + western digits, invariant.</summary>
    public static string CellRef(int column, int row) => $"{ColumnName(column)}{Math.Max(row, 1):0}";

    /// <summary>Excel-style column name (1 -> A, 27 -> AA).</summary>
    public static string ColumnName(int column)
    {
        var name = "";
        var n = Math.Max(column, 1);
        while (n > 0)
        {
            n--;
            name = (char)('A' + n % 26) + name;
            n /= 26;
        }
        return name;
    }

    /// <summary>A GUID or other machine identifier: verbatim, trimmed, western digits as stored.</summary>
    public static string Id(Guid id) => id.ToString("D");

    /// <summary>A file-system path for display: verbatim (callers isolate direction via <see cref="Isolate"/>).</summary>
    public static string Path(string path) => path.Trim();

    /// <summary>
    /// A localized display count ("١٢٣٤" or "1,234") honouring the single user setting.
    /// </summary>
    public static string Count(long value)
    {
        var text = Math.Abs(value).ToString("#,##0", Inv);
        if (UseArabicIndicDigits) text = ToArabicIndicDigits(text);
        return value < 0 ? "-" + text : text;
    }

    /// <summary>A display number with decimals in the user's digit policy.</summary>
    public static string Number(double value, string format = "N0")
    {
        var text = value.ToString(format, Inv);
        return UseArabicIndicDigits ? ToArabicIndicDigits(text) : text;
    }

    /// <summary>
    /// Joins count fragments with " | " (never "·"): a mid-dot beside Arabic-Indic digits reads as a decimal
    /// point ambiguity, so the separator is always the pipe.
    /// </summary>
    public static string JoinCounts(params string[] parts) => string.Join(" | ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    /// <summary>Converts western digits in a string to Arabic-Indic digits (٠١٢٣٤٥٦٧٨٩); separators become ٫/٬.</summary>
    public static string ToArabicIndicDigits(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                >= '0' and <= '9' => (char)(0x0660 + chars[i] - '0'),
                '.' => '٫',
                ',' => '٬',
                _ => chars[i]
            };
        }
        return new string(chars);
    }

    /// <summary>
    /// True when the first strong character of <paramref name="text"/> is Latin (LTR content: formulas, paths,
    /// identifiers) rather than Arabic/Hebrew (RTL prose). Used to pick the editing direction of formula bars.
    /// </summary>
    public static bool StartsLeftToRight(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch)) continue;
            if (ch is >= '؀' and <= 'ۿ' || ch is >= '֐' and <= '׿') return false; // Arabic / Hebrew strong letter
            if (char.IsLetter(ch)) return true;
            if (ch is >= '0' and <= '9') return true;
        }
        return true;
    }

    /// <summary>
    /// Wraps a machine identifier (path/GUID/formula/DB name) in Unicode isolates so an RTL paragraph cannot
    /// reorder its digits: U+2066 FIRST-STRONG ISOLATE … U+2069 POP DIRECTIONAL ISOLATE.
    /// </summary>
    public static string Isolate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return "⁦" + text.Trim() + "⁩";
    }

    /// <summary>Applies BiDi isolation to a TextBlock so digits inside an Arabic label stay in visual order.</summary>
    public static void Isolate(TextBlock block) => block.FlowDirection = FlowDirection.LeftToRight;

    /// <summary>Prepares an editor (formula bar, path box) for content whose first strong character is Latin.</summary>
    public static void ApplyEditorDirection(TextBox box, string? text)
        => box.FlowDirection = StartsLeftToRight(text) ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
}
