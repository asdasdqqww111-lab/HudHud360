using System.Text;
using ClosedXML.Excel;
using HudHud360.Core.Common;

namespace HudHud360.Reporting.Import;

public sealed class TabularFile
{
    public string FileName { get; init; } = "";
    public List<string> Headers { get; init; } = [];
    public List<string?[]> Rows { get; init; } = [];
    public List<string> Sheets { get; init; } = [];
}

/// <summary>Reads CSV (auto delimiter, UTF-8/UTF-16/Windows-1256) and XLSX files into a header + rows table.</summary>
public static class TabularReader
{
    public const int MaxRows = 200_000;

    static TabularReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static TabularFile Read(string path, string? sheet = null, int maxRows = MaxRows, int? headerRow = null)
    {
        if (!File.Exists(path)) throw new HudHudException(ErrorCategory.NotFound, "الملف غير موجود.");
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".csv" or ".txt" => ReadCsv(path, maxRows),
            ".xlsx" or ".xlsm" => ReadXlsx(path, sheet, maxRows, headerRow),
            _ => throw new HudHudException(ErrorCategory.Validation, "صيغة الملف غير مدعومة. الصيغ المدعومة: CSV و XLSX.")
        };
    }

    private static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1256).GetString(bytes); }
    }

    public static TabularFile ReadCsv(string path, int maxRows = MaxRows)
    {
        var text = DecodeText(File.ReadAllBytes(path));
        var firstLine = text.Split('\n', 2)[0];
        var delimiter = new[] { ',', ';', '\t', '|' }.OrderByDescending(d => firstLine.Count(c => c == d)).First();
        var records = ParseCsv(text, delimiter, maxRows + 1);
        if (records.Count == 0) throw new HudHudException(ErrorCategory.Validation, "الملف فارغ.");
        var headers = Headers(records[0]);
        var rows = records.Skip(1).Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).Select(r => Pad(r, headers.Count)).ToList();
        return new TabularFile { FileName = Path.GetFileName(path), Headers = headers, Rows = rows };
    }

    public static List<string[]> ParseCsv(string text, char delimiter, int maxRecords = int.MaxValue)
    {
        var result = new List<string[]>();
        var field = new StringBuilder();
        var record = new List<string>();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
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
            if (ch == '"' && field.Length == 0) inQuotes = true;
            else if (ch == delimiter) { record.Add(field.ToString()); field.Clear(); }
            else if (ch == '\r') { }
            else if (ch == '\n')
            {
                record.Add(field.ToString()); field.Clear();
                result.Add([.. record]); record.Clear();
                if (result.Count >= maxRecords) return result;
            }
            else field.Append(ch);
        }
        if (field.Length > 0 || record.Count > 0) { record.Add(field.ToString()); result.Add([.. record]); }
        return result;
    }

    /// <summary>Lists worksheet names without reading data (wizard step 1). CSV files yield an empty list.</summary>
    public static List<string> ListSheets(string path)
    {
        if (!File.Exists(path)) throw new HudHudException(ErrorCategory.NotFound, "الملف غير موجود.");
        if (Path.GetExtension(path).ToLowerInvariant() is not (".xlsx" or ".xlsm")) return [];
        using var wb = new XLWorkbook(path);
        return wb.Worksheets.Select(w => w.Name).ToList();
    }

    public static TabularFile ReadXlsx(string path, string? sheet, int maxRows = MaxRows, int? headerRow = null)
    {
        using var wb = new XLWorkbook(path);
        var names = wb.Worksheets.Select(w => w.Name).ToList();
        var ws = sheet is null ? wb.Worksheets.First() : wb.Worksheets.FirstOrDefault(w => w.Name == sheet) ?? throw new HudHudException(ErrorCategory.NotFound, $"الورقة «{sheet}» غير موجودة.");
        IXLRange? range = null;
        if (sheet is null && wb.DefinedNames.TryGetValue(XlsxRenderer.DataRangeName, out var dn) && dn.Ranges.FirstOrDefault() is { } marked)
        {
            range = marked; ws = marked.Worksheet;
        }
        range ??= ws.RangeUsed();
        if (range is null) throw new HudHudException(ErrorCategory.Validation, "ورقة العمل فارغة.");
        var first = range.FirstRow().RowNumber(); var last = range.LastRow().RowNumber();
        var c1 = range.FirstColumn().ColumnNumber(); var c2 = range.LastColumn().ColumnNumber();
        first = headerRow is { } hr && hr >= first && hr <= last ? hr : DetectHeaderRow(ws, first, last, c1, c2);
        var headers = Headers(Enumerable.Range(c1, c2 - c1 + 1).Select(c => ws.Cell(first, c).GetFormattedString()).ToArray());
        var rows = new List<string?[]>();
        for (var r = first + 1; r <= last && rows.Count < maxRows; r++)
        {
            var vals = new string?[headers.Count];
            var any = false;
            for (var c = c1; c <= c2; c++)
            {
                var cell = ws.Cell(r, c);
                string? v = cell.IsEmpty() ? null
                    : cell.DataType == XLDataType.DateTime ? cell.GetDateTime().ToString(cell.GetDateTime().TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss")
                    : cell.DataType == XLDataType.Number ? cell.GetDouble().ToString(global::System.Globalization.CultureInfo.InvariantCulture)
                    : cell.DataType == XLDataType.Boolean ? (cell.GetBoolean() ? "true" : "false")
                    : cell.GetFormattedString();
                vals[c - c1] = v; any |= !string.IsNullOrWhiteSpace(v);
            }
            if (any) rows.Add(vals);
        }
        return new TabularFile { FileName = Path.GetFileName(path), Headers = headers, Rows = rows, Sheets = names };
    }

    /// <summary>Skips leading title rows: the header is the first of the top 10 rows having the most filled cells.</summary>
    private static int DetectHeaderRow(IXLWorksheet ws, int first, int last, int c1, int c2)
    {
        int Filled(int r) => Enumerable.Range(c1, c2 - c1 + 1).Count(c => !ws.Cell(r, c).IsEmpty());
        var scan = Enumerable.Range(first, Math.Min(10, last - first + 1)).Select(r => (Row: r, Count: Filled(r))).ToList();
        var max = scan.Max(x => x.Count);
        return max <= 1 ? first : scan.First(x => x.Count >= Math.Max(2, (int)Math.Ceiling(max * 0.8))).Row;
    }

    private static List<string> Headers(string[] raw)
    {
        var used = new HashSet<string>();
        var list = new List<string>();
        for (var i = 0; i < raw.Length; i++)
        {
            var h = string.IsNullOrWhiteSpace(raw[i]) ? $"عمود {i + 1}" : raw[i].Trim();
            var u = h; var n = 2;
            while (!used.Add(u)) u = $"{h} ({n++})";
            list.Add(u);
        }
        return list;
    }

    private static string?[] Pad(string[] r, int n)
    {
        var a = new string?[n];
        for (var i = 0; i < n && i < r.Length; i++) a[i] = r[i];
        return a;
    }
}
