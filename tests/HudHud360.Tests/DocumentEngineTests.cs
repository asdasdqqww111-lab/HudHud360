using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using HudHud360.Office.Documents;
using HudHud360.Office.Sheets;
using HudHud360.Reporting;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace HudHud360.Tests;

/// <summary>
/// HUDHUD Document Engine: images, links, strikethrough, page setup, header/footer and page numbers,
/// the DOCX compatibility report (no silent drops) and model format migration.
/// </summary>
[Trait("Category", "CompatibilityTests")]
public class DocumentEngineTests
{
    // 1×1 PNG and minimal JPEG / GIF / BMP headers
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static string TempDocx() => Path.Combine(Path.GetTempPath(), $"hh-doc-{Guid.NewGuid():N}.docx");

    [Fact]
    public void Docx_round_trip_keeps_image_link_strike_page_setup_header_footer_and_page_numbers()
    {
        var path = TempDocx();
        try
        {
            var d = new DocModel { Title = "عقد", RightToLeft = true };
            d.Page = new DocPageSetup { Paper = "A4", Landscape = true, MarginTopMm = 25, MarginBottomMm = 15, MarginStartMm = 30, MarginEndMm = 10, Header = "شركة الهدهد", Footer = "سري", PageNumbers = true };
            d.Blocks.Add(DocBlock.P("بنود العقد", ParaStyle.Heading1));
            d.Blocks.Add(new DocBlock { Runs = [new DocRun { Text = "سعر ملغى ", Strike = true }, new DocRun { Text = "الموقع", Link = "https://example.org/terms" }] });
            d.Blocks.Add(DocBlock.Image(Png, 144, 72, "شعار الشركة"));
            d.Blocks.Add(new DocBlock { Runs = [new DocRun { Text = "رابط خطِر", Link = "javascript:alert(1)" }] });

            var exportReport = d.ExportDocx(path);
            Assert.Contains(exportReport.Supported, s => s.Contains("صورة"));

            var back = DocModel.ImportDocx(path, out var report);
            Assert.True(back.Page.Landscape);
            Assert.Equal("A4", back.Page.Paper);
            Assert.Equal(25, back.Page.MarginTopMm, 0);
            Assert.Equal(15, back.Page.MarginBottomMm, 0);
            Assert.Equal(30, back.Page.MarginStartMm, 0);   // start = right side in an RTL document
            Assert.Equal(10, back.Page.MarginEndMm, 0);
            Assert.Equal("شركة الهدهد", back.Page.Header);
            Assert.Equal("سري", back.Page.Footer);
            Assert.True(back.Page.PageNumbers);

            var p = back.Blocks[1];
            Assert.True(p.Runs.First(r => r.Text.Contains("ملغى")).Strike);
            var link = p.Runs.Single(r => r.Link is not null);
            Assert.Equal("https://example.org/terms", link.Link);
            Assert.Equal("الموقع", link.Text);

            var img = back.Blocks.Single(b => b.Kind == BlockKind.Image);
            Assert.Equal(Png, img.ImageBytes);
            Assert.Equal("png", img.ImageType);
            Assert.Equal(144, img.ImageWidthPt, 0);
            Assert.Equal(72, img.ImageHeightPt, 0);
            Assert.Equal("شعار الشركة", img.AltText);

            // a disallowed scheme is never written as a hyperlink: only the text survives
            var unsafeBlock = back.Blocks.Last(b => b.PlainText.Contains("رابط خطِر"));
            Assert.All(unsafeBlock.Runs, r => Assert.Null(r.Link));
            Assert.Contains(exportReport.Warnings, w => w.Contains("رابط"));

            // the footer really carries Word PAGE / NUMPAGES fields (not a static number)
            using var pkg = WordprocessingDocument.Open(path, false);
            var footerXml = pkg.MainDocumentPart!.FooterParts.Single().Footer!.OuterXml;
            Assert.Contains("PAGE", footerXml);
            Assert.Contains("NUMPAGES", footerXml);
            var size = pkg.MainDocumentPart.Document!.Body!.Descendants<W.PageSize>().Single();
            Assert.True(size.Width!.Value > size.Height!.Value);
            Assert.Equal(W.PageOrientationValues.Landscape, size.Orient!.Value);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Docx_import_reports_footnotes_comments_track_changes_merged_cells_and_macros()
    {
        var path = TempDocx();
        try
        {
            using (var pkg = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
            {
                var main = pkg.AddMainDocumentPart();
                var table = new W.Table(
                    new W.TableRow(
                        new W.TableCell(new W.TableCellProperties(new W.GridSpan { Val = 2 }), new W.Paragraph(new W.Run(new W.Text("مدمجة"))))),
                    new W.TableRow(
                        new W.TableCell(new W.Paragraph(new W.Run(new W.Text("أ")))),
                        new W.TableCell(new W.Paragraph(new W.Run(new W.Text("ب"))))));
                main.Document = new W.Document(new W.Body(
                    new W.Paragraph(new W.Run(new W.Text("نص أساسي"))),
                    new W.Paragraph(
                        new W.InsertedRun(new W.Run(new W.Text("مضاف"))) { Id = "1", Author = "x" },
                        new W.DeletedRun(new W.Run(new W.DeletedText("محذوف"))) { Id = "2", Author = "x" }),
                    table,
                    new W.Paragraph(new W.Run(new W.FootnoteReference { Id = 1 }))));
                var fn = main.AddNewPart<FootnotesPart>();
                fn.Footnotes = new W.Footnotes(
                    new W.Footnote(new W.Paragraph()) { Id = -1, Type = W.FootnoteEndnoteValues.Separator },
                    new W.Footnote(new W.Paragraph(new W.Run(new W.Text("حاشية")))) { Id = 1 });
                var cm = main.AddNewPart<WordprocessingCommentsPart>();
                cm.Comments = new W.Comments(new W.Comment(new W.Paragraph(new W.Run(new W.Text("ملاحظة")))) { Id = "0", Author = "x" });
                var st = main.AddNewPart<DocumentSettingsPart>();
                st.Settings = new W.Settings(new W.TrackRevisions());
            }

            var doc = DocModel.ImportDocx(path, out var report);
            var text = report.ToText();
            Assert.True(report.HasWarnings);
            // footnotes, comments and track-changes are now imported (supported), not dropped
            Assert.Contains(report.Supported, w => w.Contains("حاشية"));
            Assert.Contains(report.Supported, w => w.Contains("تعليق مراجعة"));
            Assert.Contains(report.Supported, w => w.Contains("تتبع التغييرات"));
            Assert.Contains(report.Warnings, w => w.Contains("مدمجة"));
            Assert.Contains("⚠", text);
            // accepted insertion is kept as text, deleted text is not resurrected
            Assert.Contains("مضاف", doc.PlainText());
            Assert.DoesNotContain("محذوف", doc.PlainText());
            Assert.Contains("مدمجة", doc.PlainText());
            // the footnote content and the tracked deletion are preserved in the model
            Assert.Contains(doc.Footnotes, f => f.Text.Contains("حاشية"));
            Assert.Contains(doc.Blocks.SelectMany(b => b.Runs), r => r.Deleted && r.Text.Contains("محذوف"));
        }
        finally { File.Delete(path); }

        // .docm: macros are reported and never executed or imported
        var docm = Path.ChangeExtension(TempDocx(), ".docm");
        try
        {
            using (var pkg = WordprocessingDocument.Create(docm, WordprocessingDocumentType.MacroEnabledDocument))
            {
                pkg.AddMainDocumentPart().Document = new W.Document(new W.Body(new W.Paragraph(new W.Run(new W.Text("ماكرو")))));
            }
            DocModel.ImportDocx(docm, out var rep);
            Assert.Contains(rep.Warnings, w => w.Contains("VBA"));
        }
        finally { File.Delete(docm); }
    }

    [Fact]
    public void Json_format_1_is_upgraded_and_images_round_trip_through_json()
    {
        // a document saved by v1.0 (Format 1, no page setup, no images)
        const string v1 = "{\"format\":1,\"title\":\"قديم\",\"rightToLeft\":true,\"blocks\":[{\"kind\":0,\"runs\":[{\"text\":\"محضر\"}]}]}";
        var old = DocModel.FromJson(v1);
        Assert.Equal(DocModel.CurrentFormat, old.Format);
        Assert.NotNull(old.Page);
        Assert.Equal("A4", old.Page.Paper);
        Assert.False(old.Page.PageNumbers);
        Assert.Equal("محضر", old.PlainText());

        var d = new DocModel();
        d.Page.Paper = "Letter"; d.Page.Footer = "تذييل"; d.Page.PageNumbers = true;
        d.Blocks.Add(DocBlock.Image(Png, 50, 40, "بديل"));
        d.Blocks.Add(new DocBlock { Runs = [new DocRun { Text = "x", Strike = true, Link = "mailto:a@b.c" }] });
        var back = DocModel.FromJson(d.ToJson());
        Assert.Equal("Letter", back.Page.Paper);
        Assert.Equal((612.0, 792.0), back.Page.SizePt());
        Assert.True(back.Page.PageNumbers);
        Assert.Equal(Png, back.Blocks[0].ImageBytes);
        Assert.Equal("بديل", back.Blocks[0].AltText);
        Assert.True(back.Blocks[1].Runs[0].Strike);
        Assert.Equal("mailto:a@b.c", back.Blocks[1].Runs[0].Link);
    }

    [Fact]
    public void Image_type_detection_and_size_limit()
    {
        Assert.Equal("png", DocBlock.DetectImageType(Png));
        Assert.Equal("jpeg", DocBlock.DetectImageType(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0 }));
        Assert.Equal("gif", DocBlock.DetectImageType("GIF89a\0\0"u8.ToArray()));
        Assert.Equal("bmp", DocBlock.DetectImageType("BM\0\0\0\0\0\0"u8.ToArray()));
        Assert.Null(DocBlock.DetectImageType("<svg></svg>"u8.ToArray()));
        Assert.Null(DocBlock.DetectImageType(new byte[] { 0x4D, 0x5A, 0x90, 0 })); // an .exe renamed to .png
        Assert.Throws<ArgumentException>(() => DocBlock.Image("not an image"u8.ToArray(), 10, 10));
        var huge = new byte[DocBlock.MaxImageBytes + 1];
        Png.CopyTo(huge, 0);
        Assert.Throws<ArgumentException>(() => DocBlock.Image(huge, 10, 10));
        // A4 landscape swaps the dimensions
        Assert.Equal((841.89, 595.28), new DocPageSetup { Landscape = true }.SizePt());
    }

    [Fact]
    public void Export_reports_warnings_and_returns_compatibility_report_type()
    {
        var path = TempDocx();
        try
        {
            var d = new DocModel();
            d.Blocks.Add(DocBlock.P("نص"));
            CompatibilityReport rep = d.ExportDocx(path);
            Assert.NotEmpty(rep.Supported);
            Assert.True(File.Exists(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Footnotes_and_comments_round_trip()
    {
        var path = TempDocx();
        try
        {
            var d = new DocModel { Title = "مقال", RightToLeft = true };
            d.Footnotes.Add(new DocFootnote { Id = 1, Text = "توضيح الحاشية" });
            d.Comments.Add(new DocComment { Id = 1, Author = "المراجع", Text = "تعليق راجع" });
            d.Blocks.Add(new DocBlock { Runs = [new DocRun { Text = "جملة ", }, new DocRun { FootnoteId = 1 }, new DocRun { Text = " مع تعليق", CommentId = 1 }] });

            var rep = d.ExportDocx(path);
            Assert.Contains(rep.Supported, s => s.Contains("حاشية"));
            Assert.Contains(rep.Supported, s => s.Contains("تعليق"));

            var back = DocModel.ImportDocx(path, out var imp);
            Assert.Contains(back.Footnotes, f => f.Text.Contains("توضيح الحاشية"));
            Assert.Contains(back.Comments, c => c.Text.Contains("تعليق راجع") && c.Author == "المراجع");
            var para = back.Blocks.First(b => b.Kind == BlockKind.Paragraph);
            Assert.Contains(para.Runs, r => r.FootnoteId == 1);
            Assert.Contains(para.Runs, r => r.CommentId == 1);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Track_changes_round_trip_preserves_insertions_and_deletions()
    {
        var path = TempDocx();
        try
        {
            var d = new DocModel { TrackChanges = true };
            d.Blocks.Add(new DocBlock
            {
                Runs = [
                    new DocRun { Text = "النص " },
                    new DocRun { Text = "المضاف", Inserted = true, RevisionAuthor = "أحمد", RevisionDate = "2026-01-01T10:00:00Z" },
                    new DocRun { Text = " " },
                    new DocRun { Text = "المحذوف", Deleted = true, RevisionAuthor = "أحمد", RevisionDate = "2026-01-01T10:00:00Z" },
                    new DocRun { Text = " المتبقي" }
                ]
            });

            var rep = d.ExportDocx(path);
            Assert.Contains(rep.Supported, s => s.Contains("تتبع التغييرات"));

            var back = DocModel.ImportDocx(path, out _);
            Assert.True(back.TrackChanges);
            var runs = back.Blocks.First(b => b.Kind == BlockKind.Paragraph).Runs;
            Assert.Contains(runs, r => r.Inserted && r.Text.Contains("المضاف"));
            Assert.Contains(runs, r => r.Deleted && r.Text.Contains("المحذوف"));
            // plain text keeps the accepted insertion and drops the deleted text
            var plain = back.PlainText();
            Assert.Contains("المضاف", plain);
            Assert.DoesNotContain("المحذوف", plain);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Table_of_contents_builds_from_headings_and_round_trips()
    {
        var d = new DocModel();
        d.Blocks.Add(DocBlock.P("العنوان الرئيسي", ParaStyle.Heading1));
        d.Blocks.Add(DocBlock.P("فرعي", ParaStyle.Heading2));
        d.Blocks.Add(DocBlock.P("نص عادي"));
        var toc = d.BuildToc();
        Assert.Equal(2, toc.Count);
        Assert.Equal("العنوان الرئيسي", toc[0].Text);
        Assert.Equal(1, toc[0].Level);
        Assert.Equal(2, toc[1].Level);

        // a Toc block round-trips through DOCX
        var path = TempDocx();
        try
        {
            d.Blocks.Insert(0, new DocBlock { Kind = BlockKind.Toc, TocEntries = toc });
            var rep = d.ExportDocx(path);
            Assert.Contains(rep.Supported, s => s.Contains("فهرس"));
            var back = DocModel.ImportDocx(path, out _);
            var tocBlock = back.Blocks.First(b => b.Kind == BlockKind.Toc);
            Assert.NotNull(tocBlock.TocEntries);
            Assert.Contains(tocBlock.TocEntries!, e => e.Text.Contains("العنوان الرئيسي"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Section_breaks_round_trip_with_distinct_page_setups()
    {
        var path = TempDocx();
        try
        {
            var d = new DocModel();
            d.Page = new DocPageSetup { Paper = "A4" };
            d.Blocks.Add(DocBlock.P("قسم أول"));
            d.Blocks.Add(new DocBlock { Kind = BlockKind.SectionBreak, NextSection = new DocPageSetup { Paper = "Letter", Landscape = true } });
            d.Blocks.Add(DocBlock.P("قسم ثاني"));

            var rep = d.ExportDocx(path);
            Assert.Contains(rep.Supported, s => s.Contains("قسم"));

            var back = DocModel.ImportDocx(path, out _);
            Assert.Equal("A4", back.Page.Paper);
            var breaks = back.Blocks.Where(b => b.Kind == BlockKind.SectionBreak).ToList();
            Assert.Single(breaks);
            Assert.NotNull(breaks[0].NextSection);
            Assert.Equal("Letter", breaks[0].NextSection!.Paper);
            Assert.True(breaks[0].NextSection!.Landscape);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Spell_check_reports_unknown_words_with_suggestions()
    {
        var d = new DocModel();
        d.Blocks.Add(DocBlock.P("wrld system report"));
        d.Blocks.Add(DocBlock.P("كلمة صحيحه"));
        var issues = d.SpellCheck();
        var w = issues.First(i => i.Word == "wrld");
        Assert.Equal("world", w.Suggestion);
        Assert.Contains(issues, i => i.Word == "صحيحه");
        // known dictionary words and numbers are not flagged
        Assert.DoesNotContain(issues, i => i.Word == "system" || i.Word == "report" || i.Word == "كلمة");
    }

    private static string TempOdt() => Path.Combine(Path.GetTempPath(), $"hh-odt-{Guid.NewGuid():N}.odt");

    [Fact]
    public void Odt_import_reads_headings_paragraphs_lists_and_tables()
    {
        var path = TempOdt();
        try
        {
            const string contentXml = """
                <?xml version="1.0" encoding="UTF-8"?>
                <office:document-content
                  xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                  xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
                  xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                  office:version="1.3">
                  <office:meta><office:title>تقرير ODT</office:title></office:meta>
                  <office:body>
                    <office:text>
                      <text:h text:outline-level="1">العنوان الأول</text:h>
                      <text:p>فقرة عادية <text:span>بتنسيق</text:span> هنا.</text:p>
                      <text:list>
                        <text:list-item><text:p>عنصر قائمة</text:p></text:list-item>
                      </text:list>
                      <text:p text:text-align="center">نص محاذٍ للوسط</text:p>
                      <table:table>
                        <table:table-row>
                          <table:table-cell><text:p>خلية أ</text:p></table:table-cell>
                          <table:table-cell><text:p>خلية ب</text:p></table:table-cell>
                        </table:table-row>
                      </table:table>
                    </office:text>
                  </office:body>
                </office:document-content>
                """;
            using (var fs = File.Create(path))
            using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
            {
                var e = zip.CreateEntry("content.xml");
                using var s = e.Open();
                using var w = new StreamWriter(s, Encoding.UTF8);
                w.Write(contentXml);
            }

            var doc = DocModelOdt.ImportOdt(path, out var report);
            Assert.Equal("تقرير ODT", doc.Title);
            Assert.Contains(report.Supported, s => s.Contains("ODT"));

            var heading = doc.Blocks.First(b => b.Style == ParaStyle.Heading1);
            Assert.Equal("العنوان الأول", heading.PlainText);

            var para = doc.Blocks.First(b => b.Kind == BlockKind.Paragraph && b.PlainText.Contains("فقرة عادية"));
            Assert.Contains("بتنسيق", para.PlainText);

            Assert.Contains(doc.Blocks, b => b.Kind == BlockKind.Paragraph && b.List == ListKind.Bullet && b.PlainText.Contains("عنصر قائمة"));
            Assert.Contains(doc.Blocks, b => b.Kind == BlockKind.Paragraph && b.Align == ParaAlign.Center && b.PlainText.Contains("محاذٍ للوسط"));

            var table = doc.Blocks.First(b => b.Kind == BlockKind.Table);
            Assert.Equal(2, table.Rows![0].Count);
            Assert.Equal("خلية أ", table.Rows[0][0][0].PlainText);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Direct_pdf_export_renders_document_model()
    {
        var d = new DocModel { Title = "تقرير PDF", RightToLeft = true, TrackChanges = true };
        d.Footnotes.Add(new DocFootnote { Id = 1, Text = "توضيح في الحاشية" });
        d.Blocks.Add(DocBlock.P("عنوان رئيسي", ParaStyle.Heading1));
        d.Blocks.Add(new DocBlock { Runs = [new DocRun { Text = "فقرة " }, new DocRun { Text = "مضاف", Inserted = true }, new DocRun { Text = " محذوف", Deleted = true }] });
        d.Blocks.Add(new DocBlock { Kind = BlockKind.Table, Rows = [[[DocBlock.P("خلية")]], [[DocBlock.P("خلية أخرى")]]] });
        d.Comments.Add(new DocComment { Id = 1, Author = "x", Text = "تعليق" });

        var pdf = DocumentPdfExporter.Export(d);
        Assert.True(pdf.Length > 0);
        // PDF files begin with the %PDF- magic bytes
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));

        var rep = DocumentPdfExporter.LastReport;
        Assert.Contains(rep.Supported, s => s.Contains("PDF"));
        Assert.Contains(rep.Supported, s => s.Contains("حاشية"));
        Assert.Contains(rep.Supported, s => s.Contains("تتبع التغييرات"));
        Assert.Contains(rep.Warnings, w => w.Contains("تعليق"));
    }

    [Fact]
    public void Shapes_round_trip_through_docx_and_render_to_pdf()
    {
        var path = TempDocx();
        try
        {
            var d = new DocModel();
            d.Blocks.Add(new DocBlock
            {
                Kind = BlockKind.Shape,
                Shape = new DocShape { Geometry = "rectangle", WidthPt = 120, HeightPt = 60, Fill = "#C00000", Text = "مربع" }
            });

            var rep = d.ExportDocx(path);
            var back = DocModel.ImportDocx(path, out _);
            var shapeBlock = back.Blocks.First(b => b.Kind == BlockKind.Shape);
            Assert.NotNull(shapeBlock.Shape);
            Assert.Equal("rectangle", shapeBlock.Shape!.Geometry);
            Assert.Equal(120, shapeBlock.Shape.WidthPt, 0);
            Assert.Equal(60, shapeBlock.Shape.HeightPt, 0);
            Assert.Equal("مربع", shapeBlock.Shape.Text);

            // the shape also renders to PDF
            var pdf = DocumentPdfExporter.Export(back);
            Assert.True(pdf.Length > 0);
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        }
        finally { File.Delete(path); }
    }
}
