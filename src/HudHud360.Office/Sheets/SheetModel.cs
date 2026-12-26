using System.Text.Json;
using System.Text.Json.Serialization;
using HudHud360.Office.Formulas;

namespace HudHud360.Office.Sheets;

/// <summary>Rectangular zero-based cell range (inclusive). Serialized as "A1:C5".</summary>
[JsonConverter(typeof(CellRangeJsonConverter))]
public readonly record struct CellRange(int Top, int Left, int Bottom, int Right)
{
    public static CellRange Of(CellRef a, CellRef b) => new(Math.Min(a.Row, b.Row), Math.Min(a.Col, b.Col), Math.Max(a.Row, b.Row), Math.Max(a.Col, b.Col));
    public static CellRange Single(CellRef r) => new(r.Row, r.Col, r.Row, r.Col);

    public static bool TryParse(string? text, out CellRange range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split(':');
        if (parts.Length > 2 || !CellRef.TryParse(parts[0], out var a)) return false;
        var b = a;
        if (parts.Length == 2 && !CellRef.TryParse(parts[1], out b)) return false;
        range = Of(a, b);
        return true;
    }

    public static CellRange Parse(string text) => TryParse(text, out var r) ? r : throw new FormatException("نطاق غير صالح: " + text);

    public int Rows => Bottom - Top + 1;
    public int Cols => Right - Left + 1;
    public long Count => (long)Rows * Cols;
    public CellRef TopLeft => new(Top, Left);
    public bool IsSingleCell => Top == Bottom && Left == Right;
    public bool Contains(CellRef r) => r.Row >= Top && r.Row <= Bottom && r.Col >= Left && r.Col <= Right;
    public bool Intersects(CellRange o) => o.Top <= Bottom && o.Bottom >= Top && o.Left <= Right && o.Right >= Left;

    public IEnumerable<CellRef> Cells()
    {
        for (var r = Top; r <= Bottom; r++) for (var c = Left; c <= Right; c++) yield return new CellRef(r, c);
    }

    public override string ToString() => IsSingleCell ? TopLeft.ToString() : $"{TopLeft}:{new CellRef(Bottom, Right)}";
}

public sealed class CellRangeJsonConverter : JsonConverter<CellRange>
{
    public override CellRange Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        CellRange.TryParse(reader.GetString(), out var r) ? r : throw new JsonException("نطاق غير صالح.");
    public override void Write(Utf8JsonWriter writer, CellRange value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}

// ------------------------------------------------------------------ conditional formatting
public enum CfKind { GreaterThan, LessThan, Between, EqualTo, NotEqualTo, TextContains, Blank, NotBlank, Duplicate, Unique, AboveAverage, BelowAverage, Top, Bottom }

/// <summary>Conditional format over a range; the first matching rule (in list order) wins.</summary>
public sealed class ConditionalRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public CellRange Range { get; set; }
    public CfKind Kind { get; set; }
    public string? Value1 { get; set; }
    public string? Value2 { get; set; }
    public string? Fill { get; set; }
    public string? Color { get; set; }
    public bool Bold { get; set; }

    public static readonly IReadOnlyDictionary<CfKind, string> ArabicNames = new Dictionary<CfKind, string>
    {
        [CfKind.GreaterThan] = "أكبر من", [CfKind.LessThan] = "أصغر من", [CfKind.Between] = "بين قيمتين", [CfKind.EqualTo] = "يساوي",
        [CfKind.NotEqualTo] = "لا يساوي", [CfKind.TextContains] = "النص يحتوي", [CfKind.Blank] = "فارغة", [CfKind.NotBlank] = "غير فارغة",
        [CfKind.Duplicate] = "قيم مكررة", [CfKind.Unique] = "قيم فريدة", [CfKind.AboveAverage] = "أعلى من المتوسط", [CfKind.BelowAverage] = "أقل من المتوسط",
        [CfKind.Top] = "أعلى N قيمة", [CfKind.Bottom] = "أدنى N قيمة"
    };
}

// ------------------------------------------------------------------ data validation
public enum ValidationKind { List, WholeNumber, Decimal, Date, TextLength }

public sealed class ValidationRule
{
    public CellRange Range { get; set; }
    public ValidationKind Kind { get; set; }
    public List<string> Items { get; set; } = [];
    public double? Min { get; set; }
    public double? Max { get; set; }
    public bool AllowBlank { get; set; } = true;
    /// <summary>Error shown when the input is rejected; empty = generated description.</summary>
    public string? Message { get; set; }

    public static readonly IReadOnlyDictionary<ValidationKind, string> ArabicNames = new Dictionary<ValidationKind, string>
    {
        [ValidationKind.List] = "قائمة قيم", [ValidationKind.WholeNumber] = "عدد صحيح", [ValidationKind.Decimal] = "رقم عشري",
        [ValidationKind.Date] = "تاريخ", [ValidationKind.TextLength] = "طول النص"
    };
}

// ------------------------------------------------------------------ auto filter
/// <summary>Op: "=", "<>", ">", "<", ">=", "<=", "contains", "blank", "nonblank". Values: allowed display texts ("" = blank).</summary>
public sealed class FilterCriterion
{
    public List<string>? Values { get; set; }
    public string? Op { get; set; }
    public string? Value { get; set; }
}

public sealed class SheetFilter
{
    /// <summary>First row is the header row.</summary>
    public CellRange Range { get; set; }
    /// <summary>Key: absolute column index.</summary>
    public Dictionary<int, FilterCriterion> Columns { get; set; } = [];
}

// ------------------------------------------------------------------ charts
public enum ChartKind { Column, Bar, Line, Area, Pie, Scatter }

public sealed class ChartDef
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ChartKind Kind { get; set; }
    public CellRange Data { get; set; }
    public string? Title { get; set; }
    /// <summary>First row holds series names.</summary>
    public bool HasHeader { get; set; } = true;
    /// <summary>Default: each column after the first is a series and the first column holds categories.</summary>
    public bool SeriesInRows { get; set; }
    public int AnchorRow { get; set; }
    public int AnchorCol { get; set; }
    public double Width { get; set; } = 480;
    public double Height { get; set; } = 300;

    public static readonly IReadOnlyDictionary<ChartKind, string> ArabicNames = new Dictionary<ChartKind, string>
    {
        [ChartKind.Column] = "أعمدة", [ChartKind.Bar] = "أشرطة أفقية", [ChartKind.Line] = "خطي", [ChartKind.Area] = "مساحي",
        [ChartKind.Pie] = "دائري", [ChartKind.Scatter] = "مبعثر"
    };
}

public sealed record ChartSeries(string Name, double?[] Values);

public sealed class ChartData
{
    public List<string> Categories { get; } = [];
    public List<ChartSeries> Series { get; } = [];
    public bool Truncated { get; set; }
    public const int MaxPoints = 10_000;
}

// ------------------------------------------------------------------ pivot tables
public enum PivotAgg { Sum, Count, Average, Min, Max }

public sealed class PivotDef
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceSheet { get; set; } = "";
    /// <summary>First row is the header row (field names).</summary>
    public CellRange Source { get; set; }
    public string RowField { get; set; } = "";
    public string? ColumnField { get; set; }
    public string ValueField { get; set; } = "";
    public PivotAgg Aggregate { get; set; } = PivotAgg.Sum;
    public string TargetSheet { get; set; } = "";
    public int TargetRow { get; set; }
    public int TargetCol { get; set; }
    /// <summary>Area written by the last refresh (cleared before the next one).</summary>
    public CellRange? LastOutput { get; set; }

    public static readonly IReadOnlyDictionary<PivotAgg, string> ArabicNames = new Dictionary<PivotAgg, string>
    {
        [PivotAgg.Sum] = "مجموع", [PivotAgg.Count] = "عدد", [PivotAgg.Average] = "متوسط", [PivotAgg.Min] = "أدنى", [PivotAgg.Max] = "أعلى"
    };
}

public sealed class PivotResult
{
    public List<string> RowKeys { get; } = [];
    public List<string> ColumnKeys { get; } = [];
    public required double?[,] Values { get; init; }
    public required double?[] RowTotals { get; init; }
    public required double?[] ColumnTotals { get; init; }
    public double? GrandTotal { get; set; }
}

// ------------------------------------------------------------------ page setup & protection
public sealed class PageSetup
{
    public bool Landscape { get; set; }
    /// <summary>"A4" | "A3" | "A5" | "Letter" | "Legal".</summary>
    public string Paper { get; set; } = "A4";
    public double MarginTopMm { get; set; } = 15;
    public double MarginBottomMm { get; set; } = 15;
    public double MarginLeftMm { get; set; } = 12;
    public double MarginRightMm { get; set; } = 12;
    /// <summary>Scale columns down so the printed width fits one page.</summary>
    public bool FitToWidth { get; set; } = true;
    public CellRange? PrintArea { get; set; }
    /// <summary>Number of top rows repeated on every printed page.</summary>
    public int RepeatRows { get; set; }
    public bool Gridlines { get; set; } = true;
    public string? Header { get; set; }
    public string? Footer { get; set; }
    public bool PageNumbers { get; set; } = true;
}

/// <summary>
/// Sheet protection prevents accidental edits of locked cells (cells are locked unless their style says Unlocked).
/// Like in Excel this is an editing guard, not encryption: the file content itself is not protected.
/// </summary>
public sealed class SheetProtection
{
    public bool IsProtected { get; set; }
    public string? PasswordHash { get; set; }
    public string? Salt { get; set; }
    public bool AllowFormatting { get; set; }
    public bool AllowSortFilter { get; set; }
}

public sealed class SheetProtectedException(string message) : InvalidOperationException(message);
public sealed class CellValidationException(string message) : ArgumentException(message);
public sealed class MergeDataLossException(int cells) : InvalidOperationException($"الدمج سيحذف محتوى {cells} خلية ويبقي محتوى الخلية الأولى فقط.")
{
    public int Cells { get; } = cells;
}

public sealed record SortKey(int Col, bool Ascending = true);
public sealed record FindOptions(bool MatchCase = false, bool WholeCell = false, bool InFormulas = true, bool AllSheets = false);

/// <summary>Result of an import/export: what was kept and what could not be converted (never dropped silently).</summary>
public sealed class CompatibilityReport
{
    public List<string> Supported { get; } = [];
    public List<string> Warnings { get; } = [];
    public bool HasWarnings => Warnings.Count > 0;

    public string ToText()
    {
        var sb = new global::System.Text.StringBuilder();
        if (Supported.Count > 0) { sb.AppendLine("تم نقله:"); foreach (var s in Supported) sb.AppendLine("  ✔ " + s); }
        if (Warnings.Count > 0) { sb.AppendLine("تحذيرات (لم يُنقل أو نُقل جزئياً):"); foreach (var w in Warnings) sb.AppendLine("  ⚠ " + w); }
        if (sb.Length == 0) sb.AppendLine("لا توجد ملاحظات.");
        return sb.ToString();
    }
}
