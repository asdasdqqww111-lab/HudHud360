using QuestPDF.Elements;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace HudHud360.Reporting.Layout;

/// <summary>Bundled fonts (OFL-1.1) registered with QuestPDF so every machine shapes Arabic identically.</summary>
public static class ReportFonts
{
    public const string Naskh = "Noto Naskh Arabic";
    public const string Kufi = "Noto Kufi Arabic";
    public const string Sans = "Noto Sans";
    /// <summary>Fonts offered in the designer. System fonts (e.g. Segoe UI, Tahoma, Arial on Windows) are used when installed; bundled fonts are the fallback.</summary>
    public static readonly string[] Offered = [Naskh, Kufi, Sans, "Segoe UI", "Tahoma", "Arial", "Times New Roman", "Calibri"];
    private static readonly object Gate = new();
    private static bool _done;
    public static int RegisteredFiles { get; private set; }

    public static void RegisterBundled()
    {
        lock (Gate)
        {
            if (_done) return;
            _done = true;
            foreach (var dir in new[] { Path.Combine(AppContext.BaseDirectory, "Fonts"), Path.Combine(Path.GetDirectoryName(typeof(ReportFonts).Assembly.Location) ?? "", "Fonts") }.Distinct())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "*.ttf"))
                {
                    try { using var fs = File.OpenRead(f); QuestPDF.Drawing.FontManager.RegisterFontFromStream(fs); RegisteredFiles++; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { /* a broken font file must not stop reporting */ }
                }
                break;
            }
        }
    }

    /// <summary>Fallback chain: chosen family, then bundled Arabic and Latin fonts.</summary>
    public static string[] Chain(string? family)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(family)) list.Add(family.Trim());
        foreach (var f in new[] { Naskh, Sans, "DejaVu Sans" }) if (!list.Contains(f, StringComparer.OrdinalIgnoreCase)) list.Add(f);
        return [.. list];
    }
}

/// <summary>Measures text exactly as the renderer will draw it.</summary>
public interface ITextMeasurer
{
    /// <summary>Height (points) of <paramref name="text"/> wrapped into <paramref name="width"/>.</summary>
    float Height(string text, TextStyleR style, float width);
    /// <summary>Natural single-line width (points).</summary>
    float Width(string text, TextStyleR style);
}

/// <summary>Builds QuestPDF text identically for measurement and drawing.</summary>
internal static class TextRender
{
    public static void Apply(TextDescriptor t, string text, TextStyleR st)
    {
        switch (st.Align)
        {
            case Domain.Layouts.HAlign.Center: t.AlignCenter(); break;
            case Domain.Layouts.HAlign.End: t.AlignEnd(); break;
            case Domain.Layouts.HAlign.Justify: t.Justify(); break;
            default: t.AlignStart(); break;
        }
        if (!st.Wrap) t.ClampLines(1, "…");
        else if (st.MaxLines > 0) t.ClampLines(st.MaxLines, "…");
        var span = t.Span(text.Length == 0 ? " " : text).FontFamily(st.Families).FontSize(st.Size).FontColor(st.Color).LineHeight(st.LineHeight);
        if (st.LetterSpacing != 0) span.LetterSpacing(st.LetterSpacing);
        if (st.Bold) span.Bold();
        if (st.Italic) span.Italic();
        if (st.Underline) span.Underline();
        if (st.Strike) span.Strikethrough();
        if (st.Rtl) span.DirectionFromRightToLeft(); else span.DirectionAuto();
    }

    public static IContainer Directed(IContainer c, TextStyleR st) => st.Rtl ? c.ContentFromRightToLeft() : c.ContentFromLeftToRight();
}

/// <summary>
/// Real measurement through QuestPDF's own layout engine. QuestPDF only measures inside a document pass, so the whole
/// layout runs inside one dynamic component of a throw-away measuring document (one 14400 pt page, never saved).
/// A per-style glyph-advance cache skips exact measurement for text that clearly fits on one line.
/// </summary>
public sealed class QuestPdfMeasurer : ITextMeasurer
{
    private DynamicContext _ctx = null!;
    private readonly Dictionary<(string, string, int), float> _heights = new();
    private readonly Dictionary<(string, char), float> _advance = new();
    private readonly Dictionary<(string, bool), float> _lineHeight = new();
    public long ExactMeasurements { get; private set; }
    public long FastPathHits { get; private set; }

    public static T Run<T>(Func<ITextMeasurer, T> work)
    {
        PdfRenderer.Initialize();
        var m = new QuestPdfMeasurer();
        var comp = new Pass<T>(m, work);
        Document.Create(c => c.Page(p => { p.Size(14400, 14400); p.Margin(0); p.Content().Dynamic(comp); })).GeneratePdf();
        if (comp.Error is not null) global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(comp.Error).Throw();
        return comp.Result!;
    }

    private sealed class Pass<T>(QuestPdfMeasurer m, Func<ITextMeasurer, T> work) : IDynamicComponent<int>
    {
        public int State { get; set; }
        public T? Result;
        public Exception? Error;
        private bool _ran;
        public DynamicComponentComposeResult Compose(DynamicContext context)
        {
            if (!_ran)
            {
                _ran = true;
                m._ctx = context;
                try { Result = work(m); } catch (Exception ex) { Error = ex; }
            }
            return new DynamicComponentComposeResult { Content = context.CreateElement(_ => { }), HasMoreContent = false };
        }
    }

    public float Width(string text, TextStyleR st)
    {
        if (text.Length == 0) return 0;
        var e = _ctx.CreateElement(c => TextRender.Directed(c, st).Text(t => TextRender.Apply(t, text, st with { Wrap = true, MaxLines = 0, Align = Domain.Layouts.HAlign.Start })));
        return e.Size.Width;
    }

    public float Height(string text, TextStyleR st, float width)
    {
        if (width <= 1) width = 1;
        var w = (int)Math.Round(width * 4);
        var key = (st.Key + "|" + st.Wrap + "|" + st.MaxLines, text, w);
        if (_heights.TryGetValue(key, out var h)) return h;
        if (text.IndexOf('\n') < 0 && (!st.Wrap || EstimatedWidth(text, st) <= width * 0.9f))
        {
            FastPathHits++;
            h = LineHeight(st, text.Any(ch => ch >= 0x0590));
        }
        else
        {
            ExactMeasurements++;
            var e = _ctx.CreateElement(c => TextRender.Directed(c.Width(width), st).Text(t => TextRender.Apply(t, text, st)));
            h = e.Size.Height;
        }
        if (_heights.Count > 200_000) _heights.Clear();
        _heights[key] = h;
        return h;
    }

    private float LineHeight(TextStyleR st, bool complex)
    {
        if (_lineHeight.TryGetValue((st.Key, complex), out var h)) return h;
        var sample = complex ? "Hgعربيـلأ" : "Hg";
        var s1 = st with { Wrap = true, MaxLines = 0 };
        h = _ctx.CreateElement(c => TextRender.Directed(c, s1).Text(t => TextRender.Apply(t, sample, s1))).Size.Height;
        _lineHeight[(st.Key, complex)] = h;
        return h;
    }

    /// <summary>Sum of isolated glyph advances: an upper bound for Arabic (joined forms are narrower) and exact enough for Latin.</summary>
    private float EstimatedWidth(string text, TextStyleR st)
    {
        float total = 0;
        foreach (var ch in text)
        {
            if (!_advance.TryGetValue((st.Key, ch), out var a))
            {
                var s1 = st with { Wrap = true, MaxLines = 0, Align = Domain.Layouts.HAlign.Start };
                var probe = new string(ch, 8);
                var wide = _ctx.CreateElement(c => c.Text(t => TextRender.Apply(t, "|" + probe + "|", s1))).Size.Width;
                var bars = _ctx.CreateElement(c => c.Text(t => TextRender.Apply(t, "||", s1))).Size.Width;
                a = Math.Max(0, (wide - bars) / 8f) * 1.04f + 0.05f;
                _advance[(st.Key, ch)] = a;
            }
            total += a;
        }
        return total + st.LetterSpacing * st.Size * text.Length;
    }
}

/// <summary>Deterministic measurer for unit tests: every character is 0.5 em wide, lines are 1.2 × size × line-height.</summary>
public sealed class FixedMeasurer : ITextMeasurer
{
    public float Width(string text, TextStyleR st) => text.Length * st.Size * 0.5f;
    public float Height(string text, TextStyleR st, float width)
    {
        var line = st.Size * 1.2f * st.LineHeight;
        if (!st.Wrap) return line;
        var perLine = Math.Max(1, (int)(width / (st.Size * 0.5f)));
        var lines = text.Split('\n').Sum(p => Math.Max(1, (int)Math.Ceiling(p.Length / (double)perLine)));
        if (st.MaxLines > 0) lines = Math.Min(lines, st.MaxLines);
        return lines * line;
    }
}
