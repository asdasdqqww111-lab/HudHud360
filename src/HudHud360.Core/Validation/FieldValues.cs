using System.Globalization;
using System.Net.Mail;
using System.Text.Json;
using System.Text.RegularExpressions;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;

namespace HudHud360.Core.Validation;

/// <summary>Normalizes raw input to the canonical storage representation for each field type and validates it.</summary>
public static partial class FieldValues
{
    [GeneratedRegex(@"^\+?[0-9\s\-()]{5,20}$")] private static partial Regex PhoneRegex();
    [GeneratedRegex("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")] private static partial Regex ColorRegex();

    /// <summary>
    /// Converts <paramref name="input"/> to the value stored in SQLite (string, long, double or null).
    /// Returns an error message when the value is invalid for the field type.
    /// </summary>
    public static object? Normalize(FieldDef f, object? input, out string? error)
    {
        error = null;
        if (input is JsonElement je) input = f.Type==FieldType.LongText && f.Settings.PresetNumber is not null && je.ValueKind is JsonValueKind.Array or JsonValueKind.Object ? je.GetRawText() : FromJson(je);
        if (Empty(f,input)) return null;
        var s = Values.NormalizeDigits(Values.Text(input).Trim());
        switch (f.Type)
        {
            case FieldType.ShortText or FieldType.LongText or FieldType.RichText or FieldType.Barcode or FieldType.QrCode
                or FieldType.Signature or FieldType.AutoNumber or FieldType.Secret or FieldType.Image or FieldType.File:
                return Values.Text(input);
            case FieldType.Integer or FieldType.Rating or FieldType.Relation:
                if (Values.TryNumber(input, out var i) && i == Math.Truncate(i) && i is >= long.MinValue and <= long.MaxValue) return (long)i;
                error = $"«{f}» يجب أن يكون عدداً صحيحاً."; return null;
            case FieldType.Duration:
                if (Values.TryNumber(input, out var secs)) return (long)secs;
                if (TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out var ts)) return (long)ts.TotalSeconds;
                error = $"«{f}» يجب أن يكون مدة صحيحة (ثوانٍ أو س:د:ث)."; return null;
            case FieldType.Decimal or FieldType.Money or FieldType.Percent:
                if (!Values.TryNumber(input, out var d)) { error = $"«{f}» يجب أن يكون رقماً."; return null; }
                var dec = f.Settings.Decimals ?? (f.Type == FieldType.Money ? 2 : -1);
                if (dec >= 0) d = Math.Round(d, Math.Min(dec, 10), MidpointRounding.AwayFromZero);
                return (double)d;
            case FieldType.Boolean:
                return s.ToLowerInvariant() switch
                {
                    "1" or "true" or "yes" or "نعم" or "صح" => 1L,
                    "0" or "false" or "no" or "لا" or "خطأ" => 0L,
                    _ => Fail(out error, $"«{f}» يجب أن تكون نعم أو لا.")
                };
            case FieldType.Date:
                if (Values.TryDate(input, out var dt)) return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                error = $"«{f}» يجب أن يكون تاريخاً صالحاً."; return null;
            case FieldType.DateTime:
                if (Values.TryDate(input, out var dtt)) return dtt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                error = $"«{f}» يجب أن يكون تاريخاً ووقتاً صالحين."; return null;
            case FieldType.Time:
                if (TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out var t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1)) return t.ToString(@"hh\:mm\:ss");
                if (input is DateTime tdt) return tdt.TimeOfDay.ToString(@"hh\:mm\:ss");
                error = $"«{f}» يجب أن يكون وقتاً صالحاً (س:د)."; return null;
            case FieldType.SingleChoice:
                if (f.Settings.Choices.Count > 0 && !f.Settings.Choices.Contains(s)) { error = $"«{s}» ليست من خيارات «{f}»."; return null; }
                return s;
            case FieldType.MultiChoice:
                List<string> items;
                try { items = input is IEnumerable<string> list ? list.ToList()
                    : s.StartsWith('[') ? JsonSerializer.Deserialize<List<string>>(s) ?? []
                    : s.Split([',', '،', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
                }
                catch (JsonException) { error=$"«{f}»: قائمة خيارات غير صالحة."; return null; }
                var bad = f.Settings.Choices.Count > 0 ? items.Where(x => !f.Settings.Choices.Contains(x)).ToList() : [];
                if (bad.Count > 0) { error = $"«{string.Join("، ", bad)}» ليست من خيارات «{f}»."; return null; }
                return items.Count == 0 ? null : JsonSerializer.Serialize(items.Distinct().ToList(), Json.Compact);
            case FieldType.Email:
                if (!MailAddress.TryCreate(s, out var addr) || addr.Address != s || !s.Contains('.')) { error = $"«{f}»: بريد إلكتروني غير صالح."; return null; }
                return s;
            case FieldType.Phone:
                if (!PhoneRegex().IsMatch(s)) { error = $"«{f}»: رقم هاتف غير صالح."; return null; }
                return s;
            case FieldType.Url:
                if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "ftp" or "mailto")) { error = $"«{f}»: رابط غير صالح."; return null; }
                return s;
            case FieldType.Color:
                if (!ColorRegex().IsMatch(s)) { error = $"«{f}»: لون غير صالح (مثال ‎#C9A227)."; return null; }
                return s.ToUpperInvariant();
            case FieldType.GeoLocation:
                var parts = s.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lng) && lat is >= -90 and <= 90 && lng is >= -180 and <= 180)
                    return $"{lat.ToString(CultureInfo.InvariantCulture)},{lng.ToString(CultureInfo.InvariantCulture)}";
                error = $"«{f}»: موقع غير صالح (خط العرض، خط الطول)."; return null;
            case FieldType.Calculated:
                return input is string ? input : Values.TryNumber(input, out var cd) && input is not bool ? (double)cd : Values.Text(input);
            default:
                return Values.Text(input);
        }
    }

    private static object? Fail(out string? error, string message) { error = message; return null; }

    private static object? FromJson(JsonElement je) => je.ValueKind switch
    {
        JsonValueKind.String => je.GetString(),
        JsonValueKind.Number => je.TryGetInt64(out var l) ? l : je.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Array => je.EnumerateArray().Select(x => x.ToString()).ToList(),
        _ => null
    };

    /// <summary>Validates a normalized value against the field's constraints (required, length, range, pattern, expression).</summary>
    public static IEnumerable<string> Validate(FieldDef f, object? value, IExpressionScope? scope = null, bool? requiredOverride = null)
    {
        var required = requiredOverride ?? f.Required;
        if (Empty(f,value))
        {
            if (required && f.Type is not (FieldType.AutoNumber or FieldType.Calculated or FieldType.Formula))
                yield return $"الحقل «{f}» مطلوب.";
            yield break;
        }
        if(CheckPreset(f,value!) is { } issue) yield return issue;
        var st = f.Settings;
        if (FieldTypeInfo.IsTextual(f.Type) || f.Type == FieldType.Secret)
        {
            var len = Values.Text(value).Length;
            if (st.MaxLength is { } max && len > max) yield return $"«{f}» يتجاوز الطول المسموح ({max} حرفاً).";
            if (st.MinLength is { } min && len < min) yield return $"«{f}» أقصر من الطول المطلوب ({min} أحرف).";
        }
        if (FieldTypeInfo.IsNumeric(f.Type) && Values.TryNumber(value, out var n))
        {
            if (st.Min is { } mn && (double)n < mn) yield return $"«{f}» يجب ألا يقل عن {mn}.";
            if (st.Max is { } mx && (double)n > mx) yield return $"«{f}» يجب ألا يزيد عن {mx}.";
            if (f.Type == FieldType.Rating && (n < 0 || n > st.RatingMax)) yield return $"«{f}» يجب أن يكون بين 0 و {st.RatingMax}.";
            if (f.Type == FieldType.Percent && st.Min is null && st.Max is null && (n < 0 || n > 100)) yield return $"«{f}» يجب أن تكون بين 0 و 100.";
        }
        if (FieldTypeInfo.IsDate(f.Type) && Values.TryDate(value, out var dv))
        {
            if (st.Min is { } dmin && dv < DateTime.FromOADate(dmin)) yield return $"«{f}» أقدم من الحد المسموح.";
            if (st.Max is { } dmax && dv > DateTime.FromOADate(dmax)) yield return $"«{f}» أحدث من الحد المسموح.";
        }
        if (!string.IsNullOrWhiteSpace(st.RegexPattern))
        {
            bool ok;
            try { ok = Regex.IsMatch(Values.Text(value), st.RegexPattern, RegexOptions.None, TimeSpan.FromMilliseconds(200)); }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException) { ok = false; }
            if (!ok) yield return st.ValidationMessage ?? $"«{f}» لا يطابق الصيغة المطلوبة.";
        }
        if (!string.IsNullOrWhiteSpace(st.ValidationExpression) && scope is not null)
        {
            string? err = null; var ok = true;
            try { ok = ExpressionEvaluator.EvaluateBool(st.ValidationExpression, new DictionaryScope([new("value", value), new("القيمة", value)], scope)); }
            catch (HudHudException ex) { err = ex.UserMessage; }
            if (err is not null) yield return $"«{f}»: {err}";
            else if (!ok) yield return st.ValidationMessage ?? $"قيمة «{f}» غير مقبولة.";
        }
    }

    /// <summary>Formats a stored value for display (Arabic-friendly).</summary>
    public static string Display(FieldDef f, object? value, DisplayOptions? o = null)
    {
        if (Empty(f,value)) return "";
        o ??= DisplayOptions.Default;
        var nc = o.NumberCulture;
        if(f.Type is FieldType.Decimal or FieldType.Integer && !string.IsNullOrWhiteSpace(f.Settings.DisplayUnit) && Values.TryNumber(value,out var unitValue))
            return unitValue.ToString(f.Settings.Decimals is { } precision ? "N"+Math.Clamp(precision,0,10) : "0.##########",nc)+" "+f.Settings.DisplayUnit;
        switch (f.Type)
        {
            case FieldType.Boolean: return Values.Truthy(value) ? (o.IsEnglish ? "Yes" : "نعم") : (o.IsEnglish ? "No" : "لا");
            case FieldType.Money:
                var m = Values.TryNumber(value, out var mv) ? mv.ToString("N" + (f.Settings.Decimals ?? 2), nc) : Values.Text(value);
                return string.IsNullOrWhiteSpace(f.Settings.CurrencySymbol) ? m : $"{m} {f.Settings.CurrencySymbol}";
            case FieldType.Percent: return Values.TryNumber(value, out var p) ? p.ToString("0.##", nc) + "%" : Values.Text(value);
            case FieldType.Decimal: return Values.TryNumber(value, out var dd) ? dd.ToString(f.Settings.Decimals is { } dc ? "N" + dc : "0.##########", nc) : Values.Text(value);
            case FieldType.MultiChoice:
                var s = Values.Text(value);
                try { return s.StartsWith('[') ? string.Join(o.IsEnglish ? ", " : "، ", JsonSerializer.Deserialize<List<string>>(s) ?? []) : s; }
                catch (JsonException) { return s; }
            case FieldType.Secret: return "••••••";
            case FieldType.Rating: return Values.TryNumber(value, out var r) ? new string('★', (int)Math.Clamp(r, 0, 20)) + new string('☆', Math.Max(0, f.Settings.RatingMax - (int)r)) : "";
            case FieldType.Duration:
                return Values.TryNumber(value, out var secs) ? TimeSpan.FromSeconds((double)secs).ToString(@"d\.hh\:mm\:ss").TrimStart('0', '.') : Values.Text(value);
            case FieldType.Signature: return o.IsEnglish ? "✍ Signed" : "✍ موقّع";
            case FieldType.Date when Values.TryDate(value, out var dt): return dt.ToString(string.IsNullOrWhiteSpace(f.Settings.Format) ? o.DateFormat : f.Settings.Format, CultureInfo.InvariantCulture);
            case FieldType.DateTime when Values.TryDate(value, out var dtt):
                return dtt.ToString(string.IsNullOrWhiteSpace(f.Settings.Format) ? o.DateTimeFormat : f.Settings.Format, CultureInfo.InvariantCulture);
            default: return Values.Text(value);
        }
    }
}
