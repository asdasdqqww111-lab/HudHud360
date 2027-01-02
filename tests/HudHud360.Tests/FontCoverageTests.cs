namespace HudHud360.Tests;

/// <summary>
/// Tofu-box regression gate (v1.5.0): the embedded UI font chain (HudHud Symbols → Tajawal subset →
/// Noto Naskh Arabic full → system faces) must collectively cover every codepoint the UI formats:
/// Arabic letters, Western + Arabic-Indic (0660) + extended (06F0) digits, Arabic separators
/// (٫ U+066B, ٬ U+066C, ، ؛ ؟), percents (%, ٪, ‰), currencies, math operators and common UI symbols.
/// The Tajawal files shipped from google/fonts are subsets WITHOUT the separators — this test parses
/// the actual TTF cmap tables so a future subset swap cannot silently reintroduce tofu boxes.
/// </summary>
[Trait("Category", "UITests")]
public sealed class FontCoverageTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "HudHud360.sln"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("HudHud360.sln");
    }

    private static string[] ChainFiles() =>
    [
        Path.Combine(Root(), "src", "HudHud360.App", "Themes", "Symbols", "HudHudSymbols.ttf"),
        Path.Combine(Root(), "src", "HudHud360.App", "Themes", "Fonts", "Tajawal-Regular.ttf"),
        Path.Combine(Root(), "src", "HudHud360.App", "Themes", "Fonts", "Tajawal-Medium.ttf"),
        Path.Combine(Root(), "src", "HudHud360.App", "Themes", "Fonts", "Tajawal-Bold.ttf"),
        Path.Combine(Root(), "src", "HudHud360.App", "Themes", "Fonts", "NotoNaskhArabic-Regular.ttf"),
        Path.Combine(Root(), "src", "HudHud360.App", "Themes", "Fonts", "NotoNaskhArabic-Bold.ttf")
    ];

    /// <summary>Every codepoint the interface can legitimately format or display.</summary>
    private static readonly (string Group, int[] Codepoints)[] Required =
    [
        ("Arabic letters", [0x0627, 0x0644, 0x645, 0x646, 0x647, 0x648, 0x064A, 0x0629, 0x0649, 0x0623, 0x0625]),
        ("Western digits", [0x30, 0x31, 0x35, 0x39]),
        ("Arabic-Indic digits", Enumerable.Range(0x0660, 10).ToArray()),
        ("Extended Arabic-Indic digits", Enumerable.Range(0x06F0, 10).ToArray()),
        ("separators", [0x002C, 0x002E, 0x066B, 0x066C, 0x060C, 0x061B, 0x061F, 0x0020, 0x00A0]),
        ("percents", [0x0025, 0x066A, 0x2030]),
        ("currencies", [0x0024, 0x00A3, 0x20AC, 0x00A5]),
        ("math", [0x002B, 0x2212, 0x00D7, 0x00F7, 0x003D, 0x003C, 0x003E, 0x2264, 0x2265, 0x221A]),
        ("UI symbols", [0x2713, 0x2715, 0x2605, 0x2190, 0x2192, 0x29C9, 0x25A6])
    ];

    [Fact]
    public void Embedded_font_chain_covers_all_displayed_codepoints()
    {
        var covered = new HashSet<int>();
        foreach (var file in ChainFiles())
        {
            Assert.True(File.Exists(file), $"Missing embedded font in chain: {file}");
            foreach (var cp in TtfCmap.Codepoints(File.ReadAllBytes(file))) covered.Add(cp);
        }
        var missing = Required
            .SelectMany(g => g.Codepoints.Where(cp => !covered.Contains(cp)).Select(cp => $"{g.Group}: U+{cp:X4}"))
            .ToList();
        Assert.True(missing.Count == 0,
            "The UI font chain would render tofu boxes for: " + string.Join(", ", missing));
    }

    [Fact]
    public void Tajawal_subset_alone_is_documented_as_incomplete_for_separators()
    {
        // Pins the root cause: if a full Tajawal ever replaces the subset this test is updated
        // deliberately; until then the Noto fallback is load-bearing and must stay in the chain.
        var tajawal = TtfCmap.Codepoints(File.ReadAllBytes(
            Path.Combine(Root(), "src", "HudHud360.App", "Themes", "Fonts", "Tajawal-Regular.ttf")));
        Assert.False(tajawal.Contains(0x066B), "Tajawal gained U+066B — update this guard and the chain comment in Ui.InterfaceFont.");
    }

    /// <summary>Minimal big-endian TTF cmap reader (formats 4 and 12) — enough for coverage assertions.</summary>
    private static class TtfCmap
    {
        public static IEnumerable<int> Codepoints(byte[] font)
        {
            var result = new HashSet<int>();
            if (font.Length < 12) return result;
            var numTables = U16(font, 4);
            uint cmapOffset = 0;
            for (var i = 0; i < numTables; i++)
            {
                var rec = 12 + i * 16;
                var tag = System.Text.Encoding.ASCII.GetString(font, rec, 4);
                if (tag == "cmap") cmapOffset = U32(font, rec + 8);
            }
            if (cmapOffset == 0) return result;
            var baseOff = (int)cmapOffset;
            var subs = U16(font, baseOff + 2);
            for (var s = 0; s < subs; s++)
            {
                var rec = baseOff + 4 + s * 8;
                var subOff = baseOff + (int)U32(font, rec + 4);
                if (subOff + 2 > font.Length) continue;
                switch (U16(font, subOff))
                {
                    case 4: ReadFormat4(font, subOff, result); break;
                    case 12: ReadFormat12(font, subOff, result); break;
                }
            }
            return result;
        }

        private static void ReadFormat4(byte[] f, int off, HashSet<int> into)
        {
            var segCount = U16(f, off + 6) / 2;
            var endOff = off + 14;
            var startOff = endOff + segCount * 2 + 2;
            var deltaOff = startOff + segCount * 2;
            var rangeOff = deltaOff + segCount * 2;
            for (var i = 0; i < segCount; i++)
            {
                var end = U16(f, endOff + i * 2);
                var start = U16(f, startOff + i * 2);
                if (start == 0xFFFF && end == 0xFFFF) continue;
                var delta = I16(f, deltaOff + i * 2);
                var rangeOffset = U16(f, rangeOff + i * 2);
                for (var cp = start; cp <= end; cp++)
                {
                    int glyph;
                    if (rangeOffset == 0) glyph = (cp + delta) & 0xFFFF;
                    else
                    {
                        var gi = rangeOff + i * 2 + rangeOffset + (cp - start) * 2;
                        if (gi + 2 > f.Length) continue;
                        var g = U16(f, gi);
                        glyph = g == 0 ? 0 : (g + delta) & 0xFFFF;
                    }
                    if (glyph != 0) into.Add(cp);
                }
            }
        }

        private static void ReadFormat12(byte[] f, int off, HashSet<int> into)
        {
            var groups = (int)U32(f, off + 12);
            for (var i = 0; i < groups; i++)
            {
                var g = off + 16 + i * 12;
                if (g + 12 > f.Length) break;
                var start = U32(f, g);
                var end = U32(f, g + 4);
                for (var cp = start; cp <= end && cp <= 0x10FFFF; cp++) into.Add((int)cp);
            }
        }

        private static int U16(byte[] b, int o) => (b[o] << 8) | b[o + 1];
        private static int I16(byte[] b, int o) => (short)U16(b, o);
        private static uint U32(byte[] b, int o) => (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]);
    }
}
