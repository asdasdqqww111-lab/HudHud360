using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Office.Documents;
using HudHud360.Office.Sheets;

namespace HudHud360.Reporting;

/// <summary>
/// Direct PDF export for the document editor: renders a <see cref="DocModel"/> to PDF with QuestPDF (identical Arabic
/// shaping to the reporting engine, bundled OFL fonts). Tracked insertions are kept, tracked deletions are shown
/// struck through so the review is visible; review comments are not carried into the PDF and are reported. Footnotes
/// are rendered as superscript markers with their text collected into a footnotes section at the end.
/// </summary>
public static class DocumentPdfExporter
{
    private static readonly string[] FontChain = ["Noto Naskh Arabic", "Noto Sans", "DejaVu Sans", "Arial", "Tahoma"];

    public static byte[] Export(DocModel doc)
    {
        PdfRenderer.Initialize();
        var rep = new CompatibilityReport();
        var footnotes = new List<DocFootnote>(doc.Footnotes.OrderBy(f => f.Id));

        var pageSetup = doc.Page;
        var pageSize = pageSetup.Landscape ? PageSizes.A4.Landscape() : PageSizes.A4;
        var marginMm = Math.Clamp(Math.Max(pageSetup.MarginTopMm, Math.Max(pageSetup.MarginBottomMm,
            Math.Max(pageSetup.MarginStartMm, pageSetup.MarginEndMm))), 0, 45);
        // QuestPDF margins are points (1mm = 2.83465pt); always leave a usable content strip so fixed-size
        // items (footer page numbers, shapes) can never exceed the page and conflict with its size.
        var marginPt = Math.Min((float)(marginMm * 2.83465), Math.Max(0f, (pageSize.Width - 220f) / 2f));
        var contentWidthPt = pageSize.Width - 2 * marginPt;
        var contentHeightPt = pageSize.Height - 2 * marginPt;

        var docObj = Document.Create(container => container.Page(page =>
        {
            page.Size(pageSize);
            page.Margin(marginPt);
            page.DefaultTextStyle(x => x.FontFamily(FontChain).FontSize(11f).FontColor(Colors.Black));
            if (doc.RightToLeft) page.ContentFromRightToLeft();

            if (!string.IsNullOrWhiteSpace(pageSetup.Header))
                page.Header().Text(pageSetup.Header!).FontSize(9).FontColor(Colors.Grey.Darken1).AlignCenter();
            page.Footer().Row(row =>
            {
                row.RelativeItem().Text(pageSetup.Footer ?? "").FontSize(8).FontColor(Colors.Grey.Darken1);
                if (pageSetup.PageNumbers)
                    row.ConstantItem(140).AlignLeft().Text(t =>
                    {
                        t.DefaultTextStyle(x => x.FontSize(8));
                        t.Span("صفحة "); t.CurrentPageNumber(); t.Span(" من "); t.TotalPages();
                    });
            });

            page.Content().Column(col =>
            {
                if (!string.IsNullOrWhiteSpace(doc.Title))
                    col.Item().PaddingBottom(6).Text(doc.Title).FontSize(16).Bold();

                int fnCounter = 0;

                void RenderParagraph(DocBlock block)
                {
                    var size = block.Style switch
                    {
                        ParaStyle.Title => 18f,
                        ParaStyle.Heading1 => 16f,
                        ParaStyle.Heading2 => 14f,
                        ParaStyle.Heading3 => 12.5f,
                        ParaStyle.Quote => 11f,
                        _ => 11f
                    };
                    var bold = block.Style is ParaStyle.Title or ParaStyle.Heading1 or ParaStyle.Heading2 or ParaStyle.Heading3;
                    var item = col.Item();
                    item = block.Align switch
                    {
                        ParaAlign.Center => item.AlignCenter(),
                        ParaAlign.End => item.AlignRight(),
                        _ => item
                    };
                    var listPrefix = block.List == ListKind.Bullet ? "•  " : block.List == ListKind.Number ? $"{fnCounter}.  " : "";
                    item.Text(t =>
                    {
                        if (listPrefix.Length > 0) t.Span(listPrefix);
                        foreach (var r in block.Runs)
                        {
                            if (r.Deleted) { t.Span(r.Text).Strikethrough().FontColor(Colors.Grey.Darken2); continue; }
                            var s = t.Span(r.Text).FontFamily(FontChain).FontSize((float)Math.Round(r.Size ?? size));
                            if (r.Bold || bold) s = s.Bold();
                            if (r.Italic || block.Style == ParaStyle.Quote) s = s.Italic();
                            if (r.Underline) s = s.Underline();
                            if (r.Strike) s = s.Strikethrough();
                            if (r.Color is { Length: 7 } c)
                            {
                                try { s = s.FontColor(Color.FromHex(c.StartsWith("#") ? c[1..] : c)); } catch { /* ignore bad color */ }
                            }
                            if (r.Inserted) s = s.FontColor(Colors.Green.Darken2);
                            if (r.FootnoteId is not null)
                            {
                                fnCounter++;
                                t.Span($"[{fnCounter}]").FontSize(7).FontColor(Colors.Grey.Darken1);
                            }
                        }
                    });
                }

                void RenderTable(DocBlock block)
                {
                    if (block.Rows is null || block.Rows.Count == 0) return;
                    var maxCols = block.Rows.Max(r => r.Count);
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cd => { for (int i = 0; i < maxCols; i++) cd.RelativeColumn(1f); });
                        foreach (var row in block.Rows) // pad ragged rows: every row must supply maxCols cells
                            for (int ci = 0; ci < maxCols; ci++)
                                table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(4)
                                    .Text(ci < row.Count ? string.Join(" ", row[ci].Select(p => p.PlainText)) : "").FontSize(10);
                    });
                }

                foreach (var block in doc.Blocks)
                {
                    switch (block.Kind)
                    {
                        case BlockKind.Paragraph: RenderParagraph(block); break;
                        case BlockKind.Toc:
                            if (block.TocEntries is { Count: > 0 })
                                col.Item().PaddingTop(6).Column(c =>
                                {
                                    c.Item().PaddingBottom(4).Text("جدول المحتويات").Bold().FontSize(14);
                                    foreach (var e in block.TocEntries)
                                        c.Item().Text(new string(' ', (e.Level - 1) * 6) + e.Text).FontSize(10);
                                });
                            break;
                        case BlockKind.Table: RenderTable(block); break;
                        case BlockKind.Image:
                            if (block.ImageBytes is { Length: > 0 }) col.Item().Image(block.ImageBytes).FitArea();
                            break;
                        case BlockKind.Shape:
                            if (block.Shape is { } sh)
                            {
                                var fill = Colors.Grey.Lighten2;
                                if (!string.IsNullOrWhiteSpace(sh.Fill))
                                {
                                    try { fill = Color.FromHex(sh.Fill.StartsWith("#") ? sh.Fill[1..] : sh.Fill); } catch { /* ignore bad colour */ }
                                }
                                // A shape larger than the page content area makes QuestPDF throw
                                // "conflicting size constraints" — clamp to the usable area instead.
                                var shapeW = Math.Clamp((float)Math.Round(sh.WidthPt), 1f, contentWidthPt);
                                var shapeH = Math.Clamp((float)Math.Round(sh.HeightPt), 1f, Math.Max(1f, contentHeightPt * 0.75f)); // leave room for header/footer/title on the same page
                                var item = col.Item().Background(fill).AlignCenter().Height(shapeH).Width(shapeW);
                                if (!string.IsNullOrEmpty(sh.Text)) item.Text(sh.Text).FontSize(10).AlignCenter();
                            }
                            break;
                        case BlockKind.PageBreak:
                        case BlockKind.SectionBreak:
                            col.Item().PageBreak();
                            break;
                    }
                }

                if (footnotes.Count > 0)
                {
                    col.Item().PaddingTop(10).LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten2);
                    col.Item().PaddingTop(4).Text("الحواشي").Bold().FontSize(11);
                    foreach (var f in footnotes)
                        col.Item().Text($"{f.Id}. {f.Text}").FontSize(9).FontColor(Colors.Grey.Darken1);
                }
            });
        }));

        rep.Supported.Add("تصدير مباشر إلى PDF (نص، تنسيق، جداول، صور، فواصل صفحات)");
        if (footnotes.Count > 0) rep.Supported.Add($"{footnotes.Count} حاشية (نُشرت في قسم الحواشي في نهاية المستند)");
        if (doc.Blocks.Any(b => b.Kind == BlockKind.Toc)) rep.Supported.Add("فهرس (نُشر كنص)");
        if (doc.Comments.Count > 0) rep.Warnings.Add($"{doc.Comments.Count} تعليق مراجعة لم يُدرج في ملف PDF (يظهر في بيئة المراجعة فقط).");
        if (doc.Blocks.Any(b => b.Kind == BlockKind.SectionBreak)) rep.Warnings.Add("فواصل الأقسام صُدّرت كفواصل صفحات (إعدادات الصفحة التالية تُقرّب بإعدادات الصفحة الأساسية).");
        if (doc.TrackChanges) rep.Supported.Add("تتبع التغييرات (الإدراجات مقبولة، الحذوفات مُسَطَّرة)");
        LastReport = rep;
        try { return docObj.GeneratePdf(); }
        catch (Exception ex)
        {
            throw new HudHudException(ErrorCategory.Unexpected,
                "تعذر إنشاء ملف PDF لهذا المستند بسبب تعارض في تخطيط الصفحة. قلّل حجم الأشكال أو هوامش الصفحة ثم أعد المحاولة.", ex);
        }
    }

    /// <summary>The compatibility report produced by the most recent <see cref="Export"/> call.</summary>
    public static CompatibilityReport LastReport { get; private set; } = new();
}
