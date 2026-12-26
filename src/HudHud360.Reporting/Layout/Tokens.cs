using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HudHud360.Core.Expressions;
using HudHud360.Core.Validation;
using HudHud360.Domain.Data;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;

namespace HudHud360.Reporting.Layout;

/// <summary>
/// Values known for one generation run. Created date (of the design), print date (generation) and data date
/// (moment the data was read) are distinct on purpose.
/// </summary>
public sealed class RunContext
{
    public DateTime PrintedAt { get; init; } = DateTime.Now;
    public DateTime? DataAt { get; set; }
    public DateTime? DesignCreatedAt { get; init; }
    public DateTime? DesignUpdatedAt { get; init; }
    public string UserName { get; init; } = "";
    public string UserFullName { get; init; } = "";
    public string Organization { get; init; } = "";
    public string SystemName { get; init; } = "";
    public string Branch { get; init; } = "";
    public string ReportTitle { get; init; } = "";
    public string? ReportSubtitle { get; init; }
    public string DesignName { get; init; } = "";
    public string? FilterDescription { get; set; }
    public string? ApprovalStatus { get; init; }
    public Dictionary<string, string?> Parameters { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public FormatSettings Formats { get; init; } = new();
    public PaginationSettings Pagination { get; init; } = new();
    public DisplayOptions Display { get; init; } = DisplayOptions.Default;
    public bool DesignMode { get; init; }
}

/// <summary>Running aggregates of a scope (report or group), filled while rows stream.</summary>
public sealed class Aggregates
{
    public long Count { get; private set; }
    public string? Key { get; set; }
    private readonly Dictionary<string, (decimal Sum, decimal? Min, decimal? Max, long N, long NonEmpty)> _num = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _distinct = new(StringComparer.OrdinalIgnoreCase);
    public bool Complete { get; set; }

    public void Add(Func<string, object?> value, IEnumerable<string> numericPaths, IEnumerable<string> distinctPaths)
    {
        Count++;
        foreach (var p in numericPaths)
        {
            var v = value(p);
            var e = _num.GetValueOrDefault(p);
            if (!Values.IsEmpty(v)) e.NonEmpty++;
            if (Values.TryNumber(v, out var d)) { e.Sum += d; e.N++; e.Min = e.Min is { } mn ? Math.Min(mn, d) : d; e.Max = e.Max is { } mx ? Math.Max(mx, d) : d; }
            _num[p] = e;
        }
        foreach (var p in distinctPaths)
        {
            var v = value(p);
            if (Values.IsEmpty(v)) continue;
            if (!_distinct.TryGetValue(p, out var set)) _distinct[p] = set = [];
            if (set.Count < 1_000_000) set.Add(Values.Text(v));
        }
    }

    public decimal? Get(AggregateKind k, string? path)
    {
        if (k == AggregateKind.Count && string.IsNullOrEmpty(path)) return Count;
        if (k == AggregateKind.CountDistinct) return path is not null && _distinct.TryGetValue(path, out var set) ? set.Count : 0;
        if (path is null || !_num.TryGetValue(path, out var e)) return k is AggregateKind.Count or AggregateKind.Sum ? 0 : null;
        return k switch
        {
            AggregateKind.Count => e.NonEmpty,
            AggregateKind.Sum => e.Sum,
            AggregateKind.Average => e.N == 0 ? null : Math.Round(e.Sum / e.N, 4),
            AggregateKind.Min => e.Min,
            AggregateKind.Max => e.Max,
            _ => null
        };
    }
}

/// <summary>Text whose tokens are resolved after pagination / after its scope's data has streamed.</summary>
internal sealed class DeferredText(string template, Aggregates? group, Aggregates report, Func<AggregateKind, string, FieldDef?> fieldOf)
{
    public string Template { get; } = template;
    public Aggregates? Group { get; } = group;
    public Aggregates Report { get; } = report;
    public Func<AggregateKind, string, FieldDef?> FieldOf { get; } = fieldOf;
}

/// <summary>Token syntax: {name}, {name:arg} and {name|format}; "{{" and "}}" escape braces. Unknown tokens render as «?name».</summary>
public static partial class Tokens
{
    /// <summary>Catalogue shown in the designer (token, Arabic label).</summary>
    public static readonly IReadOnlyList<(string Token, string Label)> Catalogue =
    [
        ("{print.date}", "تاريخ الطباعة"), ("{print.time}", "وقت الطباعة"), ("{print.datetime}", "تاريخ ووقت الطباعة"), ("{today}", "تاريخ اليوم"),
        ("{data.date}", "تاريخ قراءة البيانات"), ("{created.date}", "تاريخ إنشاء التصميم"), ("{updated.date}", "تاريخ آخر تعديل للتصميم"),
        ("{user}", "اسم المستخدم"), ("{user.full}", "الاسم الكامل للمستخدم"), ("{org}", "الجهة"), ("{system}", "اسم النظام"), ("{branch}", "الفرع"),
        ("{report.title}", "عنوان التقرير"), ("{report.subtitle}", "العنوان الفرعي"), ("{filter}", "وصف التصفية"),
        ("{page}", "رقم الصفحة"), ("{pages}", "إجمالي الصفحات"), ("{page.label}", "ترقيم الصفحة المنسق"),
        ("{count}", "عدد السجلات"), ("{group.key}", "قيمة المجموعة"), ("{group.count}", "عدد سجلات المجموعة"),
        ("{period.start}", "بداية الفترة"), ("{period.end}", "نهاية الفترة"), ("{approval.status}", "حالة الاعتماد"),
        ("{field:اسم_الحقل}", "قيمة حقل من السجل"), ("{sum:اسم_الحقل}", "مجموع حقل"), ("{avg:اسم_الحقل}", "متوسط حقل"),
        ("{min:اسم_الحقل}", "أدنى قيمة"), ("{max:اسم_الحقل}", "أعلى قيمة"), ("{param:الاسم}", "قيمة معامل تشغيل")
    ];

    [GeneratedRegex(@"\{\{|\}\}|\{([A-Za-z][A-Za-z0-9_.]*)(?::([^}|]{1,120}))?(?:\|([^}]{1,40}))?\}")]
    private static partial Regex TokenRx();

    public readonly record struct Token(string Name, string? Arg, string? Format)
    {
        public override string ToString() => "{" + Name + (Arg is null ? "" : ":" + Arg) + (Format is null ? "" : "|" + Format) + "}";
    }

    public static IEnumerable<Token> Parse(string? template)
    {
        if (string.IsNullOrEmpty(template)) yield break;
        foreach (Match m in TokenRx().Matches(template))
            if (m.Groups[1].Success) yield return new Token(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Success ? m.Groups[2].Value : null, m.Groups[3].Success ? m.Groups[3].Value : null);
    }

    /// <summary>Replaces tokens. <paramref name="lookup"/> returns null to keep the token (deferred) or a value.</summary>
    public static string Replace(string template, Func<Token, string?> lookup, out bool hasDeferred)
    {
        var deferred = false;
        var s = TokenRx().Replace(template, m =>
        {
            if (m.Value == "{{") return "{{";
            if (m.Value == "}}") return "}}";
            var t = new Token(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Success ? m.Groups[2].Value : null, m.Groups[3].Success ? m.Groups[3].Value : null);
            var v = lookup(t);
            if (v is null) { deferred = true; return m.Value; }
            return v.Replace("{", "{{").Replace("}", "}}");
        });
        hasDeferred = deferred;
        return s;
    }

    public static string Unescape(string s) => s.Replace("{{", "{").Replace("}}", "}");

    public static bool IsPageToken(string name) => name is "page" or "pages" or "page.label";
    public static bool IsAggregateToken(string name) => name is "sum" or "avg" or "min" or "max" or "count" or "countd" or "group.count";

    public static AggregateKind AggregateOf(string name) => name switch
    {
        "sum" => AggregateKind.Sum, "avg" => AggregateKind.Average, "min" => AggregateKind.Min, "max" => AggregateKind.Max,
        "countd" => AggregateKind.CountDistinct, _ => AggregateKind.Count
    };

    public static readonly HashSet<string> Known =
    [
        "print.date", "print.time", "print.datetime", "today", "data.date", "data.datetime", "created.date", "updated.date", "user", "user.full", "org", "system",
        "branch", "report.title", "report.subtitle", "report.name", "filter", "page", "pages", "page.label", "count", "group.key", "group.count",
        "period.start", "period.end", "approval.status", "field", "f", "sum", "avg", "min", "max", "countd", "param", "row.number"
    ];
}

/// <summary>Whitelisted display formats (no arbitrary .NET format strings with unbounded custom text).</summary>
public static partial class SafeFormat
{
    [GeneratedRegex(@"^(?:[yMdHhmsftz:/\-\., ]|'[^']{0,20}')+$")]
    private static partial Regex DateRx();
    [GeneratedRegex(@"^(?:[NnCcPpFfDd]\d{0,2}|[#0,\.%‰ \-]{1,30})$")]
    private static partial Regex NumberRx();

    public static bool IsDate(string? f) => !string.IsNullOrWhiteSpace(f) && f.Length <= 40 && DateRx().IsMatch(f);
    public static bool IsNumber(string? f) => !string.IsNullOrWhiteSpace(f) && NumberRx().IsMatch(f);
    public static bool IsValid(string? f) => string.IsNullOrWhiteSpace(f) || IsDate(f) || IsNumber(f);

    private static readonly CultureInfo ArabicGregorian = MakeArabic();
    private static CultureInfo MakeArabic()
    {
        try
        {
            var c = (CultureInfo)CultureInfo.GetCultureInfo("ar-EG").Clone();
            c.DateTimeFormat.Calendar = new GregorianCalendar();
            return CultureInfo.ReadOnly(c);
        }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }

    /// <summary>Culture for month/day names and AM/PM designators. Always Gregorian (dates are stored Gregorian).</summary>
    public static CultureInfo DateCulture(FormatSettings f) => f.Language == "ar" ? ArabicGregorian : CultureInfo.InvariantCulture;

    public static string TimeFormat(FormatSettings f) => (f.Use24Hour ? "HH:mm" : "hh:mm") + (f.ShowSeconds ? ":ss" : "") + (f.Use24Hour ? "" : " tt");

    public static string Date(DateTime d, string? format, FormatSettings f) =>
        d.ToString(IsDate(format) ? format : f.DateFormat, DateCulture(f));

    public static string Time(DateTime d, FormatSettings f) => d.ToString(TimeFormat(f), DateCulture(f));

    public static string Number(decimal v, string? format, CultureInfo culture, int decimals = 2)
    {
        if (IsNumber(format)) return v.ToString(format, culture);
        return v.ToString(v == Math.Truncate(v) ? "N0" : "N" + Math.Clamp(decimals, 0, 6), culture);
    }

    /// <summary>Formats a raw value with an explicit safe format, otherwise the field's own display rules.</summary>
    public static string Value(object? raw, FieldDef? field, string? format, RunContext run)
    {
        if (Values.IsEmpty(raw)) return "";
        if (format is { Length: > 0 })
        {
            if (IsDate(format) && Values.TryDate(raw, out var dt)) return dt.ToString(format, DateCulture(run.Formats));
            if (IsNumber(format) && Values.TryNumber(raw, out var n)) return n.ToString(format, run.Display.NumberCulture);
        }
        if (field is null) return raw is decimal or double or int or long && Values.TryNumber(raw, out var dn) ? Number(dn, null, run.Display.NumberCulture, run.Formats.Decimals) : Values.Text(raw);
        return FieldValues.Display(field, raw, run.Display);
    }

    public static string Aggregate(decimal? v, AggregateKind k, FieldDef? field, string? format, RunContext run)
    {
        if (v is null) return "—";
        if (k is AggregateKind.Count or AggregateKind.CountDistinct) return v.Value.ToString("N0", run.Display.NumberCulture);
        if (IsNumber(format)) return v.Value.ToString(format, run.Display.NumberCulture);
        if (field is not null && FieldTypeInfo.IsNumeric(field.Type)) return FieldValues.Display(field, v.Value, run.Display);
        return Number(v.Value, null, run.Display.NumberCulture, run.Formats.Decimals);
    }

    public static string AggregateLabel(AggregateKind k, bool english) => english
        ? k switch { AggregateKind.Sum => "Total", AggregateKind.Average => "Average", AggregateKind.Count => "Count", AggregateKind.CountDistinct => "Distinct", AggregateKind.Min => "Min", AggregateKind.Max => "Max", _ => "" }
        : k switch { AggregateKind.Sum => "المجموع", AggregateKind.Average => "المتوسط", AggregateKind.Count => "العدد", AggregateKind.CountDistinct => "عدد القيم المختلفة", AggregateKind.Min => "الأدنى", AggregateKind.Max => "الأعلى", _ => "" };

    public static string PageLabel(int page, int pages, PaginationSettings p) =>
        Tokens.Unescape(Tokens.Replace(string.IsNullOrWhiteSpace(p.Format) ? "{page} / {pages}" : p.Format,
            t => t.Name == "page" ? page.ToString(CultureInfo.InvariantCulture) : t.Name == "pages" ? pages.ToString(CultureInfo.InvariantCulture) : "", out _));
}
