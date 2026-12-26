using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Core.Validation;
using HudHud360.Domain.Data;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines;
using HudHud360.Security;

namespace HudHud360.Reporting.Layout;

public enum OutputPurpose { Preview, Print, Pdf, Xlsx, Csv }

public sealed class GenerateRequest
{
    public required ReportDesignDoc Design { get; init; }
    public OutputPurpose Purpose { get; init; } = OutputPurpose.Preview;
    public Dictionary<string, string?> Parameters { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Ad-hoc filter typed by the user at run time (needs the Filter right; may not touch hidden fields).</summary>
    public ConditionNode? ExtraFilter { get; init; }
    public int MaxPages { get; init; } = 20_000;
}

public sealed class CsvOptions
{
    /// <summary>"utf-8-bom" (default, Excel-friendly), "utf-8", "utf-16" or "windows-1256" (Arabic ANSI).</summary>
    public string Encoding { get; set; } = "utf-8-bom";
    public char Delimiter { get; set; } = ',';
    public bool IncludeHeader { get; set; } = true;

    public Encoding Resolve() => Encoding.ToLowerInvariant() switch
    {
        "utf-8" => new UTF8Encoding(false),
        "utf-16" => new UnicodeEncoding(false, true),
        "windows-1256" => CodePage(1256),
        _ => new UTF8Encoding(true)
    };

    private static Encoding CodePage(int cp)
    {
        global::System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return global::System.Text.Encoding.GetEncoding(cp, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
    }
}

/// <summary>
/// One entry point for every output of a report design. Permissions are enforced BEFORE any data is read:
/// design visibility, report run right, table View, then Print (print), Export (PDF/XLSX/CSV files) or Print-or-Export (preview).
/// Field/record rights are applied by <see cref="LayoutDataSource"/> while reading.
/// </summary>
public sealed class ReportGenerator(SystemServices sys, ReportLibrary library)
{
    public ReportLibrary Library => library;

    public void Authorize(UserSession s, ReportDesignDoc d, OutputPurpose purpose)
    {
        if (s.IsRevoked) throw s.Deny("الجلسة منتهية.");
        if (!library.CanView(s, d)) throw s.Deny($"لا تملك صلاحية فتح التصميم «{d.Name}».");
        if (d.Layout.Data.ReportId is { } rid && !s.CanRunReport(rid)) throw s.Deny("لا تملك صلاحية تشغيل هذا التقرير.");
        var tableId = d.Layout.Data.TableId;
        if (tableId is null) return; // design without data source: no record is read
        var t = sys.Records.Table(tableId);
        s.Demand(t.Id, TablePermission.View, t.ToString());
        switch (purpose)
        {
            case OutputPurpose.Print: s.Demand(t.Id, TablePermission.Print, t.ToString()); break;
            case OutputPurpose.Pdf or OutputPurpose.Xlsx or OutputPurpose.Csv: s.Demand(t.Id, TablePermission.Export, t.ToString()); break;
            default:
                if (!s.Can(t.Id, TablePermission.Print) && !s.Can(t.Id, TablePermission.Export)) throw s.Deny("معاينة التقرير تتطلب صلاحية الطباعة أو التصدير.");
                break;
        }
    }

    public RunContext Context(UserSession s, ReportDesignDoc d, IReadOnlyDictionary<string, string?>? parameters = null, bool design = false)
    {
        var f = d.Layout.Formats;
        return new RunContext
        {
            PrintedAt = DateTime.Now, DesignCreatedAt = d.CreatedAt, DesignUpdatedAt = d.UpdatedAt, UserName = s.UserName, UserFullName = s.User.ToString(),
            Organization = library.Organization(), SystemName = sys.Context.Info.Name, DesignName = d.Name, ReportTitle = d.Layout.Title, ReportSubtitle = d.Layout.Subtitle,
            Branch = s.User.Attributes.FirstOrDefault(kv => kv.Key is "Branch" or "branch" or "الفرع").Value ?? "",
            Parameters = parameters is null ? new(StringComparer.OrdinalIgnoreCase) : new(parameters, StringComparer.OrdinalIgnoreCase),
            Formats = f, Pagination = d.Layout.Pagination, DesignMode = design,
            Display = DisplayOptions.From(f.DateFormat, f.NumberCulture == "ar" ? "ar-EG" : f.NumberCulture == "en" ? "en-US" : f.NumberCulture, f.Language, f.Direction != TextDirection.LeftToRight)
        };
    }

    private LayoutDataSource? Source(UserSession s, GenerateRequest r, RunContext run)
    {
        if (r.Design.Layout.Data.TableId is null) return null;
        var src = new LayoutDataSource(sys, s, r.Design.Layout, r.Design.Scope, r.Parameters, r.ExtraFilter) { Run = run };
        var desc = new List<string>();
        var filter = ReportDataBuilder.Combine(src.Filter, src.UserFilter);
        if (filter is not null && !filter.IsEmptyGroup) desc.Add(ConditionEvaluator.Describe(filter, n => src.Table.Field(n)?.DisplayName ?? n));
        run.FilterDescription = desc.Count == 0 ? null : string.Join(" و ", desc);
        return src;
    }

    /// <summary>Lays out the report with real data (permission-checked, cancellable, with progress).</summary>
    public LayoutResult Layout(UserSession s, GenerateRequest r, CancellationToken ct = default, Action<ReportProgress>? progress = null, ITextMeasurer? measurer = null)
    {
        Authorize(s, r.Design, r.Purpose);
        var run = Context(s, r.Design, r.Parameters);
        var src = Source(s, r, run);
        LayoutResult Work(ITextMeasurer m) => new LayoutEngine(r.Design.Layout, m, run, src, library.Images(), ct, progress) { MaxPages = r.MaxPages }.Paginate();
        var result = measurer is null ? QuestPdfMeasurer.Run(Work) : Work(measurer);
        foreach (var w in LayoutValidator.Warnings(r.Design.Layout, src?.Table)) result.Warn(w.Kind, w.Message, w.Page, w.ElementId);
        Audit(s, r, result.RowCount, src?.Table);
        return result;
    }

    /// <summary>Design canvas render: field placeholders only, no record is read.</summary>
    public LayoutResult DesignView(UserSession s, ReportDesignDoc d, ITextMeasurer? measurer = null)
    {
        if (!library.CanView(s, d) && !library.CanEdit(s, d)) throw s.Deny("لا تملك صلاحية فتح هذا التصميم.");
        var run = Context(s, d, design: true);
        LayoutDataSource? src = null;
        if (d.Layout.Data.TableId is { } tid && sys.Context.Design.Table(tid) is not null && s.Can(tid, TablePermission.View))
            src = new LayoutDataSource(sys, s, d.Layout, d.Scope, null, null) { Run = run };
        LayoutResult Work(ITextMeasurer m) => new LayoutEngine(d.Layout, m, run, src, library.Images()).DesignPage();
        var result = measurer is null ? QuestPdfMeasurer.Run(Work) : Work(measurer);
        foreach (var w in LayoutValidator.Warnings(d.Layout, src?.Table)) result.Warn(w.Kind, w.Message, w.Page, w.ElementId);
        return result;
    }

    private void Audit(UserSession s, GenerateRequest r, long rows, TableDef? t)
    {
        var op = r.Purpose switch { OutputPurpose.Print => "طباعة تقرير", OutputPurpose.Preview => "تشغيل تقرير", _ => "تصدير تقرير" };
        sys.Audit.Write(s, op, t?.Id, t?.Name, newValues: new { Design = r.Design.Name, Scope = r.Design.Scope.ToString(), Output = r.Purpose.ToString(), Rows = rows }, source: "التقارير");
    }

    /// <summary>Writes PDF / XLSX / CSV. The file is written to a temporary name first and moved into place only when complete.</summary>
    public string Export(UserSession s, GenerateRequest r, string path, CsvOptions? csv = null, CancellationToken ct = default, Action<ReportProgress>? progress = null)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = Path.Combine(Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full) + ".part" + Path.GetExtension(full));
        try
        {
            switch (r.Purpose)
            {
                case OutputPurpose.Pdf:
                {
                    var result = Layout(s, r, ct, progress);
                    using (var fs = File.Create(tmp)) PageRenderer.Pdf(result, fs, r.Design.Layout.Title);
                    break;
                }
                case OutputPurpose.Xlsx:
                case OutputPurpose.Csv:
                {
                    Authorize(s, r.Design, r.Purpose);
                    var run = Context(s, r.Design, r.Parameters);
                    var src = Source(s, r, run) ?? throw new HudHudException(ErrorCategory.Validation, "التصميم بلا مصدر بيانات: لا يوجد ما يُصدَّر إلى جدول.");
                    long rows = r.Purpose == OutputPurpose.Xlsx
                        ? TabularExport.Xlsx(src, r.Design.Layout, run, tmp, ct, progress)
                        : TabularExport.Csv(src, r.Design.Layout, tmp, csv ?? new CsvOptions(), ct, progress);
                    Audit(s, r, rows, src.Table);
                    break;
                }
                default: throw new HudHudException(ErrorCategory.Validation, "استخدم مركز الطباعة للطباعة المباشرة.");
            }
            File.Move(tmp, full, overwrite: true);
            return full;
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { /* best effort */ }
            throw;
        }
    }

    /// <summary>
    /// Writes the PDF of an already previewed result (what you saw is exactly what is saved). Export rights are checked again
    /// against the current session before anything is written.
    /// </summary>
    public string ExportPdf(UserSession s, ReportDesignDoc d, LayoutResult result, string path, IEnumerable<int>? pages = null)
    {
        Authorize(s, d, OutputPurpose.Pdf);
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = Path.Combine(Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full) + ".part" + Path.GetExtension(full));
        try
        {
            using (var fs = File.Create(tmp)) PageRenderer.Pdf(result, fs, d.Layout.Title, pages);
            File.Move(tmp, full, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { /* best effort */ }
            throw;
        }
        AuditOutput(s, d, OutputPurpose.Pdf, result.RowCount, full);
        return full;
    }

    /// <summary>Audit entry for outputs produced outside this class (Windows printing in the app).</summary>
    public void AuditOutput(UserSession s, ReportDesignDoc d, OutputPurpose purpose, long rows, string? detail = null)
    {
        var t = d.Layout.Data.TableId is { } id ? sys.Context.Design.Table(id) : null;
        var op = purpose switch { OutputPurpose.Print => "طباعة تقرير", OutputPurpose.Preview => "تشغيل تقرير", _ => "تصدير تقرير" };
        sys.Audit.Write(s, op, t?.Id, t?.Name, newValues: new { Design = d.Name, Scope = d.Scope.ToString(), Output = purpose.ToString(), Rows = rows, Detail = detail }, source: "التقارير");
    }

    /// <summary>Safe, custom file name from a pattern: {name} {title} {date} {time} {user}. Invalid characters are replaced.</summary>
    public static string FileName(string? pattern, ReportDesignDoc d, string user, string ext)
    {
        var now = DateTime.Now;
        var s = string.IsNullOrWhiteSpace(pattern) ? "{name}_{date}_{time}" : pattern!;
        s = s.Replace("{name}", d.Name).Replace("{title}", d.Layout.Title).Replace("{date}", now.ToString("yyyyMMdd", CultureInfo.InvariantCulture))
             .Replace("{time}", now.ToString("HHmmss", CultureInfo.InvariantCulture)).Replace("{user}", user);
        foreach (var ch in Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|'])) s = s.Replace(ch, '_');
        s = s.Trim().TrimEnd('.');
        if (s.Length == 0) s = "report";
        if (s.Length > 120) s = s[..120];
        return s + "." + ext.TrimStart('.');
    }
}

/// <summary>XLSX keeps data and formatting (no visual-fidelity claim: free placement is not reproducible in a grid); CSV is data only.</summary>
public static class TabularExport
{
    private static List<(string Path, string Header, int Index, TableColumnSpec? Spec)> Columns(LayoutDataSource src, ReportLayout l)
    {
        var table = l.Bands.Where(b => b.Visible && b.Kind == BandKind.Detail).SelectMany(b => b.Elements).FirstOrDefault(e => e.Kind == ElementKind.Table && e.Table?.Source != TableSource.GroupSummary)
                    ?? l.AllElements.FirstOrDefault(e => e.Kind == ElementKind.Table && e.Table?.Source != TableSource.GroupSummary);
        var list = new List<(string, string, int, TableColumnSpec?)>();
        if (table?.Table is { } ts)
        {
            foreach (var c in ts.Columns.Where(c => c.Visible))
                if (src.IndexOf(c.Path) is var i and >= 0 && src.Columns[i].Allowed) list.Add((c.Path, c.Header ?? src.Columns[i].Header, i, c));
        }
        else
        {
            foreach (var (c, i) in src.Columns.Select((c, i) => (c, i)).Where(x => x.c.Allowed && !x.c.IsImage)) list.Add((c.Path, c.Header, i, null));
        }
        if (list.Count == 0) throw new HudHudException(ErrorCategory.Validation, "لا توجد أعمدة مسموحة للتصدير.");
        return list;
    }

    public static long Csv(LayoutDataSource src, ReportLayout l, string path, CsvOptions o, CancellationToken ct, Action<ReportProgress>? progress)
    {
        if (o.Delimiter is not (',' or ';' or '\t' or '|')) throw new HudHudException(ErrorCategory.Validation, "الفاصل غير مدعوم (فاصلة، فاصلة منقوطة، جدولة، أو |).");
        var cols = Columns(src, l);
        long n = 0;
        using var w = new StreamWriter(path, false, o.Resolve());
        var d = o.Delimiter.ToString();
        if (o.IncludeHeader) w.WriteLine(string.Join(d, cols.Select(c => Escape(c.Header, o.Delimiter))));
        foreach (var row in src.Stream(ct, x => progress?.Invoke(new ReportProgress("تصدير CSV", x, 0))))
        {
            w.WriteLine(string.Join(d, cols.Select(c => src.Columns[c.Index].Numeric && Values.TryNumber(row.Raw[c.Index], out var num)
                ? num.ToString(CultureInfo.InvariantCulture) : Escape(row.Text[c.Index], o.Delimiter))));
            n++;
        }
        return n;
    }

    /// <summary>RFC 4180 quoting with formula-injection protection (=, +, -, @, tab, CR prefixed with ').</summary>
    public static string Escape(string? v, char delimiter)
    {
        v ??= "";
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !decimal.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out _)) v = "'" + v;
        return v.IndexOfAny([delimiter, '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    private static string ExcelDate(string fmt) => fmt.Replace("tt", "AM/PM").Replace("HH", "hh").Replace("'", "\"");

    public static long Xlsx(LayoutDataSource src, ReportLayout l, RunContext run, string path, CancellationToken ct, Action<ReportProgress>? progress)
    {
        var cols = Columns(src, l);
        using var wb = new XLWorkbook();
        var title = string.IsNullOrWhiteSpace(l.Title) ? src.Table.DisplayName : l.Title;
        var ws = wb.Worksheets.Add(SheetName(title));
        ws.RightToLeft = l.Formats.Direction != TextDirection.LeftToRight;
        var hdrBg = XLColor.FromHtml(ColorUtil.Hex(l.Theme.TableHeaderBackground, "#1E1F22")[..7]);
        var hdrFg = XLColor.FromHtml(ColorUtil.Hex(l.Theme.TableHeaderText, "#FFFFFF")[..7]);
        var alt = XLColor.FromHtml(ColorUtil.Hex(l.Theme.AlternateRow, "#F7F3E6")[..7]);
        var r = 1;
        ws.Cell(r, 1).Value = title; ws.Cell(r, 1).Style.Font.Bold = true; ws.Cell(r, 1).Style.Font.FontSize = 14; r++;
        if (!string.IsNullOrWhiteSpace(l.Subtitle)) { ws.Cell(r, 1).Value = l.Subtitle; r++; }
        ws.Cell(r, 1).Value = $"{run.SystemName} — طُبع: {SafeFormat.Date(run.PrintedAt, null, l.Formats)} {SafeFormat.Time(run.PrintedAt, l.Formats)} — {run.UserFullName}";
        ws.Cell(r, 1).Style.Font.FontColor = XLColor.Gray; r++;
        if (!string.IsNullOrWhiteSpace(run.FilterDescription)) { ws.Cell(r, 1).Value = "التصفية: " + run.FilterDescription; ws.Cell(r, 1).Style.Font.FontColor = XLColor.Gray; r++; }
        r++;
        var headerRow = r;
        for (var c = 0; c < cols.Count; c++)
        {
            var cell = ws.Cell(r, c + 1);
            cell.Value = cols[c].Header;
            cell.Style.Font.Bold = true; cell.Style.Font.FontColor = hdrFg; cell.Style.Fill.BackgroundColor = hdrBg;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }
        r++;
        var groupIdx = src.GroupPaths.Count > 0 ? src.IndexOf(src.GroupPaths[0]) : -1;
        var aggCols = cols.Select((c, i) => (c, i)).Where(x => x.c.Spec?.Aggregate is { } a && a != AggregateKind.None).ToList();
        string? currentKey = null;
        var groupAgg = new Aggregates();
        var total = new Aggregates();
        var numeric = cols.Where(c => src.Columns[c.Index].Numeric).Select(c => c.Path).ToList();
        long n = 0; var dataRow = 0;
        void Subtotal(string key)
        {
            if (aggCols.Count == 0) return;
            ws.Cell(r, 1).Value = "إجمالي " + key;
            foreach (var (c, i) in aggCols) if (groupAgg.Get(c.Spec!.Aggregate, c.Path) is { } v) ws.Cell(r, i + 1).Value = v;
            ws.Range(r, 1, r, cols.Count).Style.Font.Bold = true;
            ws.Range(r, 1, r, cols.Count).Style.Fill.BackgroundColor = XLColor.FromHtml("#F7F1DC");
            r++;
        }
        foreach (var row in src.Stream(ct, x => progress?.Invoke(new ReportProgress("تصدير Excel", x, 0))))
        {
            if (groupIdx >= 0)
            {
                var key = row.Text[groupIdx];
                if (currentKey is null || key != currentKey)
                {
                    if (currentKey is not null) Subtotal(currentKey);
                    currentKey = key; groupAgg = new Aggregates();
                    ws.Cell(r, 1).Value = string.IsNullOrEmpty(key) ? "(بدون قيمة)" : key;
                    ws.Range(r, 1, r, cols.Count).Style.Font.Bold = true;
                    ws.Range(r, 1, r, cols.Count).Style.Fill.BackgroundColor = XLColor.FromHtml("#FBF5E3");
                    r++;
                }
            }
            object? V(string p) => src.IndexOf(p) is var i and >= 0 ? row.Raw[i] : null;
            groupAgg.Add(V, numeric, []);
            total.Add(V, numeric, []);
            for (var c = 0; c < cols.Count; c++)
            {
                var col = src.Columns[cols[c].Index];
                var raw = row.Raw[cols[c].Index];
                var cell = ws.Cell(r, c + 1);
                if (col.Numeric && Values.TryNumber(raw, out var num))
                {
                    cell.Value = num;
                    cell.Style.NumberFormat.Format = cols[c].Spec?.Format is { } nf && SafeFormat.IsNumber(nf) && nf.Contains('0') ? nf : "#,##0.##";
                }
                else if (col.IsDate && Values.TryDate(raw, out var dt))
                {
                    cell.Value = dt;
                    var fmt = cols[c].Spec?.Format is { } df && SafeFormat.IsDate(df) ? df : col.Field!.Type == FieldType.Date ? l.Formats.DateFormat : l.Formats.DateFormat + " " + SafeFormat.TimeFormat(l.Formats);
                    cell.Style.DateFormat.Format = ExcelDate(fmt);
                }
                else cell.Value = row.Text[cols[c].Index];
                if (cols[c].Spec?.Align == HAlign.End) cell.Style.Alignment.Horizontal = ws.RightToLeft ? XLAlignmentHorizontalValues.Left : XLAlignmentHorizontalValues.Right;
            }
            if (l.Bands.SelectMany(b => b.Elements).Any(e => e.Table?.AlternateRows == true) && dataRow % 2 == 1) ws.Range(r, 1, r, cols.Count).Style.Fill.BackgroundColor = alt;
            r++; n++; dataRow++;
        }
        _ = total.Count; total.Complete = true;
        if (currentKey is not null) Subtotal(currentKey);
        var lastData = r - 1;
        if (aggCols.Count > 0)
        {
            ws.Cell(r, 1).Value = "الإجمالي";
            foreach (var (c, i) in aggCols) if (total.Get(c.Spec!.Aggregate, c.Path) is { } v) ws.Cell(r, i + 1).Value = v;
            ws.Range(r, 1, r, cols.Count).Style.Font.Bold = true;
            ws.Range(r, 1, r, cols.Count).Style.Fill.BackgroundColor = XLColor.FromHtml("#F2E6BF");
            r++;
        }
        ws.Cell(r, 1).Value = $"عدد السجلات: {n:N0}"; ws.Cell(r, 1).Style.Font.FontColor = XLColor.Gray;
        var range = ws.Range(headerRow, 1, Math.Max(headerRow, lastData), cols.Count);
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin; range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#D9D9D9"); range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#BFBFBF");
        if (groupIdx < 0 && n > 0) range.SetAutoFilter();
        if (groupIdx < 0 && aggCols.Count == 0) wb.DefinedNames.Add(XlsxRenderer.DataRangeName, range);
        ws.SheetView.FreezeRows(headerRow);
        ws.Columns(1, cols.Count).AdjustToContents(headerRow, Math.Min(r, headerRow + 500), 8, 60);
        // page setup mirrors the design (orientation, paper, margins, repeated header row)
        var ps = ws.PageSetup;
        ps.PageOrientation = l.Page.Orientation == PageOrientation.Landscape ? XLPageOrientation.Landscape : XLPageOrientation.Portrait;
        ps.PaperSize = l.Page.Paper switch { PaperKind.A3 => XLPaperSize.A3Paper, PaperKind.A5 => XLPaperSize.A5Paper, PaperKind.Letter => XLPaperSize.LetterPaper, PaperKind.Legal => XLPaperSize.LegalPaper, _ => XLPaperSize.A4Paper };
        ps.Margins.Top = l.Page.Margins.Top / 25.4; ps.Margins.Bottom = l.Page.Margins.Bottom / 25.4; ps.Margins.Left = l.Page.Margins.Left / 25.4; ps.Margins.Right = l.Page.Margins.Right / 25.4;
        ps.SetRowsToRepeatAtTop(headerRow, headerRow);
        ps.FitToPages(1, 0);
        ps.Footer.Center.AddText("&P / &N");
        wb.SaveAs(path);
        return n;
    }

    private static string SheetName(string title)
    {
        var s = new string(title.Where(c => c is not ('\\' or '/' or '?' or '*' or '[' or ']' or ':')).ToArray()).Trim();
        if (s.Length == 0) s = "تقرير";
        return s.Length > 31 ? s[..31] : s;
    }
}

/// <summary>Page ranges typed in the print center: "all", "current", "1-3, 5, 8-". Returns 0-based indices in order, without duplicates.</summary>
public static class PageRange
{
    public static List<int> Parse(string? text, int total, int current = 0)
    {
        if (total <= 0) return [];
        var t = (text ?? "").Trim().Replace('،', ',').Replace('–', '-');
        if (t.Length == 0 || t.Equals("all", StringComparison.OrdinalIgnoreCase) || t == "الكل") return Enumerable.Range(0, total).ToList();
        if (t.Equals("current", StringComparison.OrdinalIgnoreCase) || t == "الحالية") return [Math.Clamp(current, 0, total - 1)];
        var result = new List<int>();
        foreach (var raw in t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = raw.Split('-', 2, StringSplitOptions.TrimEntries);
            static int Num(string s, int fallback) => s.Length == 0 ? fallback : int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v
                : throw new HudHudException(ErrorCategory.Validation, $"نطاق الصفحات غير صالح: «{s}». مثال صحيح: 1-3, 5");
            var a = Num(parts[0], 1);
            var b = parts.Length == 1 ? a : Num(parts[1], total);
            if (a < 1 || b < a || a > total) throw new HudHudException(ErrorCategory.Validation, $"النطاق «{raw}» خارج الصفحات المتاحة (1–{total}).");
            for (var i = a; i <= Math.Min(b, total); i++) if (!result.Contains(i - 1)) result.Add(i - 1);
        }
        return result;
    }
}

/// <summary>
/// Rasterizes pages for Windows printing into temporary PNG files (one page in memory at a time, cancellable, with progress).
/// The rasters come from the same renderer as the PDF and the preview.
/// </summary>
public static class PrintRaster
{
    public static List<string> RenderToFiles(LayoutResult r, IReadOnlyList<int> pages, int dpi, string folder, CancellationToken ct, Action<int, int>? progress = null)
    {
        Directory.CreateDirectory(folder);
        dpi = Math.Clamp(dpi, 72, 600);
        var files = new List<string>();
        try
        {
            var i = 0;
            foreach (var png in PageRenderer.Images(r, pages, dpi))
            {
                ct.ThrowIfCancellationRequested();
                var f = Path.Combine(folder, $"p{pages[i]:D5}.png");
                File.WriteAllBytes(f, png);
                files.Add(f);
                progress?.Invoke(++i, pages.Count);
            }
            if (files.Count != pages.Count) throw new HudHudException(ErrorCategory.Validation, $"تعذر تجهيز كل الصفحات للطباعة ({files.Count} من {pages.Count}).");
            return files;
        }
        catch
        {
            Cleanup(folder);
            throw;
        }
    }

    public static void Cleanup(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (IOException) { /* a printer spooler may still hold a file; removed on next start */ }
        catch (UnauthorizedAccessException) { }
    }
}
