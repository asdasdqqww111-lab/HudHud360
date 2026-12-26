using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;
using HudHud360.Core.Common;

namespace HudHud360.Office.Documents;

public enum BlockKind { Paragraph, Table, PageBreak, Image, SectionBreak, Toc, Shape }
public enum ParaStyle { Normal, Title, Heading1, Heading2, Heading3, Quote }
public enum ListKind { None, Bullet, Number }
public enum ParaAlign { Start, Center, End, Justify }

public sealed class DocRun
{
    public string Text { get; set; } = "";
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    /// <summary>Font size in points; null = style default.</summary>
    public double? Size { get; set; }
    public string? Color { get; set; }
    public bool Strike { get; set; }
    /// <summary>Hyperlink target (http/https/mailto/file). Never opened automatically.</summary>
    public string? Link { get; set; }
    /// <summary>Footnote id this run references (rendered as a superscript marker); content lives in <see cref="DocModel.Footnotes"/>.</summary>
    public int? FootnoteId { get; set; }
    /// <summary>Review-comment id this run is anchored to; content lives in <see cref="DocModel.Comments"/>.</summary>
    public int? CommentId { get; set; }
    /// <summary>True when this run was inserted under track-changes (exported as a Word insertion revision).</summary>
    public bool Inserted { get; set; }
    /// <summary>True when this run was deleted under track-changes (exported as a Word deletion revision; text kept for review).</summary>
    public bool Deleted { get; set; }
    /// <summary>Author of the revision (track-changes).</summary>
    public string? RevisionAuthor { get; set; }
    /// <summary>ISO-8601 timestamp of the revision (track-changes).</summary>
    public string? RevisionDate { get; set; }
}

public sealed class DocBlock
{
    public BlockKind Kind { get; set; }
    public ParaStyle Style { get; set; }
    public ParaAlign Align { get; set; }
    public ListKind List { get; set; }
    /// <summary>null = document direction.</summary>
    public bool? RightToLeft { get; set; }
    public List<DocRun> Runs { get; set; } = [];
    /// <summary>Table: rows → cells → paragraphs.</summary>
    public List<List<List<DocBlock>>>? Rows { get; set; }
    /// <summary>Image: base64 PNG/JPEG bytes, display size in points, alternative text.</summary>
    public string? ImageData { get; set; }
    public string? ImageType { get; set; }
    public double ImageWidthPt { get; set; }
    public double ImageHeightPt { get; set; }
    public string? AltText { get; set; }
    /// <summary>SectionBreak: page setup of the section that begins after this block.</summary>
    public DocPageSetup? NextSection { get; set; }
    /// <summary>Toc: entries generated from the document headings.</summary>
    public List<TocEntry>? TocEntries { get; set; }
    /// <summary>Shape: a simple drawing shape (rectangle/line/text box) when Kind == Shape.</summary>
    public DocShape? Shape { get; set; }
    [JsonIgnore] public string PlainText => Kind == BlockKind.Image ? "" : Kind == BlockKind.Table ? string.Join("\n", Rows!.Select(r => string.Join("\t", r.Select(c => string.Join(" ", c.Select(p => p.PlainText)))))) : Kind == BlockKind.Shape ? (Shape?.Text ?? "") : string.Concat(Runs.Where(r => !r.Deleted).Select(r => r.Text));

    public static DocBlock P(string text, ParaStyle style = ParaStyle.Normal) => new() { Style = style, Runs = [new DocRun { Text = text }] };

    public const int MaxImageBytes = 10 * 1024 * 1024;

    /// <summary>Creates an image block from PNG/JPEG/GIF/BMP bytes (format detected from the header, size capped).</summary>
    public static DocBlock Image(byte[] bytes, double widthPt, double heightPt, string? alt = null)
    {
        if (bytes.Length > MaxImageBytes) throw new ArgumentException($"الصورة أكبر من الحد المسموح ({MaxImageBytes / 1024 / 1024} م.ب).");
        var type = DetectImageType(bytes) ?? throw new ArgumentException("صيغة الصورة غير مدعومة (PNG أو JPEG أو GIF أو BMP).");
        return new DocBlock { Kind = BlockKind.Image, ImageData = Convert.ToBase64String(bytes), ImageType = type, ImageWidthPt = Math.Clamp(widthPt, 8, 2000), ImageHeightPt = Math.Clamp(heightPt, 8, 3000), AltText = alt };
    }

    public static string? DetectImageType(ReadOnlySpan<byte> b) =>
        b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? "png"
        : b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "jpeg"
        : b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' ? "gif"
        : b.Length >= 2 && b[0] == 'B' && b[1] == 'M' ? "bmp"
        : null;

    [JsonIgnore] public byte[]? ImageBytes => ImageData is null ? null : Convert.FromBase64String(ImageData);
}

/// <summary>A footnote (حاشية سفلية): referenced from a run by <see cref="DocRun.FootnoteId"/>.</summary>
public sealed class DocFootnote
{
    public int Id { get; set; }
    public string Text { get; set; } = "";
}

/// <summary>A review comment (تعليق مراجعة): anchored to a run by <see cref="DocRun.CommentId"/>.</summary>
public sealed class DocComment
{
    public int Id { get; set; }
    public string Author { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>One entry of a table of contents (فهرس).</summary>
public sealed class TocEntry
{
    public string Text { get; set; } = "";
    /// <summary>Heading level (1 = top).</summary>
    public int Level { get; set; } = 1;
}

/// <summary>A simple drawing shape (شكل): rectangle, line or text box.</summary>
public sealed class DocShape
{
    /// <summary>Shape geometry: rectangle | line | textbox.</summary>
    public string Geometry { get; set; } = "rectangle";
    /// <summary>Display width in points.</summary>
    public double WidthPt { get; set; } = 120;
    /// <summary>Display height in points.</summary>
    public double HeightPt { get; set; } = 60;
    /// <summary>Fill colour as #RRGGBB (line shapes use the stroke colour).</summary>
    public string? Fill { get; set; }
    /// <summary>Optional text carried inside a rectangle or text box.</summary>
    public string Text { get; set; } = "";
}

/// <summary>Page layout of a document: paper, orientation, margins, header/footer and page numbers.</summary>
public sealed class DocPageSetup
{
    /// <summary>"A4" | "A3" | "A5" | "Letter" | "Legal".</summary>
    public string Paper { get; set; } = "A4";
    public bool Landscape { get; set; }
    public double MarginTopMm { get; set; } = 20;
    public double MarginBottomMm { get; set; } = 20;
    public double MarginStartMm { get; set; } = 20;
    public double MarginEndMm { get; set; } = 20;
    public string? Header { get; set; }
    public string? Footer { get; set; }
    public bool PageNumbers { get; set; }
    /// <summary>Whether this section reads right-to-left (bidi).</summary>
    public bool RightToLeft { get; set; }
    /// <summary>Page size in points (portrait/landscape applied).</summary>
    public (double W, double H) SizePt()
    {
        var (w, h) = Paper switch { "A3" => (841.89, 1190.55), "A5" => (419.53, 595.28), "Letter" => (612.0, 792.0), "Legal" => (612.0, 1008.0), _ => (595.28, 841.89) };
        return Landscape ? (h, w) : (w, h);
    }
}

/// <summary>Rich-text document model edited by the document editor; stored as JSON, exported/imported as DOCX.</summary>
public sealed partial class DocModel
{
    public const int CurrentFormat = 3;
    public int Format { get; set; } = CurrentFormat;
    public DocPageSetup Page { get; set; } = new();
    public string Title { get; set; } = "";
    public bool RightToLeft { get; set; } = true;
    public List<DocBlock> Blocks { get; set; } = [];
    /// <summary>Footnotes referenced from runs via <see cref="DocRun.FootnoteId"/>.</summary>
    public List<DocFootnote> Footnotes { get; set; } = [];
    /// <summary>Review comments anchored to runs via <see cref="DocRun.CommentId"/>.</summary>
    public List<DocComment> Comments { get; set; } = [];
    /// <summary>When true, new edits are recorded as tracked revisions (insertions/deletions with author and date).</summary>
    public bool TrackChanges { get; set; }

    private static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Converters = { new JsonStringEnumConverter() }
    };
    public string ToJson() => JsonSerializer.Serialize(this, Opts);
    public static DocModel FromJson(string json)
    {
        var d = JsonSerializer.Deserialize<DocModel>(json, Opts) ?? throw new InvalidDataException("ملف مستند غير صالح.");
        if (d.Format > CurrentFormat) throw new InvalidDataException($"الملف أُنشئ بإصدار أحدث من {Brand.Name}.");
        d.Page ??= new DocPageSetup();
        d.Format = CurrentFormat;
        return d;
    }

    public string PlainText() => string.Join("\n", Blocks.Where(b => b.Kind is BlockKind.Paragraph or BlockKind.Table).Select(b => b.PlainText));
    public int WordCount() => PlainText().Split((char[])[' ', '\n', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>
    /// Builds a table of contents from the document's heading paragraphs (title/heading 1–3). Returns one entry per
    /// heading, in document order, with its level. Used to insert a Toc block and to populate the Word TOC field.
    /// </summary>
    public List<TocEntry> BuildToc()
    {
        var entries = new List<TocEntry>();
        foreach (var b in AllParagraphs())
        {
            if (b.Style is ParaStyle.Title) entries.Add(new TocEntry { Text = b.PlainText, Level = 1 });
            else if (b.Style is ParaStyle.Heading1) entries.Add(new TocEntry { Text = b.PlainText, Level = 1 });
            else if (b.Style is ParaStyle.Heading2) entries.Add(new TocEntry { Text = b.PlainText, Level = 2 });
            else if (b.Style is ParaStyle.Heading3) entries.Add(new TocEntry { Text = b.PlainText, Level = 3 });
        }
        return entries;
    }

    /// <summary>
    /// Returns the words in the document that are not in the spell-checker dictionary, grouped by block index and run
    /// offset so the editor can flag them. Dictionary-based (no AI): a built-in English + Arabic word list with
    /// case-insensitive matching; unknown tokens are reported as candidates.
    /// </summary>
    public List<SpellIssue> SpellCheck() => SpellChecker.Check(this);

    /// <summary>Replaces text inside runs (does not merge across runs). Returns the number of replacements.</summary>
    public int Replace(string find, string with)
    {
        if (string.IsNullOrEmpty(find)) return 0;
        var n = 0;
        foreach (var r in AllParagraphs().SelectMany(p => p.Runs))
        {
            var count = (r.Text.Length - r.Text.Replace(find, "", StringComparison.Ordinal).Length) / find.Length;
            if (count > 0) { r.Text = r.Text.Replace(find, with, StringComparison.Ordinal); n += count; }
        }
        return n;
    }

    public IEnumerable<DocBlock> AllParagraphs()
    {
        foreach (var b in Blocks)
        {
            if (b.Kind == BlockKind.Paragraph) yield return b;
            else if (b.Kind == BlockKind.Table && b.Rows is not null) foreach (var p in b.Rows.SelectMany(r => r).SelectMany(c => c)) yield return p;
        }
    }
}
