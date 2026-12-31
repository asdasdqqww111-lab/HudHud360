using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using HudHud360.Core.Common;

namespace HudHud360.Reporting;

/// <summary>PDF rendering with QuestPDF (RTL layout, Arabic text shaping, page numbers, logo, signatures).</summary>
public static class PdfRenderer
{
    /// <summary>Fonts tried in order; the first installed font that has the glyph is used (Windows fonts first).</summary>
    public static readonly string[] FontFamilies = ["Segoe UI", "Tahoma", "Arial", "Noto Naskh Arabic", "Noto Sans Arabic", "DejaVu Sans"];
    private static readonly object InitLock = new();
    private static bool _initialized;

    /// <summary>License tier chosen at build time (MSBuild property QuestPdfLicense). Unknown values fail the build-time intent loudly.</summary>
    public static LicenseType ConfiguredLicense
    {
        get
        {
            var v = typeof(PdfRenderer).Assembly.GetCustomAttributes(typeof(global::System.Reflection.AssemblyMetadataAttribute), false)
                .OfType<global::System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "QuestPdfLicense")?.Value;
            return Enum.TryParse<LicenseType>(v, ignoreCase: true, out var t) ? t
                : throw new InvalidOperationException($"قيمة QuestPdfLicense غير صالحة: «{v}». القيم المسموحة: Community أو Professional أو Enterprise.");
        }
    }

    public static void Initialize()
    {
        lock (InitLock)
        {
            if (_initialized) return;
            QuestPDF.Settings.License = ConfiguredLicense;
            QuestPDF.Settings.UseSystemFonts = true;
            QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
            QuestPDF.Settings.ThrowOnMissingFontFamilies = false;
            QuestPDF.Settings.EnableDetailedLayoutErrors = true; // failures carry the probable location into the app log
            Layout.ReportFonts.RegisterBundled();
            _initialized = true;
        }
    }

    public static byte[] Render(ReportData d)
    {
        Initialize();
        const string gold = "#B08A1E", charcoal = "#1E1F22", light = "#F2F2F3";
        var doc = Document.Create(container => container.Page(page =>
        {
            page.Size(d.Landscape ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.Margin(28);
            page.DefaultTextStyle(x => x.FontFamily(FontFamilies).FontSize(9.5f).FontColor(charcoal));
            if (d.RightToLeft) page.ContentFromRightToLeft();

            page.Header().Column(col =>
            {
                col.Item().Row(row =>
                {
                    if (d.LogoPath is not null) row.ConstantItem(56).Height(48).Image(d.LogoPath).FitArea();
                    row.RelativeItem().PaddingHorizontal(8).Column(c =>
                    {
                        c.Item().Text(d.SystemName).FontSize(10).FontColor(Colors.Grey.Darken1);
                        c.Item().Text(d.Title).FontSize(17).Bold().FontColor(charcoal);
                        if (!string.IsNullOrWhiteSpace(d.Subtitle)) c.Item().Text(d.Subtitle).FontSize(11).FontColor(Colors.Grey.Darken2);
                    });
                    if (d.ShowPrintDate)
                        row.ConstantItem(150).AlignMiddle().Column(c =>
                        {
                            c.Item().AlignLeft().Text($"تاريخ الطباعة: {DateTime.Now:yyyy/MM/dd HH:mm}").FontSize(8);
                            c.Item().AlignLeft().Text($"بواسطة: {d.PrintedBy}").FontSize(8);
                        });
                });
                if (!string.IsNullOrWhiteSpace(d.HeaderText)) col.Item().PaddingTop(4).Text(d.HeaderText).FontSize(9);
                if (d.FilterDescription is not null) col.Item().PaddingTop(2).Text($"التصفية: {d.FilterDescription}").FontSize(8).FontColor(Colors.Grey.Darken1);
                col.Item().PaddingTop(6).LineHorizontal(1.5f).LineColor(gold);
            });

            page.Content().PaddingVertical(8).Column(col =>
            {
                foreach (var g in d.Groups)
                {
                    if (g.Key is not null) col.Item().PaddingTop(8).PaddingBottom(3).Text($"{g.Key}  ({g.Rows.Count})").FontSize(11).Bold().FontColor(gold);
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cd => { foreach (var c in d.Columns) cd.RelativeColumn((float)Math.Max(0.1, c.Width)); }); // zero/negative widths conflict in QuestPDF layout
                        table.Header(h =>
                        {
                            foreach (var c in d.Columns)
                                h.Cell().Background(charcoal).Padding(4).Text(c.Header).FontColor(Colors.White).Bold().FontSize(9);
                        });
                        var i = 0;
                        foreach (var r in g.Rows)
                        {
                            string bg = i++ % 2 == 0 ? "#FFFFFF" : light;
                            for (var k = 0; k < d.Columns.Count; k++) // normalize: QuestPDF tables need a stable cell count per row
                            {
                                var cell = table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3.5f);
                                (d.Columns[k].Numeric ? cell.AlignLeft() : cell).Text(k < r.Length ? r[k] : "");
                            }
                        }
                        if (g.Totals.Any(x => x is not null))
                            for (var k = 0; k < d.Columns.Count; k++) // pad/truncate totals to the column count
                                table.Cell().Background("#FBF5E3").Padding(3.5f).Text(k < g.Totals.Length ? g.Totals[k] ?? "" : "").Bold().FontSize(8.5f);
                    });
                }
                if (d.RowCount == 0) col.Item().PaddingTop(20).AlignCenter().Text("لا توجد بيانات مطابقة.").FontColor(Colors.Grey.Darken1);
                if (d.GrandTotals.Any(x => x is not null))
                {
                    col.Item().PaddingTop(10).Text("الإجماليات العامة").Bold().FontColor(gold);
                    col.Item().Text(string.Join("   •   ", d.GrandTotals.Take(d.Columns.Count).Select((t, i) => t is null ? null : $"{d.Columns[i].Header} — {t}").Where(x => x is not null))).FontSize(9);
                }
                col.Item().PaddingTop(6).Text($"عدد السجلات: {d.RowCount:N0}").FontSize(8).FontColor(Colors.Grey.Darken1);
                if (d.Signatures.Count > 0)
                    col.Item().PaddingTop(30).Row(row =>
                    {
                        foreach (var sig in d.Signatures)
                            row.RelativeItem().PaddingHorizontal(10).Column(c =>
                            {
                                c.Item().AlignCenter().Text(sig).Bold();
                                c.Item().PaddingTop(28).LineHorizontal(0.8f).LineColor(Colors.Grey.Darken1);
                                c.Item().AlignCenter().Text("التوقيع").FontSize(8).FontColor(Colors.Grey.Darken1);
                            });
                    });
            });

            page.Footer().Row(row =>
            {
                row.RelativeItem().Text(d.FooterText ?? "").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                if (d.ShowPageNumbers)
                    row.ConstantItem(120).AlignLeft().Text(t =>
                    {
                        t.DefaultTextStyle(x => x.FontSize(8));
                        t.Span("صفحة "); t.CurrentPageNumber(); t.Span(" من "); t.TotalPages();
                    });
            });
        }));
        try { return doc.GeneratePdf(); }
        catch (Exception ex)
        {
            throw new HudHudException(ErrorCategory.Unexpected,
                "تعذر إنشاء ملف PDF لهذا التقرير بسبب تعارض في تخطيط الصفحة. حاول تقليل أعمدة التقرير أو تغيير حجم الورق أو اتجاهه ثم أعد المحاولة.", ex);
        }
    }
}

public static class XlsxRenderer
{
    public static void Render(ReportData d, string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(SheetName(d.Title));
        ws.RightToLeft = d.RightToLeft;
        var r = 1;
        ws.Cell(r, 1).Value = d.Title; ws.Cell(r, 1).Style.Font.Bold = true; ws.Cell(r, 1).Style.Font.FontSize = 15; r++;
        ws.Cell(r, 1).Value = $"{d.SystemName} — {DateTime.Now:yyyy/MM/dd HH:mm} — {d.PrintedBy}"; ws.Cell(r, 1).Style.Font.FontColor = XLColor.Gray; r++;
        if (d.FilterDescription is not null) { ws.Cell(r, 1).Value = "التصفية: " + d.FilterDescription; r++; }
        r++;
        var headerRow = r;
        for (var c = 0; c < d.Columns.Count; c++)
        {
            var cell = ws.Cell(r, c + 1);
            cell.Value = d.Columns[c].Header;
            cell.Style.Font.Bold = true; cell.Style.Font.FontColor = XLColor.White; cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E1F22");
        }
        r++;
        foreach (var g in d.Groups)
        {
            if (g.Key is not null)
            {
                ws.Cell(r, 1).Value = $"{g.Key} ({g.Rows.Count})";
                ws.Range(r, 1, r, Math.Max(1, d.Columns.Count)).Style.Font.Bold = true;
                ws.Range(r, 1, r, Math.Max(1, d.Columns.Count)).Style.Fill.BackgroundColor = XLColor.FromHtml("#FBF5E3");
                r++;
            }
            for (var i = 0; i < g.Rows.Count; i++, r++)
                for (var c = 0; c < d.Columns.Count; c++)
                {
                    var raw = g.Raw[i][c];
                    var cell = ws.Cell(r, c + 1);
                    if (d.Columns[c].Numeric && Core.Expressions.Values.TryNumber(raw, out var num)) cell.Value = num;
                    else if (d.Columns[c].Field is { } f && Domain.Data.FieldTypeInfo.IsDate(f.Type) && Core.Expressions.Values.TryDate(raw, out var dt)) { cell.Value = dt; cell.Style.DateFormat.Format = f.Type == Domain.Data.FieldType.Date ? "yyyy/mm/dd" : "yyyy/mm/dd hh:mm"; }
                    else cell.Value = g.Rows[i][c];
                }
            if (g.Totals.Any(x => x is not null))
            {
                for (var c = 0; c < d.Columns.Count; c++) if (c < g.Totals.Length && g.Totals[c] is { } t) { ws.Cell(r, c + 1).Value = t; ws.Cell(r, c + 1).Style.Font.Bold = true; }
                r++;
            }
        }
        // Ungrouped exports mark the clean header+data block so they can be re-imported without titles/totals.
        if (d.Columns.Count > 0 && d.Groups.All(g => g.Key is null) && d.Groups.All(g => g.Totals.All(x => x is null)))
            wb.DefinedNames.Add(DataRangeName, ws.Range(headerRow, 1, Math.Max(headerRow, r - 1), d.Columns.Count));
        if (d.GrandTotals.Any(x => x is not null))
        {
            for (var c = 0; c < d.Columns.Count; c++) if (c < d.GrandTotals.Length && d.GrandTotals[c] is { } t) { ws.Cell(r, c + 1).Value = t; ws.Cell(r, c + 1).Style.Font.Bold = true; ws.Cell(r, c + 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#F2E6BF"); }
            r++;
        }
        if (d.Columns.Count > 0)
        {
            ws.Range(headerRow, 1, Math.Max(headerRow, r - 1), d.Columns.Count).SetAutoFilter();
            ws.SheetView.FreezeRows(headerRow);
            ws.Columns(1, d.Columns.Count).AdjustToContents(headerRow, Math.Min(r, headerRow + 500), 8, 60);
        }
        wb.SaveAs(path);
    }

    /// <summary>Workbook-level name of the importable data block written by HudHud 360 exports.</summary>
    public const string DataRangeName = "HH360_Data";

    private static string SheetName(string title)
    {
        var s = new string(title.Where(c => c is not ('\\' or '/' or '?' or '*' or '[' or ']' or ':')).ToArray()).Trim();
        if (s.Length == 0) s = "تقرير";
        return s.Length > 31 ? s[..31] : s;
    }
}

public static class CsvRenderer
{
    /// <summary>UTF-8 with BOM (Excel opens Arabic correctly), RFC 4180 quoting, formula-injection protection.</summary>
    public static void Render(ReportData d, string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", d.Columns.Select(c => Escape(c.Header))));
        foreach (var g in d.Groups)
            for (var i = 0; i < g.Rows.Count; i++)
                sb.AppendLine(string.Join(",", g.Rows[i].Select((v, c) => d.Columns[c].Numeric && Core.Expressions.Values.TryNumber(g.Raw[i][c], out var n)
                    ? n.ToString(CultureInfo.InvariantCulture) : Escape(v))));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    public static string Escape(string? v)
    {
        v ??= "";
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !decimal.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out _)) v = "'" + v;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}
