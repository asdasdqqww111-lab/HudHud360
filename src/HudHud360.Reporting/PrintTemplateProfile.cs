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
    ];

    public static IPrintTemplateProfile? Find(string? id) =>
        BuiltIn.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}
