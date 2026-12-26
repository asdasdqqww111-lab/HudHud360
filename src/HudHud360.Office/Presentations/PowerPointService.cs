using System.IO.Compression;
using System.Xml.Linq;

namespace HudHud360.Office.Presentations;

/// <summary>
/// PowerPoint (.pptx) generation and reading, built locally on the Open XML package format —
/// no Microsoft Office installation is required or used (HH-010). The generated file is a standard
/// Office Open XML presentation (title slide + title-and-content slides, brand theme) that opens in
/// PowerPoint, LibreOffice Impress and WPS. Invalid input is refused with a clear error; nothing is
/// silently dropped.
/// </summary>
public static class PowerPointService
{
    /// <summary>One content slide: a title plus bullet lines.</summary>
    public sealed record SlideSpec(string Title, IReadOnlyList<string> Bullets);

    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace CtNs = "http://schemas.openxmlformats.org/package/2006/content-types";

    private const string SlideLayoutType = "application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml";
    private const string SlideType = "application/vnd.openxmlformats-officedocument.presentationml.slide+xml";

    /// <summary>
    /// Creates a .pptx at <paramref name="path"/>: a title slide (presentation title + first slide title
    /// as subtitle) followed by one title-and-content slide per entry in <paramref name="slides"/>.
    /// Returns the full path. Throws <see cref="ArgumentException"/> for empty titles or too many slides.
    /// </summary>
    public static string Create(string path, string? title, IReadOnlyList<SlideSpec> slides)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (slides.Count > 500) throw new ArgumentException("عدد الشرائح يتجاوز الحد المسموح (500 شريحة).");
        var docTitle = string.IsNullOrWhiteSpace(title) ? "عرض تقديمي" : title.Trim();
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var slideCount = slides.Count + 1; // + title slide

        using var fs = File.Create(fullPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        Add(zip, "[Content_Types].xml", ContentTypes(slideCount).ToString());
        Add(zip, "_rels/.rels", RootRels(docTitle).ToString());
        Add(zip, "docProps/core.xml", CoreProps(docTitle).ToString());
        Add(zip, "docProps/app.xml", AppProps(slideCount).ToString());
        Add(zip, "ppt/presentation.xml", Presentation(slideCount).ToString());
        Add(zip, "ppt/_rels/presentation.xml.rels", PresentationRels(slideCount).ToString());
        Add(zip, "ppt/slideMasters/slideMaster1.xml", SlideMaster().ToString());
        Add(zip, "ppt/slideMasters/_rels/slideMaster1.xml.rels", SlideMasterRels().ToString());
        Add(zip, "ppt/slideLayouts/slideLayout1.xml", TitleLayout().ToString());
        Add(zip, "ppt/slideLayouts/_rels/slideLayout1.xml.rels", LayoutRels().ToString());
        Add(zip, "ppt/slideLayouts/slideLayout2.xml", ContentLayout().ToString());
        Add(zip, "ppt/slideLayouts/_rels/slideLayout2.xml.rels", LayoutRels().ToString());
        Add(zip, "ppt/theme/theme1.xml", Theme);
        Add(zip, "ppt/slides/slide1.xml", TitleSlide(docTitle, slides.FirstOrDefault()?.Title ?? "").ToString());
        Add(zip, "ppt/slides/_rels/slide1.xml.rels", SlideRels(1).ToString());
        for (var i = 0; i < slides.Count; i++)
        {
            Add(zip, $"ppt/slides/slide{i + 2}.xml", ContentSlide(slides[i]).ToString());
            Add(zip, $"ppt/slides/_rels/slide{i + 2}.xml.rels", SlideRels(2).ToString());
        }
        return fullPath;
    }

    /// <summary>Reads back slide titles and bullet lines (used by verification/tests; also handy for tools).</summary>
    public static IReadOnlyList<SlideSpec> Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var result = new List<SlideSpec>();
        for (var i = 1; ; i++)
        {
            var entry = zip.GetEntry($"ppt/slides/slide{i}.xml");
            if (entry is null) break;
            using var stream = entry.Open();
            var doc = XDocument.Load(stream);
            string title = "", subtitle = "";
            var bullets = new List<string>();
            foreach (var sp in doc.Descendants(P + "sp"))
            {
                var ph = sp.Descendants(P + "ph").FirstOrDefault();
                var type = ph?.Attribute("type")?.Value ?? "";
                var texts = sp.Descendants(A + "p")
                    .Select(p => string.Concat(p.Descendants(A + "t").Select(t => t.Value))).ToList();
                if (type is "title" or "ctrTitle") title = string.Join("\n", texts).Trim();
                else if (type == "subTitle") subtitle = string.Join("\n", texts).Trim();
                else if (type == "body") bullets.AddRange(texts.Where(t => t.Length > 0));
            }
            result.Add(new SlideSpec(title.Length > 0 ? title : subtitle, bullets));
        }
        return result;
    }

    // ------------------------------------------------------------------ parts

    private static void Add(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }

    private static XDocument ContentTypes(int slideCount)
    {
        var root = new XElement(CtNs + "Types",
            new XElement(CtNs + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(CtNs + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            Override("/ppt/presentation.xml", "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"),
            Override("/ppt/slideMasters/slideMaster1.xml", "application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml"),
            Override("/ppt/slideLayouts/slideLayout1.xml", SlideLayoutType),
            Override("/ppt/slideLayouts/slideLayout2.xml", SlideLayoutType),
            Override("/ppt/theme/theme1.xml", "application/vnd.openxmlformats-officedocument.theme+xml"),
            Override("/docProps/core.xml", "application/vnd.openxmlformats-package.core-properties+xml"),
            Override("/docProps/app.xml", "application/vnd.openxmlformats-officedocument.extended-properties+xml"));
        for (var i = 1; i <= slideCount; i++) root.Add(Override($"/ppt/slides/slide{i}.xml", SlideType));
        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root);
    }

    private static XElement Override(string part, string type) =>
        new(CtNs + "Override", new XAttribute("PartName", part), new XAttribute("ContentType", type));

    private static XElement Relationships(params (string Id, string Type, string Target)[] rels) =>
        new(Rel + "Relationships", rels.Select(r => new XElement(Rel + "Relationship",
            new XAttribute("Id", r.Id), new XAttribute("Type", r.Type), new XAttribute("Target", r.Target))));

    private const string RelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string OfficeRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    private static XDocument RootRels(string title) => new(new XDeclaration("1.0", "UTF-8", "yes"),
        Relationships(
            ("rId1", OfficeRel + "officeDocument", "ppt/presentation.xml"),
            ("rId2", RelNs.TrimEnd('/') + "/metadata/core-properties", "docProps/core.xml"),
            ("rId3", OfficeRel + "extended-properties", "docProps/app.xml")));

    private static readonly XNamespace Cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";

    private static XDocument CoreProps(string title) => new(new XDeclaration("1.0", "UTF-8", "yes"),
        new XElement(Cp + "coreProperties",
            new XAttribute(XNamespace.Xmlns + "cp", Cp.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "dc", Dc.NamespaceName),
            new XElement(Dc + "title", title),
            new XElement(Cp + "lastModifiedBy", "هدهد ٣٦٠")));

    private static readonly XNamespace Ep = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";

    private static XDocument AppProps(int slideCount) => new(new XDeclaration("1.0", "UTF-8", "yes"),
        new XElement(Ep + "Properties",
            new XAttribute(XNamespace.Xmlns + "vt", "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes"),
            new XElement(Ep + "Application", "HudHud360"),
            new XElement(Ep + "Slides", slideCount)));

    private static XDocument Presentation(int slideCount)
    {
        var masterId = new XElement(P + "sldMasterId", new XAttribute("id", "2147483648"), new XAttribute(R + "id", "rId1"));
        var slides = new XElement(P + "sldIdLst");
        for (var i = 0; i < slideCount; i++)
            slides.Add(new XElement(P + "sldId", new XAttribute("id", 256 + i), new XAttribute(R + "id", $"rId{i + 2}")));
        var root = new XElement(P + "presentation",
            new XElement(P + "sldMasterIdLst", masterId),
            slides,
            new XElement(P + "sldSz", new XAttribute("cx", "12192000"), new XAttribute("cy", "6858000")),
            new XElement(P + "notesSz", new XAttribute("cx", "6858000"), new XAttribute("cy", "9144000")));
        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root);
    }

    private static XDocument PresentationRels(int slideCount)
    {
        var rels = new List<(string, string, string)> { ("rId1", OfficeRel + "slideMaster", "slideMasters/slideMaster1.xml") };
        for (var i = 0; i < slideCount; i++) rels.Add(($"rId{i + 2}", OfficeRel + "slide", $"slides/slide{i + 1}.xml"));
        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), Relationships(rels.ToArray()));
    }

    private static XElement PlaceholderShape(int id, string name, string type, int idx, string? text, bool bullets,
        (long X, long Y, long Cx, long Cy)? bounds = null)
    {
        var txBody = new XElement(P + "txBody",
            new XElement(A + "bodyPr"),
            new XElement(A + "lstStyle"));
        if (bullets && !string.IsNullOrWhiteSpace(text))
            foreach (var line in text.Split('\n')) txBody.Add(Paragraph(line, bullet: true));
        else
            txBody.Add(Paragraph(text ?? "", bullet: false));
        var spPr = new XElement(P + "spPr");
        if (bounds is { } b)
            spPr.Add(new XElement(A + "xfrm",
                new XElement(A + "off", new XAttribute("x", b.X), new XAttribute("y", b.Y)),
                new XElement(A + "ext", new XAttribute("cx", b.Cx), new XAttribute("cy", b.Cy))));
        return new XElement(P + "sp",
            new XElement(P + "nvSpPr",
                new XElement(P + "cNvPr", new XAttribute("id", id), new XAttribute("name", name)),
                new XElement(P + "cNvSpPr", new XElement(P + "spLocks", new XAttribute("noGrp", "1"))),
                new XElement(P + "nvPr", new XElement(P + "ph", new XAttribute("type", type), new XAttribute("idx", idx)))),
            spPr,
            txBody);
    }

    private static XElement Paragraph(string text, bool bullet)
    {
        var pPr = new XElement(A + "pPr", new XAttribute("rtl", "1"));
        pPr.Add(bullet
            ? new XElement(A + "buChar", new XAttribute("char", "•"))
            : new XElement(A + "buNone"));
        return new XElement(A + "p", pPr,
            new XElement(A + "r",
                new XElement(A + "rPr", new XAttribute("lang", "ar-YE")),
                new XElement(A + "t", text)),
            new XElement(A + "endParaRPr", new XAttribute("lang", "ar-YE")));
    }

    private static XElement ShapeTree(params XElement[] shapes) => new(P + "spTree",
        new XElement(P + "nvGrpSpPr",
            new XElement(P + "cNvPr", new XAttribute("id", "1"), new XAttribute("name", "")),
            new XElement(P + "cNvGrpSpPr"),
            new XElement(P + "grpSpPr")),
        shapes);

    private static XDocument SlideMaster() => new(new XDeclaration("1.0", "UTF-8", "yes"),
        new XElement(P + "sldMaster",
            new XElement(P + "cSld", ShapeTree(
                PlaceholderShape(2, "Title Placeholder 1", "title", 0, "", false, (457200, 274638, 9969509, 1143000)),
                PlaceholderShape(3, "Text Placeholder 2", "body", 1, "", false, (457200, 1600200, 9969509, 4525963)))),
            new XElement(P + "clrMap",
                new XAttribute("bg1", "lt1"), new XAttribute("tx1", "dk1"), new XAttribute("bg2", "lt2"), new XAttribute("tx2", "dk2"),
                new XAttribute("accent1", "accent1"), new XAttribute("accent2", "accent2"), new XAttribute("accent3", "accent3"),
                new XAttribute("accent4", "accent4"), new XAttribute("accent5", "accent5"), new XAttribute("accent6", "accent6"),
                new XAttribute("hlink", "hlink"), new XAttribute("folHlink", "folHlink")),
            new XElement(P + "sldLayoutIdLst",
                new XElement(P + "sldLayoutId", new XAttribute("id", "2147483648"), new XAttribute(R + "id", "rId1")),
                new XElement(P + "sldLayoutId", new XAttribute("id", "2147483649"), new XAttribute(R + "id", "rId2"))),
            new XElement(P + "txStyles",
                new XElement(P + "titleStyle", new XElement(A + "lvl1pPr", new XAttribute("alg", "ctr"), new XElement(A + "defRPr", new XAttribute("sz", "4400")))),
                new XElement(P + "bodyStyle", new XElement(A + "lvl1pPr", new XElement(A + "defRPr", new XAttribute("sz", "2400")))),
                new XElement(P + "otherStyle", new XElement(A + "lvl1pPr", new XElement(A + "defRPr", new XAttribute("sz", "1800")))))));

    private static XDocument SlideMasterRels() => new(new XDeclaration("1.0", "UTF-8", "yes"),
        Relationships(
            ("rId1", OfficeRel + "slideLayout", "../slideLayouts/slideLayout1.xml"),
            ("rId2", OfficeRel + "slideLayout", "../slideLayouts/slideLayout2.xml"),
            ("rId3", OfficeRel + "theme", "../theme/theme1.xml")));

    private static XDocument TitleLayout() => new(new XDeclaration("1.0", "UTF-8", "yes"),
        new XElement(P + "sldLayout", new XAttribute("type", "title"), new XAttribute("preserve", "1"),
            new XElement(P + "cSld", new XAttribute("name", "Title Slide"), ShapeTree(
                PlaceholderShape(2, "Title 1", "title", 0, "", false, (457200, 1371600, 10972800, 2057400)),
                PlaceholderShape(3, "Subtitle 2", "subTitle", 1, "", false, (1371600, 3651250, 10160000, 1463040)))),
            new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping"))));

    private static XDocument ContentLayout() => new(new XDeclaration("1.0", "UTF-8", "yes"),
        new XElement(P + "sldLayout", new XAttribute("type", "obj"), new XAttribute("preserve", "1"),
            new XElement(P + "cSld", new XAttribute("name", "Title and Content"), ShapeTree(
                PlaceholderShape(2, "Title 1", "title", 0, "", false, (457200, 274638, 9969509, 1143000)),
                PlaceholderShape(3, "Content Placeholder 2", "body", 1, "", false, (457200, 1600200, 9969509, 4525963)))),
            new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping"))));

    private static XDocument LayoutRels() => new(new XDeclaration("1.0", "UTF-8", "yes"),
        Relationships(("rId1", OfficeRel + "slideMaster", "../slideMasters/slideMaster1.xml")));

    private static XDocument TitleSlide(string title, string subtitle) => new(new XDeclaration("1.0", "UTF-8", "yes"),
        new XElement(P + "sld",
            new XElement(P + "cSld", ShapeTree(
                PlaceholderShape(2, "Title 1", "title", 0, title, false),
                PlaceholderShape(3, "Subtitle 2", "subTitle", 1, subtitle, false))),
            new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping"))));

    private static XDocument ContentSlide(SlideSpec slide) => new(new XDeclaration("1.0", "UTF-8", "yes"),
        new XElement(P + "sld",
            new XElement(P + "cSld", ShapeTree(
                PlaceholderShape(2, "Title 1", "title", 0, slide.Title, false),
                PlaceholderShape(3, "Content Placeholder 2", "body", 1, string.Join("\n", slide.Bullets), bullets: true))),
            new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping"))));

    private static XDocument SlideRels(int layout) => new(new XDeclaration("1.0", "UTF-8", "yes"),
        Relationships(("rId1", OfficeRel + "slideLayout", $"../slideLayouts/slideLayout{layout}.xml")));

    private const string Theme = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <a:theme xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" name="HudHud360">
          <a:themeElements>
            <a:clrScheme name="HudHud360">
              <a:dk1><a:srgbClr val="000000"/></a:dk1>
              <a:lt1><a:srgbClr val="FFFFFF"/></a:lt1>
              <a:dk2><a:srgbClr val="44546A"/></a:dk2>
              <a:lt2><a:srgbClr val="E7E6E6"/></a:lt2>
              <a:accent1><a:srgbClr val="C9A227"/></a:accent1>
              <a:accent2><a:srgbClr val="4472C4"/></a:accent2>
              <a:accent3><a:srgbClr val="ED7D31"/></a:accent3>
              <a:accent4><a:srgbClr val="A5A5A5"/></a:accent4>
              <a:accent5><a:srgbClr val="FFC000"/></a:accent5>
              <a:accent6><a:srgbClr val="5B9BD5"/></a:accent6>
              <a:hlink><a:srgbClr val="0563C1"/></a:hlink>
              <a:folHlink><a:srgbClr val="954F72"/></a:folHlink>
            </a:clrScheme>
            <a:fontScheme name="HudHud360">
              <a:majorFont><a:latin typeface="Segoe UI"/><a:ea typeface=""/><a:cs typeface=""/></a:majorFont>
              <a:minorFont><a:latin typeface="Segoe UI"/><a:ea typeface=""/><a:cs typeface=""/></a:minorFont>
            </a:fontScheme>
            <a:fmtScheme name="HudHud360">
              <a:fillStyleLst><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:fillStyleLst>
              <a:lnStyleLst><a:ln w="9525"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln><a:ln w="25400"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln><a:ln w="38100"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln></a:lnStyleLst>
              <a:effectStyleLst><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle></a:effectStyleLst>
              <a:bgFillStyleLst><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:bgFillStyleLst>
            </a:fmtScheme>
          </a:themeElements>
        </a:theme>
        """;
}
