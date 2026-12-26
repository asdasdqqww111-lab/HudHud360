namespace HudHud360.Core.Common;

/// <summary>
/// Decides whether a path may be handed to the Windows shell (which launches the associated external
/// program). Executable/script types are always blocked — attachments are validated on the way in, but
/// defence in depth also checks at the point of opening (HH-016). Unknown types and external URLs
/// require explicit user confirmation; ordinary document/image/folder paths open directly.
/// Pure logic (no WPF/process APIs) so it is unit-testable on any platform.
/// </summary>
public static class ShellOpenGuard
{
    public enum Verdict { Allow, Confirm, Block }

    private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".scr", ".pif", ".application",
        ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".msi", ".msp", ".hta", ".jar", ".lnk", ".reg", ".inf", ".cpl", ".scf", ".sct", ".shb", ".gadget",
        ".msix", ".appx", ".msixbundle", ".appxbundle", ".psm1", ".psd1"
    };

    private static readonly HashSet<string> SafeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico",
        ".txt", ".csv", ".md", ".json", ".xml", ".html", ".htm",
        ".xlsx", ".xls", ".docx", ".doc", ".pptx", ".ppt", ".odt", ".ods", ".odp",
        ".zip", ".rar", ".7z", ".mp3", ".mp4", ".wav"
    };

    public static (Verdict Verdict, string Reason) Evaluate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return (Verdict.Block, "مسار فارغ.");
        var trimmed = path.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return (Verdict.Confirm, "رابط خارجي سيُفتح في المتصفح.");
        if (Directory.Exists(trimmed)) return (Verdict.Allow, "مجلد.");
        var ext = Path.GetExtension(trimmed);
        if (ext.Length == 0) return (Verdict.Confirm, "مسار دون امتداد معروف.");
        if (BlockedExtensions.Contains(ext)) return (Verdict.Block, $"امتداد «{ext}» التنفيذي محظور دائماً.");
        if (SafeExtensions.Contains(ext)) return (Verdict.Allow, "نوع مستندات مألوف.");
        return (Verdict.Confirm, $"امتداد «{ext}» غير مألوف داخل البرنامج.");
    }
}
