using System.Globalization;
using System.Text;
using System.Text.Json;

namespace HudHud360.Engines.Records;

/// <summary>
/// Loss-less text export/import helpers for query results and table imports.
/// CSV output carries a UTF-8 BOM so Excel opens Arabic headers correctly, quotes fields
/// per RFC 4180, and formats numbers/dates invariantly. The CSV reader handles quoted
/// commas/newlines and doubled-quote escapes, so an export → import round trip is exact.
/// </summary>
public static class ResultExport
{
    /// <summary>Formats one cell for CSV/text interchange (invariant, null → empty).</summary>
    public static string FormatCell(object? v) => v switch
    {
        null => "",
        string s => s,
        bool b => b ? "true" : "false",
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        byte[] bytes => Convert.ToBase64String(bytes),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""
    };

    private static string CsvField(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;

    /// <summary>Builds a complete CSV document (BOM + header row + data rows, CRLF lines).</summary>
    public static string ToCsv(QueryResult r)
    {
        var sb = new StringBuilder();
        sb.Append('\uFEFF');
        sb.Append(string.Join(",", r.Captions.Select(CsvField)));
        foreach (var row in r.Rows)
        {
            sb.Append("\r\n");
            sb.Append(string.Join(",", row.Select(v => CsvField(FormatCell(v)))));
        }
        return sb.ToString();
    }

    /// <summary>Builds a JSON array of objects keyed by caption (duplicates suffixed _2, _3…); numbers stay numbers.</summary>
    public static string ToJson(QueryResult r)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartArray();
            var keys = new List<string>();
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in r.Captions)
            {
                var key = string.IsNullOrWhiteSpace(c) ? "column" : c;
                if (seen.TryGetValue(key, out var n)) { seen[key] = n + 1; key += "_" + (n + 1); }
                else seen[key] = 1;
                keys.Add(key);
            }
            foreach (var row in r.Rows)
            {
                w.WriteStartObject();
                for (var i = 0; i < keys.Count; i++)
                {
                    w.WritePropertyName(keys[i]);
                    switch (i < row.Length ? row[i] : null)
                    {
                        case null: w.WriteNullValue(); break;
                        case string s: w.WriteStringValue(s); break;
                        case bool b: w.WriteBooleanValue(b); break;
                        case long l: w.WriteNumberValue(l); break;
                        case int n: w.WriteNumberValue(n); break;
                        case short sh: w.WriteNumberValue(sh); break;
                        case byte by: w.WriteNumberValue(by); break;
                        case double d: w.WriteNumberValue(d); break;
                        case float f: w.WriteNumberValue(f); break;
                        case decimal m: w.WriteNumberValue(m); break;
                        case DateTime dt: w.WriteStringValue(dt.ToString("o", CultureInfo.InvariantCulture)); break;
                        case DateTimeOffset dto: w.WriteStringValue(dto.ToString("o", CultureInfo.InvariantCulture)); break;
                        case byte[] bytes: w.WriteStringValue(Convert.ToBase64String(bytes)); break;
                        case var other: w.WriteStringValue(FormatCell(other)); break;
                    }
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// Parses CSV text into rows of fields. Handles quoted fields (commas/newlines inside),
    /// doubled-quote escapes, CRLF or LF lines, and a leading BOM. A trailing final newline
    /// does not produce a phantom empty row.
    /// </summary>
    public static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(text)) return rows;
        var i = text[0] == '\uFEFF' ? 1 : 0;
        var field = new StringBuilder();
        var row = new List<string>();
        var inQuotes = false;
        var recordStarted = false;
        void EndField() { row.Add(field.ToString()); field.Clear(); }
        void EndRow() { EndField(); rows.Add(row); row = []; recordStarted = false; }
        for (; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(ch);
                continue;
            }
            switch (ch)
            {
                case '"':
                    if (field.Length == 0) { inQuotes = true; recordStarted = true; }
                    else field.Append(ch);
                    break;
                case ',':
                    recordStarted = true;
                    EndField();
                    break;
                case '\r':
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    if (recordStarted || row.Count > 0 || field.Length > 0) EndRow();
                    break;
                case '\n':
                    if (recordStarted || row.Count > 0 || field.Length > 0) EndRow();
                    break;
                default:
                    field.Append(ch);
                    recordStarted = true;
                    break;
            }
        }
        if (inQuotes) { /* unterminated quote: keep whatever was read */ }
        if (recordStarted || row.Count > 0 || field.Length > 0) EndRow();
        return rows;
    }

    /// <summary>Parses a JSON array of flat objects into rows keyed by property name (values as invariant text).</summary>
    public static List<Dictionary<string, string>> ParseJson(string text)
    {
        var rows = new List<Dictionary<string, string>>();
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new FormatException("ملف JSON يجب أن يحتوي على مصفوفة من الكائنات.");
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
                throw new FormatException("كل عنصر في المصفوفة يجب أن يكون كائناً.");
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in el.EnumerateObject())
            {
                row[prop.Name] = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString() ?? "",
                    JsonValueKind.Number => prop.Value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Null => "",
                    _ => prop.Value.GetRawText()
                };
            }
            rows.Add(row);
        }
        return rows;
    }
}
