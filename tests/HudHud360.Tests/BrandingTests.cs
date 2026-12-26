using System.Text.RegularExpressions;
using System.Xml.Linq;
using HudHud360.Core.Common;
using HudHud360.Core.Localization;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Brand identity guard: one official name («هدهد ٣٦٠»), no slogans or filler text in user-facing strings,
/// security notices intact, and every logo asset derived from the approved master in all required sizes.
/// </summary>
public class BrandingTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "HudHud360.sln"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("HudHud360.sln");
    }
    private static string P(params string[] parts) => Path.Combine([Root(), .. parts]);
    private static string Read(params string[] parts) => File.ReadAllText(P(parts));

    private static bool IsBuildOutput(string f)
    {
        var s = Path.DirectorySeparatorChar;
        return f.Contains($"{s}obj{s}") || f.Contains($"{s}bin{s}");
    }

    /// <summary>User-visible text of the product: string literals in C#, attribute/element text in XAML, plus installer/packaging files.
    /// Comments are skipped (they never reach the user).</summary>
    private static IEnumerable<(string File, int Line, string Text)> UserFacingText()
    {
        var src = P("src");
        foreach (var f in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Where(f => !IsBuildOutput(f)))
        {
            var lines = File.ReadAllLines(f);
            for (var i = 0; i < lines.Length; i++)
            {
                var l = lines[i].TrimStart();
                if (l.StartsWith("//", StringComparison.Ordinal) || l.StartsWith("*", StringComparison.Ordinal) || l.StartsWith("/*", StringComparison.Ordinal)) continue;
                foreach (Match m in Regex.Matches(lines[i], "\"(?:[^\"\\\\]|\\\\.)*\""))
                    yield return (f, i + 1, m.Value);
            }
        }
        foreach (var f in Directory.EnumerateFiles(src, "*.xaml", SearchOption.AllDirectories).Where(f => !IsBuildOutput(f)))
        {
            var doc = XDocument.Load(f, LoadOptions.SetLineInfo);
            foreach (var e in doc.Descendants())
            {
                var line = ((System.Xml.IXmlLineInfo)e).LineNumber;
                foreach (var a in e.Attributes()) yield return (f, line, a.Value);
                foreach (var t in e.Nodes().OfType<XText>()) yield return (f, line, t.Value);
            }
        }
        foreach (var f in new[] { P("installer", "HudHud360.iss"), P("Directory.Build.props"), P("docs", "README-Portable.txt"),
                                  P("src", "HudHud360.App", "HudHud360.App.csproj"), P("scripts", "publish.sh"), P("scripts", "publish.ps1") })
        {
            var lines = File.ReadAllLines(f);
            for (var i = 0; i < lines.Length; i++)
            {
                var l = lines[i].TrimStart();
                if (l.StartsWith(';') || l.StartsWith('#') && !l.StartsWith("#define", StringComparison.Ordinal)) continue;
                if (l.StartsWith("<!--", StringComparison.Ordinal)) continue;
                // the installer deletes shortcuts that older versions created under the previous spelling
                if (l.StartsWith("Type: files;", StringComparison.Ordinal) && l.Contains(".lnk", StringComparison.Ordinal)) continue;
                yield return (f, i + 1, lines[i]);
            }
        }
    }

    private static void AssertAbsent(params string[] phrases)
    {
        var hits = UserFacingText()
            .SelectMany(t => phrases.Where(p => t.Text.Contains(p, StringComparison.OrdinalIgnoreCase)).Select(p => $"{Path.GetRelativePath(Root(), t.File)}:{t.Line} «{p}»"))
            .Distinct().ToList();
        Assert.True(hits.Count == 0, "Found:\n" + string.Join("\n", hits));
    }

    [Fact]
    public void B01_Official_name_uses_arabic_indic_digits()
    {
        Assert.Equal("هدهد ٣٦٠", Brand.Name);
        Assert.DoesNotContain(Brand.Name, char.IsAsciiDigit);
    }

    [Fact]
    public void B02_No_alternate_product_names_in_user_facing_text() =>
        AssertAbsent("هدهد 360", "HudHud 360", "Hudhud360 —", "HUDHUD-360");

    [Fact]
    public void B03_No_tagline_or_slogan() =>
        AssertAbsent("Build Without Limits", "Without Limits", "Build Anything", "Manage Everything", "بدون برمجة", "منشئ تطبيقات محلي");

    [Fact]
    public void B04_No_marketing_or_filler_phrases() =>
        AssertAbsent("يعمل محلياً بالكامل", "بدون إنترنت", "لا يحتاج إنترنت", "ولا إنترنت", "بلا إنترنت", "لا يوجد خادم", "يعمل بدون خادم",
                     "Powered by", "Built with", "No network access", "/ QuestPDF", "المساعد الذكي (محلي)", "الصور تُحفظ محلياً");

    [Fact]
    public void B05_English_ui_shows_the_same_official_name()
    {
        Assert.Equal(Brand.Name, Loc.T(Brand.Name, "en"));
        Assert.StartsWith(Brand.Name, Loc.T("نسخ هدهد ٣٦٠|*.zip;*.hhbak|كل الملفات|*.*", "en"), StringComparison.Ordinal);
    }

    [Fact]
    public void B06_Security_and_consent_notices_are_kept()
    {
        var manager = Read("src", "HudHud360.App", "Manager", "ManagerWindow.xaml");
        Assert.Contains("تنبيه صريح: الصلاحيات تُفرض داخل التطبيق", manager);                 // admin bypass warning
        Assert.Contains("الإضافات البرمجية (DLL) محظورة افتراضياً", manager);                   // plugin warning
        Assert.Contains("اسمح فقط بإضافات من مصدر تثق به", manager);
        Assert.Contains("لا تعمل إلا بعد موافقتك هنا", manager);                                // agent consent
        Assert.Contains("أوافق على أن تنفذ الخدمة المحلية", manager);
        var vm = Read("src", "HudHud360.App", "Manager", "ManagerViewModel.cs");
        Assert.Contains("لا تتصل الخدمة بالإنترنت. يمكنك سحب الموافقة في أي وقت.", vm);        // consent confirmation stays decision-relevant
        var login = Read("src", "HudHud360.App", "Infrastructure", "LoginWindow.cs");
        Assert.Contains("لا يمكن استرجاعها", login);                                           // password recovery warning
        var iss = Read("installer", "HudHud360.iss");
        Assert.Contains("بياناتك وأنظمتك ونسخك الاحتياطية لم تُحذف", iss);                     // uninstall data notice
    }

    [Fact]
    public void B07_Window_titles_and_headers_use_the_central_name()
    {
        var app = P("src", "HudHud360.App");
        Assert.Contains("Title=\"{x:Static core:Brand.Name}\"", File.ReadAllText(Path.Combine(app, "Manager", "ManagerWindow.xaml")));
        foreach (var f in new[] { "Infrastructure/LoginWindow.cs", "Home/UserHomeWindow.cs", "Runtime/RuntimeWindow.cs", "Studio/StudioWindow.cs", "App.xaml.cs" })
            Assert.Contains("Brand.Name", File.ReadAllText(Path.Combine(app, f)));
    }

    // ---------------------------------------------------------------- logo assets

    private static (int W, int H) PngSize(string path)
    {
        var b = File.ReadAllBytes(path);
        Assert.True(b.Length > 24 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G', path + " is not a PNG");
        return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);
    }

    [Fact]
    public void B08_App_icon_contains_every_windows_size()
    {
        var b = File.ReadAllBytes(P("src", "HudHud360.App", "Assets", "HudHud360.ico"));
        Assert.Equal(0, BitConverter.ToUInt16(b, 0));
        Assert.Equal(1, BitConverter.ToUInt16(b, 2));                      // icon type
        int n = BitConverter.ToUInt16(b, 4);
        var sizes = Enumerable.Range(0, n).Select(i => b[6 + i * 16] == 0 ? 256 : b[6 + i * 16]).ToHashSet();
        foreach (var s in new[] { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 }) Assert.Contains(s, sizes);
    }

    [Fact]
    public void B09_Logo_assets_come_from_the_approved_master()
    {
        Assert.True(File.Exists(P("branding", "source", "logo-master.png")), "approved master missing");
        var logo = P("src", "HudHud360.App", "Assets", "logo.png");
        Assert.Equal((256, 256), PngSize(logo));
        // the shipped tile is byte-identical to the 256 px output of branding/make_assets.py
        Assert.Equal(File.ReadAllBytes(P("branding", "out", "hudhud360-icon-256.png")), File.ReadAllBytes(logo));
        foreach (var s in new[] { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256, 512, 1024 })
            Assert.Equal((s, s), PngSize(P("branding", "out", $"hudhud360-icon-{s}.png")));
        Assert.Equal((480, 300), PngSize(P("src", "HudHud360.App", "Assets", "splash.png")));

        // the full logo (all elements, safe margins) ships and derives from the approved master
        var full = P("src", "HudHud360.App", "Assets", "logo-full.png");
        Assert.True(File.Exists(full), "logo-full.png missing");
        Assert.Equal((1024, 599), PngSize(full));
        Assert.Equal(PngSize(full), PngSize(P("src", "HudHud360.App", "Assets", "logo-full-dark.png")));
        Assert.Equal((480, 300), PngSize(P("src", "HudHud360.App", "Assets", "splash-light.png")));
        foreach (var suffix in new[] { "", "-dark" })
        {
            Assert.Equal((512, 320), PngSize(P("src", "HudHud360.App", "Assets", $"mark{suffix}.png")));
            Assert.Equal(File.ReadAllBytes(P("branding", "out", $"hudhud360-logo-full{suffix}-1024.png")),
                File.ReadAllBytes(P("src", "HudHud360.App", "Assets", $"logo-full{suffix}.png")));
        }
    }

    [Fact]
    public void B10_Every_logo_reference_points_to_a_shipped_asset()
    {
        var app = P("src", "HudHud360.App");
        var csproj = File.ReadAllText(Path.Combine(app, "HudHud360.App.csproj"));
        Assert.Contains("<ApplicationIcon>Assets\\HudHud360.ico</ApplicationIcon>", csproj);
        Assert.Contains("<Resource Include=\"Assets\\HudHud360.ico\" />", csproj);
        Assert.Contains("<Resource Include=\"Assets\\logo.png\" />", csproj);
        Assert.Contains("<Resource Include=\"Assets\\logo-full.png\" />", csproj);
        Assert.DoesNotContain("<SplashScreen ", csproj, StringComparison.Ordinal);
        var startup = Read("src", "HudHud360.App", "App.xaml.cs");
        Assert.Single(Regex.Matches(startup, @"new SplashScreen\("));
        Assert.Contains("dark ? \"Assets/splash.png\" : \"Assets/splash-light.png\"", startup);

        var shipped = Directory.GetFiles(Path.Combine(app, "Assets")).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new HashSet<string?>(["HudHud360.ico", "logo.png", "logo-full.png", "logo-full-dark.png", "mark.png", "mark-dark.png", "splash.png", "splash-light.png"], StringComparer.OrdinalIgnoreCase), shipped);
        Assert.All(shipped, name => Assert.Contains($"<Resource Include=\"Assets\\{name}\" />", csproj));
        var refs = Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories)
            .Where(f => !IsBuildOutput(f) && (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal)))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"Assets/([\w\-.]+\.(?:png|ico|jpg|svg))").Select(m => m.Groups[1].Value)).ToList();
        Assert.NotEmpty(refs);
        Assert.All(refs, r => Assert.Contains(r, shipped));
    }

    [Fact]
    public void B11_Installer_uses_the_approved_icon_and_wizard_artwork()
    {
        var bytes = File.ReadAllBytes(P("installer", "HudHud360.iss"));
        Assert.True(bytes is [0xEF, 0xBB, 0xBF, ..], "installer script must be UTF-8 with BOM so Arabic text is read correctly");
        var iss = File.ReadAllText(P("installer", "HudHud360.iss"));
        Assert.Contains("#define AppName \"هدهد ٣٦٠\"", iss);
        Assert.Contains("SetupIconFile=..\\src\\HudHud360.App\\Assets\\HudHud360.ico", iss);
        Assert.Contains("UninstallDisplayIcon={app}\\{#AppExe}", iss);
        Assert.Contains("WizardImageFile=wizard-large.bmp,wizard-large-2x.bmp", iss);
        Assert.Contains("WizardSmallImageFile=wizard-small.bmp,wizard-small-2x.bmp", iss);
        Assert.Contains("Name: \"{autoprograms}\\{#AppName}\"", iss);
        foreach (var (file, w, h) in new[] { ("wizard-small.bmp", 55, 58), ("wizard-small-2x.bmp", 110, 116), ("wizard-large.bmp", 164, 314), ("wizard-large-2x.bmp", 328, 628) })
        {
            var b = File.ReadAllBytes(P("installer", file));
            Assert.True(b[0] == 'B' && b[1] == 'M', file);
            Assert.Equal(w, BitConverter.ToInt32(b, 18));
            Assert.Equal(h, Math.Abs(BitConverter.ToInt32(b, 22)));
        }
        // compatibility identifiers must not change with the rebrand
        Assert.Contains("#define AppExe \"HudHud360.exe\"", iss);
        Assert.Contains("#define AgentService \"HudHud360Agent\"", iss);
        Assert.Contains("AppId={{CF159341-183A-4856-A2D5-FBEED5155576}", iss);
        Assert.Contains("{localappdata}\\HudHud360", iss);
    }

    // ---------------------------------------------------------------- full-logo display (no crop)

    [Fact]
    public void B12_Full_logo_used_complete_with_uniform_no_crop()
    {
        // The sidebar remains visible on About. Use one image for both, not two captions.
        var login = Read("src", "HudHud360.App", "Infrastructure", "LoginWindow.cs");
        Assert.Contains("Ui.BrandFull", login);                          // login shows the full logo

        var manager = Read("src", "HudHud360.App", "Manager", "ManagerWindow.xaml");
        var logo = Assert.Single(XDocument.Parse(manager).Descendants(), e =>
            e.Name.LocalName == "Image" && (string?)e.Attribute("Source") == "{DynamicResource Hh.BrandFull}");
        Assert.Equal("Uniform", (string?)logo.Attribute("Stretch"));
        Assert.Null(logo.Attribute("Height"));
        Assert.DoesNotContain("Text=\"{x:Static core:Brand.Name}\"", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("Ui.Text(Brand.Name,", Read("src", "HudHud360.App", "Home", "UserHomeWindow.cs"), StringComparison.Ordinal);
        var theme = Read("src", "HudHud360.App", "Infrastructure", "ThemeService.cs");
        Assert.Contains("p.IsDark ? FullDark : FullLight", theme);
        Assert.Contains("p.IsDark ? MarkDark : MarkLight", theme);

        // every logo-full <Image> in XAML uses Uniform, never a cropping stretch
        foreach (var f in Directory.EnumerateFiles(P("src"), "*.xaml", SearchOption.AllDirectories).Where(x => !IsBuildOutput(x)))
        {
            var text = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(text, @"<Image[^>]*(?:logo-full(?:-dark)?\.png|Hh\.Brand(?:Full|Mark))[^>]*>"))
            {
                Assert.DoesNotContain("Stretch=\"UniformToFill\"", m.Value, StringComparison.Ordinal);
                Assert.DoesNotContain("Stretch=\"Fill\"", m.Value, StringComparison.Ordinal);
            }
        }

        // the BrandFull helper itself enforces Stretch=Uniform (no fixed Height => auto aspect, no crop)
        var ui = Read("src", "HudHud360.App", "Infrastructure", "Ui.cs");
        Assert.Contains("Stretch = Stretch.Uniform", ui);
        Assert.Contains("SetResourceReference(Image.SourceProperty, \"Hh.BrandFull\")", ui);
        Assert.Contains("SetResourceReference(Image.SourceProperty, \"Hh.BrandMark\")", ui);
    }
}
