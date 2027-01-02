namespace HudHud360.Reporting;

/// <summary>
/// Contract stub for unified print-template profiles (Phase 3). The existing engines already handle
/// A4 (QuestPDF Renderers / DocumentPdfExporter) and thermal/Office printing (App Office DocPrint/
/// SheetPrinter with FlowDirection.RightToLeft). This interface pins the profile the future template
/// picker will use so 80mm/A4/PDF templates share one policy: RTL flow, full-coverage Arabic font
/// (no ▯), unified number policy, and B/W-safe contrast. No behavior is implemented here yet —
/// templates keep rendering through the existing engines; this is the contract they will adopt.
/// </summary>
public interface IPrintTemplateProfile
{
    string Id { get; }
    string TitleAr { get; }
    /// <summary>e.g. "A4", "Thermal80", "PDF-A4".</summary>
    string PaperAr { get; }
    /// <summary>Always RightToLeft for Arabic templates (enforced by implementations).</summary>
    bool RightToLeft { get; }
    /// <summary>Full-coverage Arabic font family name (verified glyphs, no tofu).</summary>
    string FontFamily { get; }
    /// <summary>Unified number policy label (e.g. "لاتيني 123" or "عربي ١٢٣").</summary>
    string NumberPolicyAr { get; }
    /// <summary>True when the template is safe for black-and-white printing (contrast-checked).</summary>
    bool MonochromeSafe { get; }
}

/// <summary>Built-in profile descriptors matching today's engines (descriptive only, no rendering).</summary>
public static class PrintTemplateProfiles
{
    public sealed record Profile(string Id, string TitleAr, string PaperAr, bool RightToLeft, string FontFamily, string NumberPolicyAr, bool MonochromeSafe)
        : IPrintTemplateProfile;

    public static readonly IReadOnlyList<IPrintTemplateProfile> BuiltIn =
    [
        new Profile("a4-report", "تقرير A4", "A4", true, "Noto Naskh Arabic", "لاتيني 123", true),
        new Profile("thermal-80", "إيصال 80مم", "80mm", true, "Noto Naskh Arabic", "لاتيني 123", true),
        new Profile("pdf-a4", "PDF ‏A4", "A4", true, "Noto Naskh Arabic", "لاتيني 123", true),
        new Profile("label-50x25", "ملصقات أصناف 50×25مم", "A4 / حراري", true, "Noto Naskh Arabic", "لاتيني 123", true),
    ];

    public static IPrintTemplateProfile? Find(string? id) =>
        BuiltIn.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Item-label sheet geometry (Phase 4 §6.2): 50×25mm labels (name/price/code + barcode/QR) tiled on A4
/// sheets for laser printing, or fed one-by-one to a thermal label printer. Pure layout math — the
/// existing A4/thermal renderers consume these slots; RTL reading order (right-to-left, top-to-bottom).
/// </summary>
public static class ItemLabelProfiles
{
    public const string ProfileId = "label-50x25";
    public const double LabelWidthMm = 50;
    public const double LabelHeightMm = 25;
    public const double A4WidthMm = 210;
    public const double A4HeightMm = 297;

    /// <summary>One label cell on a sheet, in millimetres from the sheet's top-right (RTL) corner.</summary>
    public sealed record LabelSlot(int Index, int Column, int Row, double RightMm, double TopMm);

    /// <summary>Grid of label cells fitting an A4 sheet with the given page margin/gap (mm).</summary>
    public static (int Cols, int Rows, double MarginMm, double GapMm) A4Layout(double marginMm = 10, double gapMm = 3)
    {
        var usableW = A4WidthMm - (2 * marginMm);
        var usableH = A4HeightMm - (2 * marginMm);
        var cols = (int)Math.Floor((usableW + gapMm) / (LabelWidthMm + gapMm));
        var rows = (int)Math.Floor((usableH + gapMm) / (LabelHeightMm + gapMm));
        return (Math.Max(cols, 1), Math.Max(rows, 1), marginMm, gapMm);
    }

    /// <summary>Labels per A4 sheet for the standard 10mm-margin/3mm-gap layout (30).</summary>
    public static int LabelsPerSheet => A4Layout() is var l ? l.Cols * l.Rows : 0;

    /// <summary>Slot for the <paramref name="index"/>-th label (0-based) in RTL order: column 0 is the rightmost.</summary>
    public static LabelSlot Slot(int index, double marginMm = 10, double gapMm = 3)
    {
        var (cols, _, _, _) = A4Layout(marginMm, gapMm);
        var col = index % cols;
        var row = index / cols;
        return new LabelSlot(index, col, row,
            marginMm + col * (LabelWidthMm + gapMm),
            marginMm + row * (LabelHeightMm + gapMm));
    }

    /// <summary>Sheet number (0-based) a global label index falls on.</summary>
    public static int SheetOf(int index) => index / Math.Max(LabelsPerSheet, 1);
}
