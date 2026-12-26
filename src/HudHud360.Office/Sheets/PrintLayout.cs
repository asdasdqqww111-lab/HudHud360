namespace HudHud360.Office.Sheets;

/// <summary>One printed page: the sheet rows/columns it shows (repeat rows are listed separately and drawn first).</summary>
public sealed record PrintPage(int Number, IReadOnlyList<int> RepeatRows, IReadOnlyList<int> Rows, IReadOnlyList<int> Cols);

public sealed class PrintPlan
{
    public required double PageWidthPt { get; init; }
    public required double PageHeightPt { get; init; }
    /// <summary>Printable content box (points, from the page's top-left).</summary>
    public required double ContentLeft { get; init; }
    public required double ContentTop { get; init; }
    public required double ContentWidth { get; init; }
    public required double ContentHeight { get; init; }
    /// <summary>Scale applied to cell sizes (&lt; 1 when "fit to width" shrinks the sheet).</summary>
    public required double Scale { get; init; }
    public required CellRange Area { get; init; }
    public List<PrintPage> Pages { get; } = [];
    public bool Truncated { get; set; }
}

/// <summary>
/// Pagination of a sheet for printing/PDF, independent of the UI toolkit (unit-testable).
/// Units: points (1/72 inch). Column widths are stored in character units (≈ 7 px = 5.25 pt each); row heights in points.
/// Order: down, then across (like Excel's default).
/// </summary>
public static class PrintLayout
{
    public const double DefaultColWidthPt = 67.5;   // 90 px
    public const double DefaultRowHeightPt = 18;    // 24 px
    public const double HeaderFooterReservePt = 22;
    public const int MaxPages = 2000;

    public static (double W, double H) PaperSize(string paper, bool landscape)
    {
        var (w, h) = paper switch
        {
            "A3" => (841.89, 1190.55), "A5" => (419.53, 595.28), "Letter" => (612.0, 792.0), "Legal" => (612.0, 1008.0),
            _ => (595.28, 841.89)
        };
        return landscape ? (h, w) : (w, h);
    }

    public static double ColWidthPt(Sheet s, int c) => s.ColumnWidths.TryGetValue(c, out var w) ? w * 7 * 0.75 : DefaultColWidthPt;
    public static double RowHeightPt(Sheet s, int r) => s.RowHeights.TryGetValue(r, out var h) ? h : DefaultRowHeightPt;

    /// <summary>The area that will be printed: the print area if set, else the used range (including merges).</summary>
    public static CellRange? DefaultArea(Sheet s)
    {
        if (s.PageSetup.PrintArea is { } a) return a;
        if (!s.UsedCells.Any()) return null;
        int bottom = s.UsedRows - 1, right = s.UsedCols - 1;
        foreach (var m in s.Merges) { bottom = Math.Max(bottom, m.Bottom); right = Math.Max(right, m.Right); }
        return new CellRange(0, 0, bottom, right);
    }

    public static PrintPlan Paginate(Sheet s)
    {
        var p = s.PageSetup;
        var (pw, ph) = PaperSize(p.Paper, p.Landscape);
        const double mm = 72 / 25.4;
        var left = Math.Max(0, p.MarginLeftMm) * mm; var right = Math.Max(0, p.MarginRightMm) * mm;
        var top = Math.Max(0, p.MarginTopMm) * mm; var bottom = Math.Max(0, p.MarginBottomMm) * mm;
        var hasHeader = !string.IsNullOrWhiteSpace(p.Header);
        var hasFooter = !string.IsNullOrWhiteSpace(p.Footer) || p.PageNumbers;
        var contentTop = top + (hasHeader ? HeaderFooterReservePt : 0);
        var contentW = Math.Max(72, pw - left - right);
        var contentH = Math.Max(72, ph - top - bottom - (hasHeader ? HeaderFooterReservePt : 0) - (hasFooter ? HeaderFooterReservePt : 0));

        var area = DefaultArea(s) ?? new CellRange(0, 0, 0, 0);
        var cols = Enumerable.Range(area.Left, area.Cols).Where(s.IsColVisible).ToList();
        var repeat = Enumerable.Range(0, Math.Clamp(p.RepeatRows, 0, 50)).Where(s.IsRowVisible).ToList();
        var rows = Enumerable.Range(area.Top, area.Rows).Where(r => s.IsRowVisible(r) && !repeat.Contains(r)).ToList();

        var totalW = cols.Sum(c => ColWidthPt(s, c));
        var scale = p.FitToWidth && totalW > contentW ? Math.Max(0.1, contentW / totalW) : 1.0;
        var plan = new PrintPlan
        {
            PageWidthPt = pw, PageHeightPt = ph, ContentLeft = left, ContentTop = contentTop, ContentWidth = contentW, ContentHeight = contentH,
            Scale = scale, Area = area
        };

        // column bands
        var bands = new List<List<int>>();
        var cur = new List<int>(); double w = 0;
        foreach (var c in cols)
        {
            var cw = ColWidthPt(s, c) * scale;
            if (cur.Count > 0 && w + cw > contentW + 0.01) { bands.Add(cur); cur = []; w = 0; }
            cur.Add(c); w += cw;
        }
        if (cur.Count > 0 || bands.Count == 0) bands.Add(cur);

        // row chunks (repeat rows take space on every page)
        var repeatH = repeat.Sum(r => RowHeightPt(s, r)) * scale;
        if (repeatH > contentH / 2) { repeat.Clear(); repeatH = 0; }
        var chunks = new List<List<int>>();
        var chunk = new List<int>(); double h = 0;
        foreach (var r in rows)
        {
            var rh = RowHeightPt(s, r) * scale;
            if (chunk.Count > 0 && repeatH + h + rh > contentH + 0.01) { chunks.Add(chunk); chunk = []; h = 0; }
            chunk.Add(r); h += rh;
        }
        if (chunk.Count > 0 || chunks.Count == 0) chunks.Add(chunk);

        var n = 0;
        foreach (var band in bands)
            foreach (var ch in chunks)
            {
                if (n >= MaxPages) { plan.Truncated = true; return plan; }
                plan.Pages.Add(new PrintPage(++n, repeat, ch, band));
            }
        return plan;
    }

    /// <summary>Header/footer text with "&amp;[Page]" / "&amp;[Pages]" placeholders replaced.</summary>
    public static string Expand(string? text, int page, int pages) =>
        (text ?? "").Replace("&[Page]", page.ToString(), StringComparison.OrdinalIgnoreCase).Replace("&[Pages]", pages.ToString(), StringComparison.OrdinalIgnoreCase);
}
