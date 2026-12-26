using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using HudHud360.Core.Common;
using HudHud360.Office.Sheets;

namespace HudHud360.Office.Documents;

/// <summary>
/// ODT (OpenDocument Text) import. ODT is a ZIP package whose <c>content.xml</c> holds the document in the
/// OpenDocument XML format. This reads paragraphs, headings, lists, tables and images into the shared
/// <see cref="DocModel"/> and reports anything it cannot carry over. Import is read-only and local (no AI, no network).
/// </summary>
public static class DocModelOdt
{
    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Xlink = "http://www.w3.org/1999/xlink";

    public static DocModel ImportOdt(string path) => ImportOdt(path, out _);

    public static DocModel ImportOdt(string path, out CompatibilityReport report)
    {
        var rep = report = new CompatibilityReport();
        var m = new DocModel { Title = "" };
        if (!File.Exists(path)) throw new FileNotFoundException("ملف ODT غير موجود.", path);

        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("content.xml");
        if (entry is null)
        {
            rep.Warnings.Add("ملف ODT لا يحتوي على content.xml (لا يمكن قراءة المتن).");
            return m;
        }

        XDocument doc;
        using (var s = entry.Open())
            doc = XDocument.Load(s);

        var body = doc.Root?.Element(Office + "body");
        if (body is null)
        {
            rep.Warnings.Add("محتوى ODT لا يحتوي على قسم office:body.");
            return m;
        }

        // title from the office:document-content metadata
        var titleMeta = doc.Root?.Element(Office + "meta")?.Element(Office + "title");
        if (titleMeta?.Value is { Length: > 0 } t) m.Title = t;

        // images: map picture file name → bytes from the package
        var images = LoadImages(zip);

        foreach (var el in body.Elements())
        {
            switch (el.Name.LocalName)
            {
                case "text":
                    ReadContainer(el, m, images, rep);
                    break;
                case "table":
                    m.Blocks.Add(ReadTable(el, images, rep));
                    break;
            }
        }

        rep.Supported.Add($"{m.Blocks.Count(b => b.Kind == BlockKind.Paragraph)} فقرة بالتنسيق والعناوين");
        var tables = m.Blocks.Count(b => b.Kind == BlockKind.Table);
        if (tables > 0) rep.Supported.Add($"{tables} جدول");
        if (images.Count > 0) rep.Supported.Add($"{images.Count} صورة");
        rep.Supported.Add("استيراد ODT (قراءة محلية)");
        return m;
    }

    private static Dictionary<string, byte[]> LoadImages(ZipArchive zip)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.StartsWith("Pictures/", StringComparison.Ordinal) && !entry.FullName.EndsWith("/"))
            {
                var name = Path.GetFileName(entry.FullName);
                using var s = entry.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                var bytes = ms.ToArray();
                if (DocBlock.DetectImageType(bytes) is not null) result[name] = bytes;
            }
        }
        return result;
    }

    /// <summary>Walks a container (office:text or a section) and dispatches its child elements to the right reader.</summary>
    private static void ReadContainer(XElement container, DocModel m, Dictionary<string, byte[]> images, CompatibilityReport rep)
    {
        foreach (var child in container.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "p":
                case "h":
                    m.Blocks.AddRange(ReadTextH(child, images, rep));
                    break;
                case "list":
                    foreach (var item in ReadList(child))
                        m.Blocks.Add(new DocBlock { Kind = BlockKind.Paragraph, Style = ParaStyle.Normal,
                            Runs = [new DocRun { Text = item + " " }], List = ListKind.Bullet });
                    break;
                case "table":
                    m.Blocks.Add(ReadTable(child, images, rep));
                    break;
                case "section":
                    ReadContainer(child, m, images, rep);
                    break;
            }
        }
    }

    /// <summary>Reads a text:p or text:h element (with nested spans, lists and drawings) into one or more blocks.</summary>
    private static List<DocBlock> ReadTextH(XElement el, Dictionary<string, byte[]> images, CompatibilityReport rep)
    {
        var result = new List<DocBlock>();
        var isHeading = el.Name.LocalName == "h";
        var outline = isHeading
            ? int.TryParse(el.Attribute(Text + "outline-level")?.Value, out var ol) ? ol : 1
            : 0;

        var b = new DocBlock
        {
            Style = isHeading
                ? outline switch { 1 => ParaStyle.Heading1, 2 => ParaStyle.Heading2, 3 => ParaStyle.Heading3, _ => ParaStyle.Heading3 }
                : ParaStyle.Normal,
            Align = el.Attribute(Text + "text-align")?.Value switch
            {
                "center" => ParaAlign.Center,
                "right" => ParaAlign.End,
                "justify" => ParaAlign.Justify,
                _ => ParaAlign.Start
            }
        };
        if (isHeading && outline > 3) rep.Warnings.Add($"عنوان بمستوى {outline} حُوّل إلى «عنوان 3».");

        // text:list inside the paragraph → list items (kept as bullet paragraphs)
        var listItems = el.Elements(Text + "list").SelectMany(ReadList).ToList();
        if (listItems.Count > 0)
        {
            foreach (var item in listItems)
                result.Add(new DocBlock { Kind = BlockKind.Paragraph, Style = ParaStyle.Normal, Align = b.Align,
                    Runs = [new DocRun { Text = item + " " }], List = ListKind.Bullet });
        }

        // collect text from spans / direct text nodes, and drawings
        var text = new StringBuilder();
        void FlushText()
        {
            if (text.Length > 0) { b.Runs.Add(new DocRun { Text = text.ToString() }); text.Clear(); }
        }
        void Walk(XContainer node)
        {
            foreach (var child in node.Nodes())
            {
                switch (child)
                {
                    case XElement xe:
                        if (xe.Name.LocalName is "span" or "a")
                            Walk(xe);
                        else if (xe.Name.LocalName is "drawing" or "image")
                        {
                            FlushText();
                            if (ReadDrawing(xe, images, rep) is { } img) { img.Align = b.Align; result.Add(img); }
                        }
                        else if (xe.Name.LocalName == "soft-page-break")
                        {
                            FlushText();
                            result.Add(new DocBlock { Kind = BlockKind.PageBreak });
                        }
                        break;
                    case XText t:
                        text.Append(t.Value);
                        break;
                }
            }
        }
        Walk(el);
        FlushText();

        if (b.Runs.Count > 0 || result.Count == 0) result.Add(b);
        return result;
    }

    private static IEnumerable<string> ReadList(XElement list)
    {
        foreach (var item in list.Elements(Text + "list-item"))
        {
            var sb = new StringBuilder();
            foreach (var p in item.Elements(Text + "p"))
                sb.Append(p.DescendantNodes().OfType<XText>().Aggregate("", (a, t) => a + t.Value));
            var text = sb.ToString().Trim();
            if (text.Length > 0) yield return text;
        }
    }

    private static DocBlock ReadTable(XElement tbl, Dictionary<string, byte[]> images, CompatibilityReport rep)
    {
        var rows = tbl.Elements(Table + "table-row")
            .Select(r => r.Elements(Table + "table-cell")
                .Select(c => c.Elements(Text + "p").SelectMany(p => ReadTextH(p, images, rep)).ToList())
                .ToList())
            .ToList();
        if (rows.Any(r => r.Count > 1)) rep.Supported.Add("جدول من ODT");
        return new DocBlock { Kind = BlockKind.Table, Rows = rows };
    }

    private static DocBlock? ReadDrawing(XElement draw, Dictionary<string, byte[]> images, CompatibilityReport rep)
    {
        // ODT references an embedded image by draw:name (e.g. "./Pictures/image1.png") or an xlink:href
        var name = draw.Attribute(Draw + "name")?.Value
                   ?? draw.Attribute(Xlink + "href")?.Value
                   ?? draw.Descendants(Text + "image").FirstOrDefault()?.Attribute(Xlink + "href")?.Value
                   ?? draw.Descendants(Draw + "image").FirstOrDefault()?.Attribute(Xlink + "href")?.Value;
        var refName = name?.StartsWith("./", StringComparison.Ordinal) == true ? name[2..] : name;
        if (refName is not null && images.TryGetValue(refName, out var bytes))
            return DocBlock.Image(bytes, 200, 150, refName);
        // embedded object (e.g. OLE) is not carried over
        if (draw.Descendants().Any(e => e.Name.LocalName is "object" or "object-ole"))
            rep.Warnings.Add("كائن مضمّن في ODT لم يُستورد.");
        return null;
    }
}
