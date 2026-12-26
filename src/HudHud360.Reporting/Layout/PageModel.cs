using HudHud360.Domain.Layouts;

namespace HudHud360.Reporting.Layout;

/// <summary>Unit conversion and paper catalogue. The engine works in PDF points (1/72 in); the model stores millimetres.</summary>
public static class Units
{
    public const double PtPerMm = 72.0 / 25.4;
    public static float Pt(double mm) => (float)(mm * PtPerMm);
    public static double Mm(double pt) => pt / PtPerMm;

    public static readonly IReadOnlyList<(PaperKind Kind, string Label, double W, double H)> Papers =
    [
        (PaperKind.A3, "A3 (297×420 مم)", 297, 420), (PaperKind.A4, "A4 (210×297 مم)", 210, 297), (PaperKind.A5, "A5 (148×210 مم)", 148, 210),
        (PaperKind.Letter, "Letter (8.5×11 in)", 215.9, 279.4), (PaperKind.Legal, "Legal (8.5×14 in)", 215.9, 355.6), (PaperKind.Custom, "مخصص", 0, 0)
    ];

    /// <summary>Portrait paper size in mm. Custom sizes are clamped to 50–1200 mm (PDF limit is 5080 mm).</summary>
    public static (double W, double H) PaperMm(PageSetup p)
    {
        if (p.Paper == PaperKind.Custom) return (Math.Clamp(p.WidthMm, 50, 1200), Math.Clamp(p.HeightMm, 50, 1200));
        var e = Papers.First(x => x.Kind == p.Paper);
        return (e.W, e.H);
    }

    public static (double W, double H) PageMm(PageSetup p, PageOrientation o)
    {
        var (w, h) = PaperMm(p);
        if (w > h) (w, h) = (h, w);
        return o == PageOrientation.Landscape ? (h, w) : (w, h);
    }
}

/// <summary>Resolved text style (points, concrete colours, font fallback chain).</summary>
public sealed record TextStyleR(string[] Families, float Size, bool Bold, bool Italic, bool Underline, bool Strike, string Color, HAlign Align,
    bool Rtl, float LineHeight, float LetterSpacing, int MaxLines, bool Wrap)
{
    public string Key { get; } = $"{string.Join(",", Families)}|{Size}|{Bold}|{Italic}|{LineHeight}|{LetterSpacing}";
}

/// <summary>Positioned drawing primitive on a page, in points relative to the page's top-left corner.</summary>
public abstract class Prim
{
    public float X { get; set; }
    public float Y { get; set; }
    public float W { get; set; }
    public float H { get; set; }
    public float Rotation { get; set; }
    public string? ElementId { get; set; }
    /// <summary>Pages on which this primitive is drawn (flow bands resolve it after pagination).</summary>
    public PageScope Scope { get; set; } = PageScope.All;
    public abstract Prim Copy();
    public Prim At(float dx, float dy) { var c = Copy(); c.X += dx; c.Y += dy; return c; }
}

public sealed class TextPrim : Prim
{
    public string Text { get; set; } = "";
    public required TextStyleR Style { get; init; }
    public VAlign VAlign { get; set; } = VAlign.Middle;
    public float Padding { get; set; }
    public string? Background { get; set; }
    public string? BorderColor { get; set; }
    public float BorderWidth { get; set; }
    public BorderStyle Border { get; set; }
    public float Radius { get; set; }
    /// <summary>Measured height of the text block (without padding) for the inner width.</summary>
    public float TextHeight { get; set; }
    /// <summary>Text did not fit the fixed box: the renderer scales it down (never silently drops it) and the preview warns.</summary>
    public bool Overflow { get; set; }
    /// <summary>Tokens resolved after pagination (page numbers, totals known later). Null = final.</summary>
    internal DeferredText? Deferred { get; set; }
    /// <summary>Value hidden because it repeats the previous row (restored on the first row of a page).</summary>
    internal string? SuppressedText { get; set; }
    public override Prim Copy() => (TextPrim)MemberwiseClone();
}

public sealed class BoxPrim : Prim
{
    public string? Fill { get; set; }
    public string? Stroke { get; set; }
    public float StrokeWidth { get; set; }
    public BorderStyle Dash { get; set; } = BorderStyle.Solid;
    public float Radius { get; set; }
    public bool Ellipse { get; set; }
    public bool Shadow { get; set; }
    public override Prim Copy() => (BoxPrim)MemberwiseClone();
}

/// <summary>Straight line from (X,Y) to (X+W, Y+H).</summary>
public sealed class LinePrim : Prim
{
    public string Stroke { get; set; } = "#000000";
    public float StrokeWidth { get; set; } = 0.75f;
    public BorderStyle Dash { get; set; } = BorderStyle.Solid;
    public override Prim Copy() => (LinePrim)MemberwiseClone();
}

public sealed class ImagePrim : Prim
{
    public required byte[] Data { get; init; }
    public ImageFit Fit { get; set; } = ImageFit.Contain;
    public override Prim Copy() => (ImagePrim)MemberwiseClone();
}

/// <summary>Vector graphics without text (chart shapes, barcodes). Text always goes through <see cref="TextPrim"/> for correct Arabic shaping.</summary>
public sealed class SvgPrim : Prim
{
    public required string Svg { get; init; }
    public override Prim Copy() => (SvgPrim)MemberwiseClone();
}

public sealed class PageOut
{
    public int Index { get; init; }
    public float WidthPt { get; init; }
    public float HeightPt { get; init; }
    public PageOrientation Orientation { get; init; }
    /// <summary>Content rectangle (inside margins), points.</summary>
    public float Left { get; init; }
    public float Top { get; init; }
    public float Right { get; init; }
    public float Bottom { get; init; }
    public float BodyTop { get; set; }
    public float BodyBottom { get; set; }
    public List<Prim> Items { get; } = [];
    public IEnumerable<TextPrim> Texts => Items.OfType<TextPrim>();
}

public enum WarningKind { Overflow, OutOfArea, Overlap, OutsideSafeArea, TallBlock, HiddenField, Permission, Data, Format, Image, Limit }

public sealed record LayoutWarning(WarningKind Kind, string Message, int? Page = null, string? ElementId = null);

public sealed class LayoutResult
{
    public List<PageOut> Pages { get; } = [];
    public List<LayoutWarning> Warnings { get; } = [];
    public long RowCount { get; set; }
    public bool Truncated { get; set; }
    public TimeSpan Elapsed { get; set; }
    public required RunContext Run { get; init; }
    public int TotalPages => Pages.Count;
    /// <summary>Design mode only: top of each band on the design page (points), for the designer overlay.</summary>
    public Dictionary<string, (float Top, float Height)> BandOffsets { get; } = [];
    public IEnumerable<string> AllText => Pages.SelectMany(p => p.Texts.Select(t => t.Text));

    public void Warn(WarningKind k, string message, int? page = null, string? elementId = null)
    {
        if (Warnings.Count < 500 && !Warnings.Any(w => w.Kind == k && w.Message == message && w.Page == page)) Warnings.Add(new LayoutWarning(k, message, page, elementId));
    }
}

public sealed record ReportProgress(string Stage, long Rows, int Pages);
