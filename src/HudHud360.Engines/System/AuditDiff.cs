using System.Text;
using HudHud360.Core.Common;

namespace HudHud360.Engines.System;

/// <summary>
/// Presentation helpers for the Audit Log Viewer (Phase 4): renders old→new value differences from the
/// stored JSON payloads ("القيمة القديمة ← القيمة الجديدة") and builds a sanitized CSV export.
/// Values are truncated for display; the raw payloads stay in the details view.
/// Sensitive-looking keys (password/secret/token) are masked in both diff lines and CSV.
/// </summary>
public static class AuditDiff
{
    private static readonly string[] SensitiveKeys = ["password", "secret", "token", "key", "سر"];

    public static string MaskIfSensitive(string field, string? value)
    {
        if (value is null) return "—";
        return SensitiveKeys.Any(k => field.Contains(k, StringComparison.OrdinalIgnoreCase)) ? "[محجوب]" : Truncate(value);
    }

    public static string Truncate(string value, int max = 120) =>
        value.Length <= max ? value : value[..(max - 1)] + "…";

    private static Dictionary<string, string> Flatten(string? json)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var root = Json.Deserialize<global::System.Text.Json.JsonElement>(json);
            if (root.ValueKind == global::System.Text.Json.JsonValueKind.Object)
                foreach (var prop in root.EnumerateObject())
                    result[prop.Name] = prop.Value.ValueKind == global::System.Text.Json.JsonValueKind.String
                        ? prop.Value.GetString() ?? ""
                        : prop.Value.GetRawText();
        }
        catch { result["القيمة"] = json; }
        return result;
    }

    /// <summary>Human-readable diff lines: "الحقل: القديمة ← الجديدة" for changed/added/removed fields.</summary>
    public static List<string> Describe(string? oldJson, string? newJson)
    {
        var oldMap = Flatten(oldJson);
        var newMap = Flatten(newJson);
        var lines = new List<string>();
        foreach (var key in oldMap.Keys.Union(newMap.Keys).OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            var hasOld = oldMap.TryGetValue(key, out var ov);
            var hasNew = newMap.TryGetValue(key, out var nv);
            if (hasOld && hasNew && string.Equals(ov, nv, StringComparison.Ordinal)) continue;
            var from = hasOld ? MaskIfSensitive(key, ov) : "(غير موجود)";
            var to = hasNew ? MaskIfSensitive(key, nv) : "(محذوف)";
            lines.Add($"{key}: {from} ← {to}");
        }
        return lines.Count == 0 ? ["لا فروق في القيم المخزنة."] : lines;
    }

    /// <summary>CSV export (UTF-8 BOM for Excel Arabic). Old/new payloads are masked for sensitive keys via the
    /// JSON flattening, then emitted as compact JSON text per cell.</summary>
    public static string ToCsv(IEnumerable<AuditEntry> entries)
    {
        var sb = new global::System.Text.StringBuilder();
        sb.AppendLine("المعرف,الوقت,المستخدم,الجدول,رقم السجل,العملية,النتيجة,المصدر,القيمة القديمة,القيمة الجديدة,السبب");
        foreach (var e in entries)
        {
            sb.AppendLine(string.Join(",", new[]
            {
                Csv(e.Id.ToString()), Csv(e.At), Csv(e.UserName), Csv(e.TableName), Csv(e.RecordId?.ToString()),
                Csv(e.Operation), Csv(e.Result), Csv(e.Source), Csv(MaskedJson(e.OldValues)), Csv(MaskedJson(e.NewValues)), Csv(e.Reason)
            }));
        }
        return sb.ToString();
    }

    private static string MaskedJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "";
        var flat = Flatten(json);
        return Json.Serialize(flat.ToDictionary(kv => kv.Key, kv => MaskIfSensitive(kv.Key, kv.Value) == "[محجوب]" ? "[محجوب]" : kv.Value));
    }

    private static string Csv(string? s)
    {
        s ??= "";
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}
