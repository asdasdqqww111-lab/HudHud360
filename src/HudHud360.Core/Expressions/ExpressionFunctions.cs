using System.Text.RegularExpressions;
using HudHud360.Core.Common;

namespace HudHud360.Core.Expressions;

/// <summary>Whitelisted function library. Nothing outside this list can be invoked from user expressions.</summary>
public static partial class ExpressionFunctions
{
    public delegate object? Fn(IReadOnlyList<object?> args, IExpressionScope scope);

    private static readonly Dictionary<string, (int Min, int Max, Fn Impl, string Help)> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["IF"] = (3, 3, (a, _) => Values.Truthy(a[0]) ? a[1] : a[2], "IF(شرط، قيمة إذا صح، قيمة إذا خطأ)"),
        ["AND"] = (1, 32, (a, _) => a.All(Values.Truthy), "AND(ش1، ش2، ...)"),
        ["OR"] = (1, 32, (a, _) => a.Any(Values.Truthy), "OR(ش1، ش2، ...)"),
        ["NOT"] = (1, 1, (a, _) => !Values.Truthy(a[0]), "NOT(شرط)"),
        ["XOR"] = (2, 32, (a, _) => a.Count(Values.Truthy) % 2 == 1, "XOR(شرط، شرط، ...)"),
        ["SWITCH"] = (4, 64, (a, _) => Switch(a), "SWITCH(قيمة، حالة، نتيجة، ...، افتراضي)"),
        ["COMPARE"] = (2, 2, (a, _) => (decimal)Math.Sign(Values.Compare(a[0], a[1]) ?? 0), "COMPARE(قيمة، قيمة)"),
        ["OUTSIDE"] = (3, 3, (a, _) => Values.Compare(a[0], a[1]) < 0 || Values.Compare(a[0], a[2]) > 0, "OUTSIDE(قيمة، من، إلى)"),
        ["BOOLEAN"] = (1, 1, (a, _) => Values.Truthy(a[0]), "BOOLEAN(قيمة)"),
        ["ISEMPTY"] = (1, 1, (a, _) => Values.IsEmpty(a[0]), "ISEMPTY(قيمة)"),
        ["ISNOTEMPTY"] = (1, 1, (a, _) => !Values.IsEmpty(a[0]), "ISNOTEMPTY(قيمة)"),
        ["COALESCE"] = (1, 32, (a, _) => a.FirstOrDefault(x => !Values.IsEmpty(x)), "COALESCE(ق1، ق2، ...)"),
        ["CONTAINS"] = (2, 2, (a, _) => Values.Text(a[0]).Contains(Values.Text(a[1]), StringComparison.CurrentCultureIgnoreCase), "CONTAINS(نص، جزء)"),
        ["STARTSWITH"] = (2, 2, (a, _) => Values.Text(a[0]).StartsWith(Values.Text(a[1]), StringComparison.CurrentCultureIgnoreCase), "STARTSWITH(نص، بداية)"),
        ["ENDSWITH"] = (2, 2, (a, _) => Values.Text(a[0]).EndsWith(Values.Text(a[1]), StringComparison.CurrentCultureIgnoreCase), "ENDSWITH(نص، نهاية)"),
        ["LEN"] = (1, 1, (a, _) => (decimal)Values.Text(a[0]).Length, "LEN(نص)"),
        ["UPPER"] = (1, 1, (a, _) => Values.Text(a[0]).ToUpperInvariant(), "UPPER(نص)"),
        ["LOWER"] = (1, 1, (a, _) => Values.Text(a[0]).ToLowerInvariant(), "LOWER(نص)"),
        ["TRIM"] = (1, 1, (a, _) => Values.Text(a[0]).Trim(), "TRIM(نص)"),
        ["CONCAT"] = (1, 64, (a, _) => ExpressionData.Join(a), "CONCAT(ق1، ق2، ...)"),
        ["LEFT"] = (2, 2, (a, _) => { var s = Values.Text(a[0]); var n = (int)Clamp(Values.Number(a[1]), 0, s.Length); return s[..n]; }, "LEFT(نص، عدد)"),
        ["RIGHT"] = (2, 2, (a, _) => { var s = Values.Text(a[0]); var n = (int)Clamp(Values.Number(a[1]), 0, s.Length); return s[^n..]; }, "RIGHT(نص، عدد)"),
        ["SUBSTR"] = (2, 3, (a, _) =>
        {
            var s = Values.Text(a[0]); var st = (int)Clamp(Values.Number(a[1]) - 1, 0, s.Length);
            var len = a.Count > 2 ? (int)Clamp(Values.Number(a[2]), 0, s.Length - st) : s.Length - st; return s.Substring(st, len);
        }, "SUBSTR(نص، بداية، طول)"),
        ["REPLACE"] = (3, 3, (a, _) => Replace(Values.Text(a[0]), Values.Text(a[1]), Values.Text(a[2])), "REPLACE(نص، قديم، جديد)"),
        ["SPLIT"] = (2, 2, (a, _) => Split(Values.Text(a[0]), Values.Text(a[1])), "SPLIT(نص، فاصل)"),
        ["JOIN"] = (2, 2, (a, _) => ExpressionData.Join(ExpressionData.Items(a[0]), Values.Text(a[1])), "JOIN(قائمة، فاصل)"),
        ["FIND"] = (2, 2, (a, _) => 1m + Values.Text(a[0]).IndexOf(Values.Text(a[1]), StringComparison.OrdinalIgnoreCase), "FIND(نص، جزء) — يبدأ من 1، صفر إن لم يوجد"),
        ["ISEMAIL"] = (1, 1, (a, _) => Values.Text(a[0]) is { Length: <= 254 } s && SafeRegex(s, @"\A[^\s@]+@[^\s@.]+(?:\.[^\s@.]+)+\z"), "ISEMAIL(بريد)"),
        ["ISPHONE"] = (1, 1, (a, _) => SafeRegex(Values.NormalizeDigits(Values.Text(a[0])), @"\A\+?[0-9]{7,15}\z"), "ISPHONE(هاتف)"),
        ["FORMAT"] = (2, 2, (a, _) => FormatText(a), "FORMAT(قيمة، تنسيق)"),
        ["LOOKUP"] = (2, 2, (a, scope) => scope.TryLookup(Values.Text(a[0]), Values.Text(a[1]), out var v) ? v : null, "LOOKUP(\"حقل_العلاقة\"، \"حقل_الهدف\") — يستحوذ قيمة حقل من السجل المرتبط"),
        ["CONVERT"] = (3, 3, (a, _) => ConvertUnit(a), "CONVERT(القيمة، وحدة المصدر، وحدة الهدف) — طول وكتلة وزمن وحجم وحرارة"),
        ["ROUND"] = (1, 3, (a, _) => Round(a), "ROUND(رقم، منازل، \"away|even|zero|up|down\")"),
        ["PI"] = (0, 0, (_, _) => 3.1415926535897932384626433833m, "PI()"),
        ["E"] = (0, 0, (_, _) => 2.7182818284590452353602874714m, "E()"),
        ["FLOOR"] = (1, 1, (a, _) => Math.Floor(Values.Number(a[0])), "FLOOR(رقم)"),
        ["CEILING"] = (1, 1, (a, _) => Math.Ceiling(Values.Number(a[0])), "CEILING(رقم)"),
        ["ABS"] = (1, 1, (a, _) => Math.Abs(Values.Number(a[0])), "ABS(رقم)"),
        ["MIN"] = (1, 64, (a, _) => Nums(a).DefaultIfEmpty().Min(), "MIN(ق1، ق2، ...)"),
        ["MAX"] = (1, 64, (a, _) => Nums(a).DefaultIfEmpty().Max(), "MAX(ق1، ق2، ...)"),
        ["SUM"] = (1, 64, (a, _) => Nums(a).Sum(), "SUM(ق1، ق2، ...)"),
        ["AVG"] = (1, 64, (a, _) => Nums(a).DefaultIfEmpty().Average(), "AVG(ق1، ق2، ...)"),
        ["AVERAGE"] = (1, 64, (a, _) => Nums(a).DefaultIfEmpty().Average(), "AVERAGE(ق1، ق2، ...)"),
        ["COUNT"] = (1, 64, (a, _) => (decimal)ExpressionData.Flatten(a).Count(v => !Values.IsEmpty(v)), "COUNT(قائمة، ...)"),
        ["MEDIAN"] = (1, 64, (a, _) => Median(a), "MEDIAN(قائمة، ...)"),
        ["VARIANCE"] = (1, 64, (a, _) => Variance(a), "VARIANCE(قائمة، ...) — تباين المجتمع"),
        ["STDEV"] = (1, 64, (a, _) => Sqrt(Variance(a)), "STDEV(قائمة، ...) — الانحراف المعياري للمجتمع"),
        ["STDDEV"] = (1, 64, (a, _) => Sqrt(Variance(a)), "STDDEV(قائمة، ...)"),
        ["PERCENT"] = (2, 2, (a, _) => Percent(a), "PERCENT(مبلغ، نسبة مئوية)"),
        ["DIFFERENCE"] = (2, 2, (a, _) => Values.Number(a[0]) - Values.Number(a[1]), "DIFFERENCE(قيمة، قيمة)"),
        ["RATE"] = (2, 2, (a, _) => Values.Number(a[0]) / Values.Number(a[1]), "RATE(بسط، مقام)"),
        ["WEIGHTEDAVG"] = (2, 2, (a, _) => WeightedAverage(a), "WEIGHTEDAVG(قيم، أوزان)"),
        ["CUMSUM"] = (1, 64, (a, _) => Cumulative(a), "CUMSUM(قائمة، ...)"),
        ["POWER"] = (2, 2, (a, _) => Power(Values.Number(a[0]), Values.Number(a[1])), "POWER(أساس، أس)"),
        ["SQRT"] = (1, 1, (a, _) => Sqrt(Values.Number(a[0])), "SQRT(رقم)"),
        ["MOD"] = (2, 2, (a, _) => { var d = Values.Number(a[1]); return d == 0 ? throw new HudHudException(ErrorCategory.Expression, "قسمة على صفر") : Values.Number(a[0]) % d; }, "MOD(رقم، قاسم)"),
        ["TAX"] = (2, 2, (a, _) => Percent(a), "TAX(مبلغ، نسبة مئوية)"),
        ["DISCOUNT"] = (2, 2, (a, _) => Percent(a), "DISCOUNT(مبلغ، نسبة مئوية) — مبلغ الخصم"),
        ["COMMISSION"] = (2, 2, (a, _) => Percent(a), "COMMISSION(مبلغ، نسبة مئوية)"),
        ["PROFIT"] = (2, 2, (a, _) => Values.Number(a[0]) - Values.Number(a[1]), "PROFIT(إيراد، تكلفة)"),
        ["LOSS"] = (2, 2, (a, _) => Math.Max(0m, Values.Number(a[1]) - Values.Number(a[0])), "LOSS(إيراد، تكلفة)"),
        ["NET"] = (2, 3, (a, _) => Values.Number(a[0]) - Values.Number(a[1]) + (a.Count == 3 ? Values.Number(a[2]) : 0m), "NET(إجمالي، مبلغ الخصم، مبلغ الضريبة)"),
        ["TOTAL"] = (1, 64, (a, _) => Nums(a).Sum(), "TOTAL(قائمة، ...)"),
        ["INVOICE"] = (3, 3, (a, _) => (Values.Number(a[0]) - Percent(a)) * (1m + Values.Number(a[2]) / 100m), "INVOICE(مبلغ، نسبة الخصم، نسبة الضريبة)"),
        ["INSTALLMENT"] = (2, 3, (a, _) => Installment(a), "INSTALLMENT(أصل، فترات، نسبة الفائدة لكل فترة)"),
        ["SIMPLEINTEREST"] = (3, 3, (a, _) => Percent(a) * Values.Number(a[2]), "SIMPLEINTEREST(أصل، نسبة الفترة، فترات)"),
        ["COMPOUNDINTEREST"] = (3, 3, (a, _) => Values.Number(a[0]) * (IntegerPower(1m + Values.Number(a[1]) / 100m, Periods(a[2])) - 1m), "COMPOUNDINTEREST(أصل، نسبة الفترة، فترات)"),
        ["DEPRECIATION"] = (3, 3, (a, _) => (Values.Number(a[0]) - Values.Number(a[1])) / Periods(a[2]), "DEPRECIATION(تكلفة، متبقي، فترات)"),
        ["BALANCE"] = (3, 3, (a, _) => Values.Number(a[0]) + Values.Number(a[1]) - Values.Number(a[2]), "BALANCE(افتتاحي، وارد، صادر)"),
        ["DUES"] = (2, 2, (a, _) => Values.Number(a[0]) - Values.Number(a[1]), "DUES(مستحق، مدفوع)"),
        ["SALARY"] = (3, 3, (a, _) => Values.Number(a[0]) + Values.Number(a[1]) - Values.Number(a[2]), "SALARY(أساسي، بدلات، استقطاعات)"),
        ["BUDGETVARIANCE"] = (2, 2, (a, _) => Values.Number(a[0]) - Values.Number(a[1]), "BUDGETVARIANCE(فعلي، مخطط)"),
        ["CASHFLOW"] = (2, 2, (a, _) => Values.Number(a[0]) - Values.Number(a[1]), "CASHFLOW(وارد، صادر)"),
        ["PERFORMANCE"] = (2, 2, (a, _) => Values.Number(a[0]) / Values.Number(a[1]) * 100m, "PERFORMANCE(فعلي، هدف) — نسبة مئوية"),
        ["TODAY"] = (0, 0, (_, _) => DateTime.Today, "TODAY()"),
        ["NOW"] = (0, 0, (_, _) => DateTime.Now, "NOW()"),
        ["DATE"] = (3, 3, (a, _) => new DateTime((int)Values.Number(a[0]), (int)Values.Number(a[1]), (int)Values.Number(a[2])), "DATE(سنة، شهر، يوم)"),
        ["DATEADD"] = (2, 3, (a, _) => DateAdd(a), "DATEADD(تاريخ، عدد، \"day|month|year|hour|minute\")"),
        ["DATEDIFF"] = (2, 3, (a, _) => DateDiff(a), "DATEDIFF(من، إلى، \"day|month|year|hour|minute\")"),
        ["TIME"] = (0, 0, (_, _) => DateTime.Now.ToString("HH:mm:ss", Values.Inv), "TIME()"),
        ["TODATE"] = (1, 1, (a, _) => Date(a[0]), "TODATE(نص)"),
        ["ADDDAYS"] = (2, 2, (a, _) => Date(a[0]).AddDays((double)Values.Number(a[1])), "ADDDAYS(تاريخ، أيام)"),
        ["ADDMONTHS"] = (2, 2, (a, _) => Date(a[0]).AddMonths((int)Values.Number(a[1])), "ADDMONTHS(تاريخ، أشهر)"),
        ["ADDYEARS"] = (2, 2, (a, _) => Date(a[0]).AddYears((int)Values.Number(a[1])), "ADDYEARS(تاريخ، سنوات)"),
        ["WEEK"] = (1, 1, (a, _) => (decimal)System.Globalization.ISOWeek.GetWeekOfYear(Date(a[0])), "WEEK(تاريخ) — ISO"),
        ["WORKDAYS"] = (2, 2, (a, _) => WorkDays(Date(a[0]), Date(a[1])), "WORKDAYS(من، إلى) — الاثنين إلى الجمعة شاملاً الطرفين"),
        ["DURATION"] = (2, 2, (a, _) => (decimal)(Date(a[1]) - Date(a[0])).Ticks / TimeSpan.TicksPerDay, "DURATION(من، إلى) — أيام مع الكسور"),
        ["DUEDATE"] = (2, 2, (a, _) => Date(a[0]).AddDays((double)Values.Number(a[1])), "DUEDATE(تاريخ، أيام)"),
        ["ISEXPIRED"] = (1, 2, (a, _) => Date(a[0]) < (a.Count == 2 ? Date(a[1]) : DateTime.Today), "ISEXPIRED(تاريخ، مرجع)"),
        ["YEAR"] = (1, 1, (a, _) => (decimal)Date(a[0]).Year, "YEAR(تاريخ)"),
        ["MONTH"] = (1, 1, (a, _) => (decimal)Date(a[0]).Month, "MONTH(تاريخ)"),
        ["DAY"] = (1, 1, (a, _) => (decimal)Date(a[0]).Day, "DAY(تاريخ)"),
        ["WEEKDAY"] = (1, 1, (a, _) => (decimal)((int)Date(a[0]).DayOfWeek + 1), "WEEKDAY(تاريخ)"),
        ["TEXT"] = (1, 2, (a, _) => FormatText(a), "TEXT(قيمة، تنسيق)"),
        ["NUMBER"] = (1, 1, (a, _) => Values.TryNumber(a[0], out var d) ? d : 0m, "NUMBER(نص)"),
        ["BETWEEN"] = (3, 3, (a, _) => Values.Compare(a[0], a[1]) >= 0 && Values.Compare(a[0], a[2]) <= 0, "BETWEEN(قيمة، من، إلى)"),
        ["IN"] = (2, 64, (a, _) => a.Skip(1).Any(x => Values.Equals(a[0], x)), "IN(قيمة، خيار1، خيار2، ...)"),
        ["USER"] = (0, 0, (_, s) => s.UserName, "USER()"),
        ["HASROLE"] = (1, 1, (a, s) => s.HasRole(Values.Text(a[0])), "HASROLE(\"اسم الدور\")"),
        ["REGEXMATCH"] = (2, 2, (a, _) => SafeRegex(Values.Text(a[0]), Values.Text(a[1])), "REGEXMATCH(نص، نمط)"),
    };

    public static bool IsKnown(string name) => Table.ContainsKey(name);
    public static IEnumerable<(string Name, string Help)> All => Table.Select(kv => (kv.Key, kv.Value.Help)).OrderBy(x => x.Key);

    internal static void Validate(string name, int count)
    {
        if (!Table.TryGetValue(name, out var f)) throw new HudHudException(ErrorCategory.Expression, $"دالة غير معروفة «{name}».");
        if (count < f.Min || count > f.Max || name == "SWITCH" && count % 2 != 0)
            throw new HudHudException(ErrorCategory.Expression, $"عدد معاملات الدالة {name} غير صحيح. الصيغة: {f.Help}");
    }

    internal static object? Invoke(string name, IReadOnlyList<object?> args, IExpressionScope scope)
    {
        try { return Table[name].Impl(args, scope); }
        catch (HudHudException) { throw; }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or InvalidCastException)
        {
            throw new HudHudException(ErrorCategory.Expression, $"تعذر تنفيذ الدالة {name}: {ex.Message}", ex);
        }
    }

    private static decimal Clamp(decimal v, decimal min, decimal max) => Math.Min(Math.Max(v, min), max);
    private static IEnumerable<decimal> Nums(IReadOnlyList<object?> args)
    {
        foreach (var item in ExpressionData.Flatten(args))
            if (Values.TryNumber(item, out var number)) yield return number;
    }
    private static DateTime Date(object? v) => Values.TryDate(v, out var d) ? d : throw new FormatException($"القيمة «{v}» ليست تاريخاً.");

    private static object DateAdd(IReadOnlyList<object?> a)
    {
        var d = Date(a[0]); var n = (double)Values.Number(a[1]);
        var unit = a.Count > 2 ? Values.Text(a[2]).ToLowerInvariant() : "day";
        return unit switch
        {
            "year" or "سنة" => d.AddYears((int)n),
            "month" or "شهر" => d.AddMonths((int)n),
            "hour" or "ساعة" => d.AddHours(n),
            "minute" or "دقيقة" => d.AddMinutes(n),
            _ => d.AddDays(n)
        };
    }

    private static object DateDiff(IReadOnlyList<object?> a)
    {
        var from = Date(a[0]); var to = Date(a[1]);
        var unit = a.Count > 2 ? Values.Text(a[2]).ToLowerInvariant() : "day";
        return unit switch
        {
            "year" or "سنة" => (decimal)(to.Year - from.Year - (to.DayOfYear < from.DayOfYear ? 1 : 0)),
            "month" or "شهر" => (decimal)((to.Year - from.Year) * 12 + to.Month - from.Month),
            "hour" or "ساعة" => (decimal)Math.Floor((to - from).TotalHours),
            "minute" or "دقيقة" => (decimal)Math.Floor((to - from).TotalMinutes),
            _ => (decimal)(to.Date - from.Date).TotalDays
        };
    }

    private static object FormatText(IReadOnlyList<object?> a)
    {
        if (a.Count == 1) return Values.Text(a[0]);
        var fmt = Values.Text(a[1]);
        if (fmt.Length > 64 || fmt.Contains('\0')) throw new HudHudException(ErrorCategory.Expression, "تنسيق غير صالح.");
        if (a[0] is DateTime dt) return dt.ToString(fmt, Values.Inv);
        // Standard numeric precision specifiers can otherwise request gigabytes of padding.
        if (fmt.Length > 1 && char.IsAsciiLetter(fmt[0]) && fmt[1..].All(char.IsAsciiDigit)
            && (!int.TryParse(fmt[1..], out var precision) || precision > 128))
            throw ExpressionData.Error("دقة تنسيق كبيرة جداً.");
        if (Values.TryNumber(a[0], out var n)) return n.ToString(fmt, Values.Inv);
        return Values.Text(a[0]);
    }

    private static bool SafeRegex(string input, string pattern)
    {
        if (pattern.Length > 512) throw new HudHudException(ErrorCategory.Expression, "نمط طويل جداً.");
        try { return Regex.IsMatch(ExpressionData.Text(input), pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
        catch (NotSupportedException) { throw ExpressionData.Error("نمط غير مدعوم في الوضع الآمن."); }
        catch (RegexMatchTimeoutException) { throw new HudHudException(ErrorCategory.Expression, "استغرق فحص النمط وقتاً طويلاً."); }
    }
}
