using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using HudHud360.Office.Sheets;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using V = DocumentFormat.OpenXml.Vml;
using W = DocumentFormat.OpenXml.Wordprocessing;
using HudHud360.Core.Common;

namespace HudHud360.Office.Documents;

/// <summary>DOCX export/import with a compatibility report (unsupported Word content is listed, never dropped silently).</summary>
public sealed partial class DocModel
{
    private static readonly Dictionary<ParaStyle, (double Size, bool Bold, int? Outline)> StyleLook = new()
    {
        [ParaStyle.Normal] = (12, false, null), [ParaStyle.Title] = (24, true, 0), [ParaStyle.Heading1] = (18, true, 0),
        [ParaStyle.Heading2] = (15, true, 1), [ParaStyle.Heading3] = (13, true, 2), [ParaStyle.Quote] = (12, false, null)
    };

    private const long EmuPerPt = 12700;
    private const double TwipPerMm = 1440 / 25.4;

    // ================================================================ export
    public CompatibilityReport ExportDocx(string path)
    {
        var rep = new CompatibilityReport();
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        AddNumbering(main);
        var ctx = new ExportContext(main);
        var body = new W.Body();

        // Multiple sections: each SectionBreak block closes the current section (its sectPr rides in a paragraph's
        // pPr, like a Word "next page" break); the final section's sectPr is a body-level SectionProperties.
        // The document-level direction applies to the default (first) section.
        Page.RightToLeft = RightToLeft;
        var setup = Page;
        foreach (var b in Blocks)
        {
            if (b.Kind == BlockKind.SectionBreak)
            {
                body.Append(SectionBreakParagraph(BuildSectionProperties(main, setup, ctx)));
                setup = b.NextSection ?? new DocPageSetup { Paper = setup.Paper, Landscape = setup.Landscape, RightToLeft = setup.RightToLeft };
                continue;
            }
            if (b.Kind == BlockKind.Toc) { body.Append(TocField()); continue; }
            if (b.Kind == BlockKind.Shape) { body.Append(ShapeParagraph(b.Shape!, ctx)); continue; }
            body.Append(ToOpenXml(b, ctx));
        }
        body.Append(BuildSectionProperties(main, setup, ctx));

        // footnotes
        if (Footnotes.Count > 0)
        {
            var fn = main.AddNewPart<FootnotesPart>();
            var list = new W.Footnotes(new W.Footnote(new W.Paragraph()) { Id = -1, Type = W.FootnoteEndnoteValues.Separator });
            foreach (var f in Footnotes.OrderBy(x => x.Id))
                list.Append(new W.Footnote(new W.Paragraph(new W.Run(new W.Text(f.Text) { Space = SpaceProcessingModeValues.Preserve }))) { Id = f.Id });
            fn.Footnotes = list;
            rep.Supported.Add($"{Footnotes.Count} حاشية سفلية");
        }
        // review comments
        if (Comments.Count > 0)
        {
            var cm = main.AddNewPart<WordprocessingCommentsPart>();
            var list = new W.Comments();
            foreach (var c in Comments.OrderBy(x => x.Id))
                list.Append(new W.Comment(new W.Paragraph(new W.Run(new W.Text(c.Text) { Space = SpaceProcessingModeValues.Preserve })))
                { Id = c.Id.ToString(), Author = c.Author });
            cm.Comments = list;
            rep.Supported.Add($"{Comments.Count} تعليق مراجعة");
        }
        if (TrackChanges) rep.Supported.Add("تتبع التغييرات (إدراج/حذف مُسجل)");

        if (TrackChanges)
        {
            var sp = main.AddNewPart<DocumentSettingsPart>();
            var settings = new W.Settings();
            settings.Append(new W.TrackRevisions());
            sp.Settings = settings;
        }

        main.Document = new W.Document(body);
        doc.PackageProperties.Title = Title;
        main.Document.Save();

        rep.Supported.Add("النص والتنسيق (عريض، مائل، تسطير، يتوسطه خط، الحجم، اللون) والعناوين والقوائم والمحاذاة واتجاه الفقرات");
        var tables = Blocks.Count(b => b.Kind == BlockKind.Table);
        if (tables > 0) rep.Supported.Add($"{tables} جدول");
        if (ctx.Images > 0) rep.Supported.Add($"{ctx.Images} صورة");
        if (ctx.Links > 0) rep.Supported.Add($"{ctx.Links} رابط");
        if (ctx.RejectedLinks > 0) rep.Warnings.Add($"{ctx.RejectedLinks} رابط بعنوان غير آمن أو غير صالح (يُسمح فقط بـ http/https/mailto/file) صُدّر كنص بدون رابط.");
        var sections = Blocks.Count(b => b.Kind == BlockKind.SectionBreak) + 1;
        rep.Supported.Add("حجم الصفحة واتجاهها والهوامش" + (string.IsNullOrWhiteSpace(Page.Header) && string.IsNullOrWhiteSpace(Page.Footer) && !Page.PageNumbers ? "" : " والرأس والتذييل وترقيم الصفحات")
            + (sections > 1 ? $" و{sections} قسم (فواصل أقسام)" : ""));
        if (Blocks.Any(b => b.Kind == BlockKind.Toc)) rep.Supported.Add("فهرس (جدول محتويات)");
        return rep;
    }

    /// <summary>Builds a Word section properties element (page size, margins, header/footer refs) for one page setup.</summary>
    private W.SectionProperties BuildSectionProperties(MainDocumentPart main, DocPageSetup page, ExportContext ctx)
    {
        var sect = new W.SectionProperties();
        if (!string.IsNullOrWhiteSpace(page.Header))
        {
            var hp = main.AddNewPart<HeaderPart>();
            hp.Header = new W.Header(HeaderFooterParagraph(page.Header!, false, page.RightToLeft));
            sect.Append(new W.HeaderReference { Type = W.HeaderFooterValues.Default, Id = main.GetIdOfPart(hp) });
        }
        if (!string.IsNullOrWhiteSpace(page.Footer) || page.PageNumbers)
        {
            var fp = main.AddNewPart<FooterPart>();
            var footer = new W.Footer();
            if (!string.IsNullOrWhiteSpace(page.Footer)) footer.Append(HeaderFooterParagraph(page.Footer!, false, page.RightToLeft));
            if (page.PageNumbers) footer.Append(HeaderFooterParagraph("", true, page.RightToLeft));
            fp.Footer = footer;
            sect.Append(new W.FooterReference { Type = W.HeaderFooterValues.Default, Id = main.GetIdOfPart(fp) });
        }
        var rtl = page.RightToLeft;
        var (wPt, hPt) = page.SizePt();
        sect.Append(new W.PageSize
        {
            Width = (UInt32Value)(uint)Math.Round(wPt * 20), Height = (UInt32Value)(uint)Math.Round(hPt * 20),
            Orient = page.Landscape ? W.PageOrientationValues.Landscape : W.PageOrientationValues.Portrait
        });
        sect.Append(new W.PageMargin
        {
            Top = (int)Math.Round(page.MarginTopMm * TwipPerMm), Bottom = (int)Math.Round(page.MarginBottomMm * TwipPerMm),
            Left = (UInt32Value)(uint)Math.Round((rtl ? page.MarginEndMm : page.MarginStartMm) * TwipPerMm),
            Right = (UInt32Value)(uint)Math.Round((rtl ? page.MarginStartMm : page.MarginEndMm) * TwipPerMm),
            Header = 567, Footer = 567
        });
        if (rtl) sect.Append(new W.BiDi());
        return sect;
    }

    private static W.Paragraph SectionBreakParagraph(W.SectionProperties sect)
    {
        var pp = new W.ParagraphProperties();
        pp.Append(sect);
        return new W.Paragraph(pp, new W.Run());
    }

    /// <summary>A Word TOC field (updated by Word when opened/printed) over heading levels 1–3.</summary>
    private static W.Paragraph TocField()
    {
        var run = new W.Run(new W.Text("جدول المحتويات") { Space = SpaceProcessingModeValues.Preserve });
        var field = new W.SimpleField(run) { Instruction = " TOC \\o \"1-3\" \\h \\z \\u " };
        return new W.Paragraph(field);
    }

    /// <summary>
    /// Emits a simple shape as a VML picture (w:pict/v:rect). VML is legacy but universally readable by Word and
    /// keeps the shape round-trip self-contained; complex DrawingML shapes are reported as unsupported on import.
    /// </summary>
    private static W.Paragraph ShapeParagraph(DocShape shape, ExportContext ctx)
    {
        const string wNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var fill = shape.Fill;
        var fillAttr = string.IsNullOrWhiteSpace(fill) ? "auto" : (fill.StartsWith("#") ? fill : "#" + fill);
        var style = $"width:{shape.WidthPt}pt;height:{shape.HeightPt}pt";

        var pict = new OpenXmlUnknownElement("pict", wNs);
        var rect = new V.Rectangle { Style = style };
        if (fillAttr != "auto") rect.FillColor = fillAttr;
        if (!string.IsNullOrEmpty(shape.Text))
        {
            var txbx = new OpenXmlUnknownElement("txbx", wNs);
            var content = new W.TextBoxContent();
            content.Append(new W.Paragraph(new W.Run(new W.Text(shape.Text) { Space = SpaceProcessingModeValues.Preserve })));
            txbx.Append(content);
            rect.Append(txbx);
        }
        pict.Append(rect);
        return new W.Paragraph(new W.Run(pict));
    }

    private sealed class ExportContext(MainDocumentPart main)
    {
        public MainDocumentPart Main { get; } = main;
        public int Images;
        public int Links;
        public int RejectedLinks;
        public uint NextDrawingId = 1;
        public uint NextRevisionId = 1;
    }

    private W.Paragraph HeaderFooterParagraph(string text, bool pageNumber, bool rtl)
    {
        var pp = new W.ParagraphProperties();
        if (rtl) pp.Append(new W.BiDi());
        pp.Append(new W.Justification { Val = W.JustificationValues.Center });
        var p = new W.Paragraph(pp);
        W.RunProperties Rp() { var rp = new W.RunProperties(new W.FontSize { Val = "18" }, new W.FontSizeComplexScript { Val = "18" }); if (rtl) rp.Append(new W.RightToLeftText()); return rp; }
        if (!pageNumber)
        {
            p.Append(new W.Run(Rp(), new W.Text(text) { Space = SpaceProcessingModeValues.Preserve }));
            return p;
        }
        // "صفحة {PAGE} من {NUMPAGES}" as real Word fields (updated by Word when printing)
        p.Append(new W.Run(Rp(), new W.Text("صفحة ") { Space = SpaceProcessingModeValues.Preserve }));
        p.Append(new W.SimpleField(new W.Run(Rp(), new W.Text("1"))) { Instruction = " PAGE " });
        p.Append(new W.Run(Rp(), new W.Text(" من ") { Space = SpaceProcessingModeValues.Preserve }));
        p.Append(new W.SimpleField(new W.Run(Rp(), new W.Text("1"))) { Instruction = " NUMPAGES " });
        return p;
    }

    private OpenXmlElement ToOpenXml(DocBlock b, ExportContext ctx) => b.Kind switch
    {
        BlockKind.PageBreak => new W.Paragraph(new W.Run(new W.Break { Type = W.BreakValues.Page })),
        BlockKind.Table => TableXml(b, ctx),
        BlockKind.Image => ImageXml(b, ctx),
        _ => ParagraphXml(b, ctx)
    };

    private W.Paragraph ImageXml(DocBlock b, ExportContext ctx)
    {
        var bytes = b.ImageBytes;
        var pp = new W.ParagraphProperties();
        if (b.RightToLeft ?? RightToLeft) pp.Append(new W.BiDi());
        pp.Append(new W.Justification { Val = b.Align == ParaAlign.Center ? W.JustificationValues.Center : b.Align == ParaAlign.End ? W.JustificationValues.Right : W.JustificationValues.Left });
        if (bytes is null) return new W.Paragraph(pp);
        var partType = b.ImageType switch { "jpeg" => ImagePartType.Jpeg, "gif" => ImagePartType.Gif, "bmp" => ImagePartType.Bmp, _ => ImagePartType.Png };
        var part = ctx.Main.AddImagePart(partType);
        using (var ms = new MemoryStream(bytes)) part.FeedData(ms);
        var relId = ctx.Main.GetIdOfPart(part);
        long cx = (long)(b.ImageWidthPt * EmuPerPt), cy = (long)(b.ImageHeightPt * EmuPerPt);
        var id = ctx.NextDrawingId++;
        var name = $"Picture {id}";
        var drawing = new W.Drawing(
            new DW.Inline(
                new DW.Extent { Cx = cx, Cy = cy },
                new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
                new DW.DocProperties { Id = id, Name = name, Description = b.AltText ?? "" },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(new A.GraphicData(
                    new PIC.Picture(
                        new PIC.NonVisualPictureProperties(new PIC.NonVisualDrawingProperties { Id = 0U, Name = name }, new PIC.NonVisualPictureDrawingProperties()),
                        new PIC.BlipFill(new A.Blip { Embed = relId }, new A.Stretch(new A.FillRectangle())),
                        new PIC.ShapeProperties(new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = cx, Cy = cy }), new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
                { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
            { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U });
        ctx.Images++;
        return new W.Paragraph(pp, new W.Run(drawing));
    }

    private W.Table TableXml(DocBlock b, ExportContext ctx)
    {
        var t = new W.Table();
        var props = new W.TableProperties(new W.TableWidth { Type = W.TableWidthUnitValues.Pct, Width = "5000" },
            new W.TableBorders(new W.TopBorder { Val = W.BorderValues.Single, Size = 4 }, new W.BottomBorder { Val = W.BorderValues.Single, Size = 4 },
                new W.LeftBorder { Val = W.BorderValues.Single, Size = 4 }, new W.RightBorder { Val = W.BorderValues.Single, Size = 4 },
                new W.InsideHorizontalBorder { Val = W.BorderValues.Single, Size = 4 }, new W.InsideVerticalBorder { Val = W.BorderValues.Single, Size = 4 }));
        if (RightToLeft) props.Append(new W.BiDiVisual());
        t.Append(props);
        foreach (var row in b.Rows ?? [])
        {
            var tr = new W.TableRow();
            foreach (var cell in row)
            {
                var tc = new W.TableCell();
                foreach (var p in cell.DefaultIfEmpty(DocBlock.P(""))) tc.Append(p.Kind == BlockKind.Image ? ImageXml(p, ctx) : ParagraphXml(p, ctx));
                tr.Append(tc);
            }
            t.Append(tr);
        }
        return t;
    }

    private W.Paragraph ParagraphXml(DocBlock b, ExportContext ctx)
    {
        var rtl = b.RightToLeft ?? RightToLeft;
        var look = StyleLook[b.Style];
        var pp = new W.ParagraphProperties();
        if (b.List != ListKind.None) pp.Append(new W.NumberingProperties(new W.NumberingLevelReference { Val = 0 }, new W.NumberingId { Val = b.List == ListKind.Bullet ? 1 : 2 }));
        if (rtl) pp.Append(new W.BiDi());
        if (look.Outline is { } ol) pp.Append(new W.OutlineLevel { Val = ol });
        if (b.Style == ParaStyle.Quote) pp.Append(new W.Indentation { Start = "720" });
        // in a bidi paragraph "left" means start (= right)
        var jc = b.Align switch { ParaAlign.Center => W.JustificationValues.Center, ParaAlign.End => W.JustificationValues.Right, ParaAlign.Justify => W.JustificationValues.Both, _ => W.JustificationValues.Left };
        pp.Append(new W.Justification { Val = jc });
        var p = new W.Paragraph(pp);
        foreach (var r in b.Runs)
        {
            var rp = new W.RunProperties();
            if (r.Link is not null) rp.Append(new W.RunStyle { Val = "Hyperlink" });
            if (r.Bold || look.Bold) { rp.Append(new W.Bold()); rp.Append(new W.BoldComplexScript()); }
            if (r.Italic || b.Style == ParaStyle.Quote) { rp.Append(new W.Italic()); rp.Append(new W.ItalicComplexScript()); }
            if (r.Strike) rp.Append(new W.Strike());
            if (r.Underline || r.Link is not null) rp.Append(new W.Underline { Val = W.UnderlineValues.Single });
            if (r.Color is { Length: 7 } c) rp.Append(new W.Color { Val = c[1..] });
            else if (r.Link is not null) rp.Append(new W.Color { Val = "0563C1" });
            var half = ((int)Math.Round((r.Size ?? look.Size) * 2)).ToString(CultureInfo.InvariantCulture);
            rp.Append(new W.FontSize { Val = half }); rp.Append(new W.FontSizeComplexScript { Val = half });
            if (rtl) rp.Append(new W.RightToLeftText());

            var textEl = r.Deleted
                ? (OpenXmlElement)new W.DeletedText(r.Text) { Space = SpaceProcessingModeValues.Preserve }
                : new W.Text(r.Text) { Space = SpaceProcessingModeValues.Preserve };
            OpenXmlElement run = new W.Run(rp, textEl);
            if (r.Inserted)
                run = new W.InsertedRun(run) { Id = ctx.NextRevisionId++.ToString(), Author = r.RevisionAuthor ?? "", Date = RevDate(r.RevisionDate) };
            else if (r.Deleted)
                run = new W.DeletedRun(run) { Id = ctx.NextRevisionId++.ToString(), Author = r.RevisionAuthor ?? "", Date = RevDate(r.RevisionDate) };

            OpenXmlElement element;
            if (r.Link is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "file")
            {
                var rel = ctx.Main.AddHyperlinkRelationship(uri, true);
                element = new W.Hyperlink(run) { Id = rel.Id };
                ctx.Links++;
            }
            else
            {
                if (r.Link is not null) ctx.RejectedLinks++;
                element = run;
            }

            // review-comment range around the run + a superscript comment reference
            if (r.CommentId is { } cid) p.Append(new W.CommentRangeStart { Id = cid.ToString() });
            p.Append(element);
            if (r.CommentId is { } cid2)
            {
                p.Append(new W.CommentRangeEnd { Id = cid2.ToString() });
                p.Append(CommentRefRun(cid2));
            }
            // superscript footnote reference
            if (r.FootnoteId is { } fid) p.Append(FootnoteRefRun(fid));
        }
        return p;
    }

    private W.Run FootnoteRefRun(int id)
    {
        var rp = new W.RunProperties();
        if (RightToLeft) rp.Append(new W.RightToLeftText());
        return new W.Run(rp, new W.FootnoteReference { Id = id });
    }

    private W.Run CommentRefRun(int id)
    {
        var rp = new W.RunProperties();
        if (RightToLeft) rp.Append(new W.RightToLeftText());
        return new W.Run(rp, new W.CommentReference { Id = id.ToString() });
    }

    /// <summary>Converts an ISO-8601 revision timestamp to a Word DateTimeValue (or null).</summary>
    private static DocumentFormat.OpenXml.DateTimeValue? RevDate(string? iso)
    {
        if (iso is null || !System.DateTime.TryParse(iso, out var dt)) return null;
        return new DocumentFormat.OpenXml.DateTimeValue(dt);
    }

    private static void AddNumbering(MainDocumentPart main)
    {
        var np = main.AddNewPart<NumberingDefinitionsPart>();
        W.AbstractNum Abs(int id, W.NumberFormatValues fmt, string text) => new(
            new W.Level(new W.StartNumberingValue { Val = 1 }, new W.NumberingFormat { Val = fmt }, new W.LevelText { Val = text },
                new W.LevelJustification { Val = W.LevelJustificationValues.Left }, new W.PreviousParagraphProperties(new W.Indentation { Start = "720", Hanging = "360" })) { LevelIndex = 0 })
        { AbstractNumberId = id };
        np.Numbering = new W.Numbering(Abs(1, W.NumberFormatValues.Bullet, "•"), Abs(2, W.NumberFormatValues.Decimal, "%1."),
            new W.NumberingInstance(new W.AbstractNumId { Val = 1 }) { NumberID = 1 }, new W.NumberingInstance(new W.AbstractNumId { Val = 2 }) { NumberID = 2 });
    }

    // ================================================================ import
    public static DocModel ImportDocx(string path) => ImportDocx(path, out _);

    public static DocModel ImportDocx(string path, out CompatibilityReport report)
    {
        var rep = report = new CompatibilityReport();
        using var doc = WordprocessingDocument.Open(path, false);
        var main = doc.MainDocumentPart ?? throw new InvalidDataException("ملف DOCX لا يحتوي على متن.");
        var body = main.Document?.Body ?? throw new InvalidDataException("ملف DOCX لا يحتوي على متن.");
        var ctx = new ImportContext(main, main.NumberingDefinitionsPart?.Numbering, rep);

        // Sections: each paragraph-level sectPr defines the section that ENDS at that paragraph; the body-level
        // sectPr is the final section. Collect them in document order to reconstruct the section list.
        var pSects = body.ChildElements.OfType<W.Paragraph>()
            .Select(p => p.ParagraphProperties?.Descendants<W.SectionProperties>().FirstOrDefault())
            .Where(s => s is not null).ToList();
        var bodySect = body.Elements<W.SectionProperties>().LastOrDefault();
        var rtl = bodySect?.GetFirstChild<W.BiDi>() is not null;
        var m = new DocModel { Title = doc.PackageProperties.Title ?? "", RightToLeft = rtl };
        var allSetups = pSects.Select(s => ReadSectionSetup(s, main, rep, rtl)).ToList();
        if (bodySect is not null) allSetups.Add(ReadSectionSetup(bodySect, main, rep, rtl));
        m.Page = allSetups.FirstOrDefault() ?? new DocPageSetup { RightToLeft = rtl };
        if (allSetups.Count > 1) rep.Supported.Add($"{allSetups.Count} قسم (فواصل أقسام)");

        var sectIdx = -1;
        foreach (var el in body.ChildElements)
        {
            switch (el)
            {
                case W.Paragraph p:
                    var sectPr = p.ParagraphProperties?.Descendants<W.SectionProperties>().FirstOrDefault();
                    // a TOC field lives inside a paragraph
                    if (p.Descendants<W.SimpleField>().Any(IsTocField))
                    { m.Blocks.Add(ReadTocBlock(p, ctx)); break; }
                    if (p.Descendants<W.Break>().Any(br => br.Type?.Value == W.BreakValues.Page) && string.IsNullOrEmpty(p.InnerText) && !p.Descendants<W.Drawing>().Any() && sectPr is null)
                    { m.Blocks.Add(new DocBlock { Kind = BlockKind.PageBreak }); break; }
                    foreach (var blk in ReadParagraphBlocks(p, ctx)) m.Blocks.Add(blk);
                    if (sectPr is not null)
                    {
                        sectIdx++;
                        var next = sectIdx + 1 < allSetups.Count ? allSetups[sectIdx + 1] : new DocPageSetup { RightToLeft = rtl };
                        m.Blocks.Add(new DocBlock { Kind = BlockKind.SectionBreak, NextSection = next });
                    }
                    break;
                case W.Table t:
                    m.Blocks.Add(ReadTable(t, ctx));
                    break;
                case W.SimpleField sf when IsTocField(sf):
                    m.Blocks.Add(ReadTocBlock(sf, ctx));
                    break;
                case W.SdtBlock sdt:
                    if (IsTocSdt(sdt)) m.Blocks.Add(ReadTocBlock(sdt, ctx));
                    else
                    {
                        ctx.Count("عنصر محتوى منظم (غير الفهرس) نُقل كنص عادي");
                        foreach (var p in sdt.Descendants<W.Paragraph>()) foreach (var blk in ReadParagraphBlocks(p, ctx)) m.Blocks.Add(blk);
                    }
                    break;
                case W.SectionProperties: break;
                default:
                    if (el.LocalName is not ("bookmarkStart" or "bookmarkEnd" or "proofErr" or "permStart" or "permEnd")) ctx.Count($"عنصر غير مدعوم ({el.LocalName})");
                    break;
            }
        }

        // rebuild TOC entries from the document's headings so they always match the actual content
        foreach (var b in m.Blocks.Where(b => b.Kind == BlockKind.Toc)) b.TocEntries = m.BuildToc();

        // whole-document features now imported
        if (main.FootnotesPart?.Footnotes is { } fnPart)
        {
            foreach (var f in fnPart.Elements<W.Footnote>().Where(x => x.Id?.Value is > 0))
            {
                var text = string.Concat(f.Descendants<W.Text>().Select(t => t.Text));
                m.Footnotes.Add(new DocFootnote { Id = (int)f.Id!.Value, Text = text });
            }
            if (m.Footnotes.Count > 0) rep.Supported.Add($"{m.Footnotes.Count} حاشية سفلية");
        }
        if (main.EndnotesPart?.Endnotes?.Elements<W.Endnote>().Count(f => f.Id?.Value > 0) is > 0 and var en) rep.Warnings.Add($"{en} تعليق ختامي (endnote) لم يُستورد (الحواشي السفلية فقط مدعومة).");
        if (main.WordprocessingCommentsPart?.Comments is { } cmPart)
        {
            foreach (var c in cmPart.Elements<W.Comment>())
            {
                var text = string.Concat(c.Descendants<W.Text>().Select(t => t.Text));
                m.Comments.Add(new DocComment { Id = int.TryParse(c.Id?.Value, out var cid) ? cid : 0, Author = c.Author?.Value ?? "", Text = text });
            }
            if (m.Comments.Count > 0) rep.Supported.Add($"{m.Comments.Count} تعليق مراجعة");
        }
        if (main.DocumentSettingsPart?.Settings?.GetFirstChild<W.TrackRevisions>() is not null) { m.TrackChanges = true; rep.Supported.Add("تتبع التغييرات"); }
        if (main.VbaProjectPart is not null || path.EndsWith(".docm", StringComparison.OrdinalIgnoreCase)) rep.Warnings.Add("الملف يحتوي وحدات ماكرو (VBA): لا تُستورد ولا تُنفَّذ أبداً.");
        foreach (var (what, n) in ctx.Unsupported) rep.Warnings.Add($"{n} × {what}.");

        rep.Supported.Add($"{m.Blocks.Count(b => b.Kind == BlockKind.Paragraph)} فقرة بالتنسيق والعناوين والقوائم واتجاه النص");
        var tables = m.Blocks.Count(b => b.Kind == BlockKind.Table);
        if (tables > 0) rep.Supported.Add($"{tables} جدول");
        if (ctx.Images > 0) rep.Supported.Add($"{ctx.Images} صورة");
        if (ctx.Links > 0) rep.Supported.Add($"{ctx.Links} رابط (لا يُفتح تلقائياً)");
        rep.Supported.Add("إعداد الصفحة" + (m.Page.Header is not null || m.Page.Footer is not null || m.Page.PageNumbers ? " والرأس والتذييل وترقيم الصفحات" : ""));
        return m;
    }

    private sealed class ImportContext(MainDocumentPart main, W.Numbering? numbering, CompatibilityReport report)
    {
        public MainDocumentPart Main { get; } = main;
        public W.Numbering? Numbering { get; } = numbering;
        public CompatibilityReport Report { get; } = report;
        public int Images;
        public int Links;
        public Dictionary<string, int> Unsupported { get; } = [];
        public void Count(string what) => Unsupported[what] = Unsupported.GetValueOrDefault(what) + 1;
    }

    private sealed record Rev(bool Inserted, bool Deleted, string? Author, DateTime? Date);

    private static bool IsTocField(W.SimpleField sf) => (sf.Instruction?.Value ?? "").Trim().StartsWith("TOC", StringComparison.OrdinalIgnoreCase);

    private static bool IsTocSdt(W.SdtBlock sdt) =>
        string.Equals(sdt.Descendants<W.DocPartGallery>().FirstOrDefault()?.Val?.Value, "Table of Contents", StringComparison.OrdinalIgnoreCase)
        || sdt.Descendants<W.SimpleField>().Any(IsTocField);

    /// <summary>Reads a TOC (field or content control) into a Toc block. Entries are rebuilt from the document's
    /// headings after the full body is imported (see ImportDocx), so they always match the actual headings.</summary>
    private static DocBlock ReadTocBlock(OpenXmlElement root, ImportContext ctx)
    {
        return new DocBlock { Kind = BlockKind.Toc };
    }

    /// <summary>Reads a section's page setup (paper, margins, header/footer, page numbers) from a Word section properties element.</summary>
    private static DocPageSetup ReadSectionSetup(W.SectionProperties? sect, MainDocumentPart main, CompatibilityReport rep, bool rtl)
    {
        var setup = new DocPageSetup { RightToLeft = rtl };
        if (sect is null) return setup;
        var size = sect.GetFirstChild<W.PageSize>();
        if (size?.Width?.Value is { } w && size.Height?.Value is { } h)
        {
            double wPt = w / 20.0, hPt = h / 20.0;
            var landscape = wPt > hPt;
            var (pw, ph) = landscape ? (hPt, wPt) : (wPt, hPt);
            setup.Landscape = landscape;
            setup.Paper = Near(pw, ph, 841.89, 1190.55) ? "A3" : Near(pw, ph, 419.53, 595.28) ? "A5" : Near(pw, ph, 612, 792) ? "Letter" : Near(pw, ph, 612, 1008) ? "Legal" : "A4";
            if (!Near(pw, ph, 595.28, 841.89) && setup.Paper == "A4") rep.Warnings.Add($"حجم صفحة مخصص ({pw:0}×{ph:0} نقطة) حُوّل إلى A4.");
        }
        if (sect.GetFirstChild<W.PageMargin>() is { } mg)
        {
            double Mm(double twips) => Math.Round(twips / TwipPerMm, 1);
            if (mg.Top?.Value is { } t) setup.MarginTopMm = Mm(Math.Abs(t));
            if (mg.Bottom?.Value is { } b) setup.MarginBottomMm = Mm(Math.Abs(b));
            if (mg.Left?.Value is { } l) { if (rtl) setup.MarginEndMm = Mm(l); else setup.MarginStartMm = Mm(l); }
            if (mg.Right?.Value is { } r) { if (rtl) setup.MarginStartMm = Mm(r); else setup.MarginEndMm = Mm(r); }
        }
        if (sect.GetFirstChild<W.Columns>()?.ColumnCount?.Value is > 1) rep.Warnings.Add("تخطيط الأعمدة المتعددة لم يُنقل (يظهر النص في عمود واحد).");
        string? HfText(OpenXmlCompositeElement? root, out bool hasPage, out bool other)
        {
            hasPage = false; other = false;
            if (root is null) return null;
            var instr = string.Concat(root.Descendants<W.SimpleField>().Select(f => f.Instruction?.Value ?? "")) + string.Concat(root.Descendants<W.FieldCode>().Select(f => f.Text));
            hasPage = instr.Contains("PAGE", StringComparison.OrdinalIgnoreCase);
            other = root.Descendants<W.Drawing>().Any() || root.Descendants<W.Table>().Any();
            var sb = new StringBuilder();
            foreach (var p in root.Elements<W.Paragraph>())
            {
                var line = string.Concat(p.Elements<W.Run>().SelectMany(r => r.Elements<W.Text>()).Select(t => t.Text)).Trim();
                if (line.Length > 0) { if (sb.Length > 0) sb.Append(" — "); sb.Append(line); }
            }
            return sb.Length == 0 ? null : sb.ToString();
        }
        var hdrRef = sect.Elements<W.HeaderReference>().FirstOrDefault(r => r.Type?.Value == W.HeaderFooterValues.Default) ?? sect.Elements<W.HeaderReference>().FirstOrDefault();
        var ftrRef = sect.Elements<W.FooterReference>().FirstOrDefault(r => r.Type?.Value == W.HeaderFooterValues.Default) ?? sect.Elements<W.FooterReference>().FirstOrDefault();
        if (hdrRef?.Id?.Value is { } hid && main.GetPartById(hid) is HeaderPart hp)
        {
            setup.Header = HfText(hp.Header, out var pg, out var other);
            if (pg) setup.PageNumbers = true;
            if (other) rep.Warnings.Add("رأس الصفحة يحتوي صوراً أو جداول لم تُنقل (نُقل النص فقط).");
        }
        if (ftrRef?.Id?.Value is { } fid && main.GetPartById(fid) is FooterPart fp)
        {
            var text = HfText(fp.Footer, out var pg, out var other);
            if (pg) { setup.PageNumbers = true; text = text?.Replace("صفحة", "").Replace("من", "").Trim(' ', '—', '-', '1', '2', '3', '4', '5', '6', '7', '8', '9', '0'); }
            setup.Footer = string.IsNullOrWhiteSpace(text) ? null : text;
            if (other) rep.Warnings.Add("تذييل الصفحة يحتوي صوراً أو جداول لم تُنقل (نُقل النص فقط).");
        }
        if (sect.Elements<W.HeaderReference>().Any(r => r.Type?.Value is { } v && v != W.HeaderFooterValues.Default) || sect.Elements<W.FooterReference>().Any(r => r.Type?.Value is { } v && v != W.HeaderFooterValues.Default))
            rep.Warnings.Add("رؤوس/تذييلات مختلفة للصفحة الأولى أو الزوجية لم تُنقل (يُستخدم الرأس/التذييل العادي).");
        return setup;
        static bool Near(double w, double h, double ew, double eh) => Math.Abs(w - ew) < 6 && Math.Abs(h - eh) < 6;
    }

    private static DocBlock ReadTable(W.Table t, ImportContext ctx)
    {
        if (t.Descendants<W.GridSpan>().Any(g => g.Val?.Value > 1) || t.Descendants<W.VerticalMerge>().Any()) ctx.Count("خلايا جدول مدمجة نُقلت كخلايا منفصلة");
        if (t.Descendants<W.Table>().Any()) ctx.Count("جدول متداخل نُقل نصه فقط");
        return new DocBlock
        {
            Kind = BlockKind.Table,
            Rows = t.Elements<W.TableRow>().Select(r => r.Elements<W.TableCell>().Select(c =>
                c.Elements<W.Paragraph>().SelectMany(cp => ReadParagraphBlocks(cp, ctx)).ToList()).ToList()).ToList()
        };
    }

    /// <summary>A Word paragraph becomes a paragraph block, plus image blocks for inline pictures (in reading order).</summary>
    private static List<DocBlock> ReadParagraphBlocks(W.Paragraph p, ImportContext ctx)
    {
        var result = new List<DocBlock>();
        var pp = p.ParagraphProperties;
        var b = new DocBlock { RightToLeft = pp?.BiDi is not null ? true : null };
        var styleId = pp?.ParagraphStyleId?.Val?.Value ?? "";
        var outline = pp?.OutlineLevel?.Val?.Value;
        b.Style = styleId.StartsWith("Heading1", StringComparison.OrdinalIgnoreCase) || outline == 0 ? ParaStyle.Heading1
            : styleId.StartsWith("Heading2", StringComparison.OrdinalIgnoreCase) || outline == 1 ? ParaStyle.Heading2
            : styleId.StartsWith("Heading3", StringComparison.OrdinalIgnoreCase) || outline == 2 ? ParaStyle.Heading3
            : styleId.Equals("Title", StringComparison.OrdinalIgnoreCase) ? ParaStyle.Title
            : styleId.StartsWith("Quote", StringComparison.OrdinalIgnoreCase) ? ParaStyle.Quote : ParaStyle.Normal;
        if (outline is > 2 and < 9 || styleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) && b.Style == ParaStyle.Normal) { b.Style = ParaStyle.Heading3; ctx.Count("عنوان بمستوى أعمق من 3 حُوّل إلى «عنوان 3»"); }
        var jc = pp?.Justification?.Val?.Value;
        b.Align = jc == W.JustificationValues.Center ? ParaAlign.Center : jc == W.JustificationValues.Right || jc == W.JustificationValues.End ? ParaAlign.End : jc == W.JustificationValues.Both ? ParaAlign.Justify : ParaAlign.Start;
        if (pp?.NumberingProperties?.NumberingId?.Val?.Value is { } numId && numId != 0)
        {
            var inst = ctx.Numbering?.Elements<W.NumberingInstance>().FirstOrDefault(n => n.NumberID?.Value == numId);
            var abs = ctx.Numbering?.Elements<W.AbstractNum>().FirstOrDefault(a => a.AbstractNumberId?.Value == inst?.AbstractNumId?.Val?.Value);
            var fmt = abs?.Elements<W.Level>().FirstOrDefault()?.NumberingFormat?.Val?.Value;
            b.List = fmt == W.NumberFormatValues.Bullet ? ListKind.Bullet : ListKind.Number;
            if ((pp.NumberingProperties.NumberingLevelReference?.Val?.Value ?? 0) > 0) ctx.Count("مستوى قائمة متداخل حُوّل إلى المستوى الأول");
        }

        void ReadRun(W.Run r, string? link, Rev? rev)
        {
            var rp = r.RunProperties;
            var text = new StringBuilder();
            foreach (var c in r.ChildElements)
            {
                switch (c)
                {
                    case W.Text t: text.Append(t.Text); break;
                    case W.TabChar: text.Append('\t'); break;
                    case W.Break { Type: null }: text.Append('\n'); break;
                    case W.Drawing d:
                        if (text.Length > 0) { AddText(text.ToString(), rp, link, rev); text.Clear(); }
                        if (ReadDrawing(d, ctx) is { } img) { FlushParagraph(); img.Align = b.Align; img.RightToLeft = b.RightToLeft; result.Add(img); }
                        break;
                    case W.Picture p:
                        if (text.Length > 0) { AddText(text.ToString(), rp, link, rev); text.Clear(); }
                        if (ReadShape(p, ctx) is { } shp2) { FlushParagraph(); shp2.Align = b.Align; shp2.RightToLeft = b.RightToLeft; result.Add(shp2); }
                        else ctx.Count("صورة بصيغة VML قديمة لم تُستورد");
                        break;
                    case W.FootnoteReference fref when fref.Id?.Value is { } fid && fid > 0:
                        if (text.Length > 0) { AddText(text.ToString(), rp, link, rev); text.Clear(); }
                        b.Runs.Add(new DocRun { FootnoteId = (int)fid });
                        break;
                    case W.EndnoteReference eref when eref.Id?.Value is { } eid && eid > 0:
                        if (text.Length > 0) { AddText(text.ToString(), rp, link, rev); text.Clear(); }
                        b.Runs.Add(new DocRun { Text = "*" });
                        ctx.Count("مرجع تعليق ختامي (endnote) نُقل كعلامة نصية");
                        break;
                    case W.CommentReference cref when cref.Id?.Value is { } cid:
                        if (text.Length > 0) { AddText(text.ToString(), rp, link, rev); text.Clear(); }
                        b.Runs.Add(new DocRun { CommentId = int.TryParse(cid, out var ci) ? ci : 0 });
                        break;
                    case W.EmbeddedObject: ctx.Count("كائن مضمّن (OLE) لم يُستورد"); break;
                    case W.FieldChar or W.FieldCode or W.RunProperties or W.LastRenderedPageBreak or W.SoftHyphen or W.NoBreakHyphen: break;
                    case W.DeletedText dt:
                        if (text.Length > 0) { AddText(text.ToString(), rp, link, rev); text.Clear(); }
                        if (dt.Text.Length > 0) b.Runs.Add(new DocRun { Text = dt.Text, Deleted = true, RevisionAuthor = rev?.Author, RevisionDate = rev?.Date?.ToString("o", CultureInfo.InvariantCulture) });
                        break;
                    case W.SymbolChar: ctx.Count("رمز من خط خاص (Symbol) لم يُنقل"); break;
                    default:
                        if (c.LocalName == "pict" && ReadShape(c, ctx) is { } shp) { FlushParagraph(); shp.Align = b.Align; shp.RightToLeft = b.RightToLeft; result.Add(shp); }
                        else if (c.LocalName == "AlternateContent") ctx.Count("شكل/مربع نص (DrawingML) معقد لم يُستورد");
                        break;
                }
            }
            if (text.Length > 0) AddText(text.ToString(), rp, link, rev);
        }
        void AddText(string text, W.RunProperties? rp, string? link, Rev? rev) => b.Runs.Add(new DocRun
        {
            Text = text, Bold = rp?.Bold is not null && rp.Bold.Val?.Value != false, Italic = rp?.Italic is not null && rp.Italic.Val?.Value != false,
            Underline = link is null && rp?.Underline?.Val?.Value is { } u && u != W.UnderlineValues.None,
            Strike = rp?.Strike is not null && rp.Strike.Val?.Value != false,
            Size = double.TryParse(rp?.FontSize?.Val?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var hs) ? hs / 2 : null,
            Color = link is null && rp?.Color?.Val?.Value is { Length: 6 } col && col != "000000" ? "#" + col : null,
            Link = link,
            Inserted = rev?.Inserted ?? false, Deleted = rev?.Deleted ?? false,
RevisionAuthor = rev?.Author, RevisionDate = rev?.Date?.ToString("o", CultureInfo.InvariantCulture)
        });
        void FlushParagraph()
        {
            if (b.Runs.Count == 0) return;
            result.Add(b);
            b = new DocBlock { RightToLeft = b.RightToLeft, Align = b.Align, Style = b.Style };
        }

        var commentRanges = new Dictionary<string, int>();
        foreach (var child in p.ChildElements)
        {
            switch (child)
            {
                case W.Run r: ReadRun(r, null, null); break;
                case W.Hyperlink h:
                    string? url = null;
                    if (h.Id?.Value is { } rid) url = ctx.Main.HyperlinkRelationships.FirstOrDefault(x => x.Id == rid)?.Uri.ToString();
                    else if (h.Anchor?.Value is { } anchor) { ctx.Count("رابط داخلي (إشارة مرجعية) نُقل كنص"); }
                    if (url is not null) ctx.Links++;
                    foreach (var r in h.Elements<W.Run>()) ReadRun(r, url, null);
                    break;
                case W.InsertedRun ins:
                    foreach (var r in ins.Elements<W.Run>()) ReadRun(r, null, new Rev(true, false, ins.Author?.Value, ins.Date?.Value));
                    break;
                case W.DeletedRun del:
                    foreach (var r in del.Elements<W.Run>()) ReadRun(r, null, new Rev(false, true, del.Author?.Value, del.Date?.Value));
                    break;
                case W.SimpleField sf:
                    ctx.Count($"حقل ({(sf.Instruction?.Value ?? "").Trim().Split(' ').FirstOrDefault()}) نُقلت نتيجته كنص");
                    foreach (var r in sf.Elements<W.Run>()) ReadRun(r, null, null);
                    break;
                case W.SdtRun sdt:
                    foreach (var r in sdt.Descendants<W.Run>()) ReadRun(r, null, null);
                    break;
                case W.CommentRangeStart crs when crs.Id?.Value is { } id:
                    commentRanges[id] = b.Runs.Count;
                    break;
                case W.CommentRangeEnd cre when cre.Id?.Value is { } id2:
                    if (commentRanges.TryGetValue(id2, out var start)) MarkCommentRuns(b, start, id2);
                    break;
                case W.ParagraphProperties or W.BookmarkStart or W.BookmarkEnd or W.ProofError: break;
                default:
                    if (child.LocalName is "oMath" or "oMathPara") ctx.Count("معادلة رياضية لم تُستورد");
                    else ctx.Count($"عنصر فقرة غير مدعوم ({child.LocalName})");
                    break;
            }
        }
        // the paragraph itself (also empty paragraphs, which keep spacing), unless it only held images
        if (b.Runs.Count > 0 || result.Count == 0) result.Add(b);
        return result;
    }

    /// <summary>Marks the runs of a comment range (start run index to end) with the comment id.</summary>
    private static void MarkCommentRuns(DocBlock b, int start, string commentId)
    {
        if (int.TryParse(commentId, out var cid))
            for (int i = start; i < b.Runs.Count; i++)
                b.Runs[i].CommentId = cid;
    }

    private static DocBlock? ReadDrawing(W.Drawing d, ImportContext ctx)
    {
        var blip = d.Descendants<A.Blip>().FirstOrDefault();
        if (blip?.Embed?.Value is not { } rid) { ctx.Count("رسم أو مخطط (Chart/SmartArt) لم يُستورد"); return null; }
        if (ctx.Main.GetPartById(rid) is not ImagePart part) { ctx.Count("صورة مرتبطة خارجياً لم تُستورد"); return null; }
        using var s = part.GetStream();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var bytes = ms.ToArray();
        if (DocBlock.DetectImageType(bytes) is null) { ctx.Count($"صورة بصيغة غير مدعومة ({part.ContentType}) لم تُستورد"); return null; }
        if (bytes.Length > DocBlock.MaxImageBytes) { ctx.Count("صورة أكبر من 10 م.ب لم تُستورد"); return null; }
        var ext = d.Descendants<DW.Extent>().FirstOrDefault();
        double w = ext?.Cx?.Value is { } cx ? cx / (double)EmuPerPt : 200, h = ext?.Cy?.Value is { } cy ? cy / (double)EmuPerPt : 150;
        if (d.Anchor is not null) ctx.Count("صورة عائمة نُقلت كصورة ضمن النص");
        var alt = d.Descendants<DW.DocProperties>().FirstOrDefault()?.Description?.Value;
        ctx.Images++;
        return DocBlock.Image(bytes, w, h, string.IsNullOrWhiteSpace(alt) ? null : alt);
    }

    /// <summary>Reads a VML shape (w:pict wrapping v:rect/v:line) into a DocShape block.</summary>
    private static DocBlock? ReadShape(OpenXmlElement pict, ImportContext ctx)
    {
        // the VML shape element is a child of w:pict (local name rect/line/ovals/...)
        var vml = pict.Elements().FirstOrDefault(e => e.LocalName is "rect" or "line" or "oval" or "roundrect");
        if (vml is null) { ctx.Count("رسم VML غير مدعوم لم يُستورد"); return null; }
        var style = string.Concat(vml.GetAttributes().Where(a => a.LocalName == "style").Select(a => a.Value));
        var w = ParsePt(style, "width");
        var h = ParsePt(style, "height");
        var fill = string.Concat(vml.GetAttributes().Where(a => a.LocalName == "fillcolor").Select(a => a.Value));
        var text = string.Concat(pict.Descendants().Where(e => e.LocalName == "t").Select(e => e.InnerText));
        var geom = vml.LocalName == "line" ? "line" : "rectangle";
        ctx.Report.Supported.Add("شكل (VML)");
        return new DocBlock { Kind = BlockKind.Shape, Align = ParaAlign.Start,
            Shape = new DocShape { Geometry = geom, WidthPt = w, HeightPt = h, Fill = fill, Text = text } };
    }

    private static double ParsePt(string style, string prop)
    {
        var idx = style.IndexOf(prop + ":", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return 60;
        var rest = style[(idx + prop.Length + 1)..];
        var end = rest.IndexOfAny([';', ' ', '\t']);
        var val = end < 0 ? rest : rest[..end];
        val = val.Trim().Replace("pt", "").Trim();
        return double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 60;
    }
}
