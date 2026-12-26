namespace HudHud360.Core.Expressions;

public static partial class ExpressionFunctions
{
    private static decimal ConvertUnit(IReadOnlyList<object?> args)
    {
        static (int Family, decimal Scale) Unit(string symbol) => symbol switch
        {
            "m" or "م" => (1,1), "km" or "كم" => (1,1000), "cm" or "سم" => (1,0.01m), "mm" => (1,0.001m), "in" => (1,0.0254m), "ft" => (1,0.3048m),
            "kg" or "كغ" => (2,1), "g" or "غ" => (2,0.001m), "mg" => (2,0.000001m), "t" => (2,1000), "lb" => (2,0.45359237m),
            "s" => (3,1), "min" => (3,60), "h" => (3,3600), "d" => (3,86400),
            "L" or "لتر" => (4,1), "mL" => (4,0.001m), "m3" => (4,1000),
            "C" or "F" or "K" => (5,1), _ => throw ExpressionData.Error("وحدة قياس غير معروفة.")
        };
        var x=Values.Number(args[0]); var from=Values.Text(args[1]).Trim(); var to=Values.Text(args[2]).Trim();
        var a=Unit(from); var b=Unit(to);
        if (a.Family!=b.Family) throw ExpressionData.Error("وحدتا القياس غير متوافقتين.");
        if (a.Family!=5) return x*(a.Scale/b.Scale);
        var c=from switch {"F"=>(x-32)*5/9,"K"=>x-273.15m,_=>x};
        if(c < -273.15m)throw ExpressionData.Error("درجة الحرارة أقل من الصفر المطلق.");
        return to switch {"F"=>c*9/5+32,"K"=>c+273.15m,_=>c};
    }

    private static decimal Round(IReadOnlyList<object?> args)
    {
        var digits = args.Count > 1 ? (int)Clamp(Values.Number(args[1]), 0, 28) : 0;
        var mode = (args.Count > 2 ? Values.Text(args[2]).ToLowerInvariant() : "away") switch
        {
            "away" or "awayfromzero" => MidpointRounding.AwayFromZero,
            "even" or "toeven" => MidpointRounding.ToEven,
            "zero" or "tozero" => MidpointRounding.ToZero,
            "up" => MidpointRounding.ToPositiveInfinity,
            "down" => MidpointRounding.ToNegativeInfinity,
            _ => throw ExpressionData.Error("طريقة تقريب غير معروفة.")
        };
        return decimal.Round(Values.Number(args[0]), digits, mode);
    }

    // Rates are percentage points. No implicit currency scaling or intermediate cent rounding.
    private static decimal Percent(IReadOnlyList<object?> a) => Values.Number(a[0]) * (Values.Number(a[1]) / 100m);

    private static int Periods(object? input)
    {
        var n = Values.Number(input);
        if (n is < 1 or > 10_000 || n != decimal.Truncate(n)) throw ExpressionData.Error("عدد الفترات يجب أن يكون عدداً صحيحاً من 1 إلى 10000.");
        return (int)n;
    }

    private static decimal Installment(IReadOnlyList<object?> args)
    {
        var principal = Values.Number(args[0]);
        var periods = Periods(args[1]);
        var rate = args.Count == 3 ? Values.Number(args[2]) / 100m : 0m;
        if (rate == 0m) return principal / periods;
        if (rate <= -1m) throw ExpressionData.Error("معدل فائدة غير صالح.");
        return principal * rate / (1m - IntegerPower(1m / (1m + rate), periods));
    }

    internal static decimal Power(decimal value, decimal exponent)
    {
        if (exponent is < -10_000 or > 10_000) throw ExpressionData.Error("الأس خارج النطاق المسموح.");
        // Only non-integral general math uses Math.Pow; financial operations never take this path.
        if (decimal.Truncate(exponent) != exponent) return (decimal)Math.Pow((double)value, (double)exponent);
        return IntegerPower(exponent < 0 ? 1m / value : value, (int)Math.Abs(exponent));
    }

    private static decimal IntegerPower(decimal value, int exponent)
    {
        var result = 1m;
        while (exponent > 0)
        {
            if ((exponent & 1) != 0) result *= value;
            exponent >>= 1;
            if (exponent > 0) value *= value;
        }
        return result;
    }

    private static decimal Sqrt(decimal value)
    {
        if (value <= 0) return 0m; // preserve the existing SQRT domain convention
        var guess = Math.Max(1m, value / 2m);
        for (var i = 0; i < 100; i++)
        {
            var next = (guess + value / guess) / 2m;
            if (next == guess) break;
            guess = next;
        }
        return guess;
    }

    private static decimal Median(IReadOnlyList<object?> args)
    {
        var numbers = Nums(args).Order().ToArray();
        if (numbers.Length == 0) return 0m;
        var middle = numbers.Length / 2;
        return numbers.Length % 2 == 0 ? (numbers[middle - 1] + numbers[middle]) / 2m : numbers[middle];
    }

    private static decimal Variance(IReadOnlyList<object?> args)
    {
        var numbers = Nums(args).ToArray();
        if (numbers.Length == 0) return 0m;
        var mean = numbers.Average();
        return numbers.Average(n => (n - mean) * (n - mean));
    }

    private static decimal WeightedAverage(IReadOnlyList<object?> args)
    {
        var values = ExpressionData.Items(args[0]).Select(Values.Number).ToArray();
        var weights = ExpressionData.Items(args[1]).Select(Values.Number).ToArray();
        if (values.Length != weights.Length) throw ExpressionData.Error("عدد القيم والأوزان غير متساوٍ.");
        return values.Zip(weights, (n, weight) => n * weight).Sum() / weights.Sum();
    }

    private static decimal[] Cumulative(IReadOnlyList<object?> args)
    {
        decimal total = 0m;
        return Nums(args).Select(value => total += value).ToArray();
    }

    private static decimal WorkDays(DateTime from, DateTime to)
    {
        if (to.Date < from.Date) return -WorkDays(to, from);
        var days = (to.Date - from.Date).Days + 1;
        var weekdays = days / 7 * 5;
        for (var i = 0; i < days % 7; i++)
            if (from.AddDays(i).DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) weekdays++;
        return weekdays;
    }

    private static object? Switch(IReadOnlyList<object?> a)
    {
        for (var i = 1; i < a.Count - 1; i += 2)
            if (Values.Equals(a[0], a[i])) return a[i + 1];
        return a[^1];
    }

    private static string[] Split(string text, string separator)
    {
        if (separator.Length == 0) throw ExpressionData.Error("فاصل فارغ.");
        return text.Split(separator, ExpressionData.MaxItems + 1, StringSplitOptions.None);
    }

    private static string Replace(string text, string oldValue, string newValue)
    {
        if (oldValue.Length == 0) return text;
        if (newValue.Length > oldValue.Length)
        {
            var length = text.Length;
            var start = 0;
            while (text.IndexOf(oldValue, start, StringComparison.Ordinal) is var match && match >= 0)
            {
                length += newValue.Length - oldValue.Length;
                if (length > ExpressionData.MaxText) throw ExpressionData.Error("تجاوز النص الحد المسموح.");
                start = match + oldValue.Length;
            }
        }
        return text.Replace(oldValue, newValue, StringComparison.Ordinal);
    }
}
