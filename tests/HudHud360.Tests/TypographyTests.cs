using System.Xml.Linq;
using System.Text.RegularExpressions;
using HudHud360.Domain.Ui;

namespace HudHud360.Tests;

public sealed class TypographyTests
{
    private static readonly string Root = FindRoot();
    private static readonly string App = Path.Combine(Root,"src","HudHud360.App");
    private static string FindRoot()
    {
        for(var p=new DirectoryInfo(AppContext.BaseDirectory); p!=null; p=p.Parent)
            if (File.Exists(Path.Combine(p.FullName,"HudHud360.sln"))) return p.FullName;
        throw new DirectoryNotFoundException();
    }
    private static XElement Platform => XElement.Load(Path.Combine(App,"Themes","Platform.xaml"));
    private static IEnumerable<string> Sources => Directory.EnumerateFiles(App,"*",SearchOption.AllDirectories)
        .Where(f => (f.EndsWith(".cs",StringComparison.Ordinal)||f.EndsWith(".xaml",StringComparison.Ordinal)) &&
            !Path.GetRelativePath(App,f).Split(Path.DirectorySeparatorChar).Any(s => s is "obj" or "bin"));

    [Fact]
    public void High_contrast_schemes_cover_all_roles()
    {
        foreach(var dark in new[] {true,false})
        {
            var palette = ThemePalette.From(ThemePalette.HighContrast(dark));
            Assert.Equal(dark,palette.IsDark);
            Assert.True(Contrast.Ratio(palette.Text,palette.Surface)>= 7);
            foreach(var pair in palette.Pairs()) Assert.True(Contrast.Ratio(pair.Bg,pair.Fg)>=pair.Min,pair.Use);
        }
    }

    [Fact]
    public void Every_studio_section_is_in_the_Windows_matrix()
    {
        var navigation=File.ReadAllText(Path.Combine(App,"Studio","StudioWindow.cs"));
        var smoke=File.ReadAllText(Path.Combine(Root,"tests","HudHud360.WindowsSmoke","Program.cs"));
        var sections=Regex.Matches(navigation,@"new Section\(.*?typeof\((\w+)\)");
        Assert.True(sections.Count>=19);
        foreach(Match m in sections) Assert.Contains($"Visit<{m.Groups[1].Value}>();",smoke);
    }

    [Fact]
    public void No_ellipsis_or_fixed_grid_rows_in_the_application()
    {
        foreach(var f in Sources)
        {
            string source=File.ReadAllText(f);
            Assert.False(Regex.IsMatch(source,@"(Character|Word)Ellipsis|(?<!Min)\bRowHeight\s*=\s*\d+"),f);
            if(f.EndsWith(".xaml",StringComparison.Ordinal)) XDocument.Load(f);
        }
        Assert.DoesNotContain(Platform.Descendants(), e => (string?)e.Attribute("Property")=="RowHeight");
        Assert.Contains(Platform.Descendants(), e => (string?)e.Attribute("Property")=="MinRowHeight");
    }

    [Fact]
    public void Typography_has_defaults_and_runtime_values()
    {
        XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var keys = Platform.Elements().Select(e=>(string?)e.Attribute(x+"Key")).ToHashSet();
        var metrics=File.ReadAllText(Path.Combine(App,"Infrastructure","DesignMetrics.cs"));
        foreach(var role in "Display H1 H2 H3 Section CardTitle Body Small Label Input Button TableHeader TableCell Caption Helper Error".Split(' '))
        {
            Assert.Contains("Hh.Type"+role,keys);
            Assert.Contains("Hh."+role+"Size",keys);
            Assert.Contains($"\"Hh.{role}Size\"",metrics);
        }
    }

    [Fact]
    public void Controls_expose_errors_and_reserve_space_for_them()
    {
        var xml=Platform;
        foreach(var type in new[]{"TextBox","PasswordBox","ComboBox","DatePicker"})
        {
            var style=Assert.Single(xml.Elements(), e=>e.Name.LocalName=="Style" && (string?)e.Attribute("TargetType")==type && e.Attribute(XName.Get("Key","http://schemas.microsoft.com/winfx/2006/xaml"))==null);
            var template=Assert.Single(style.Descendants(),e=>e.Name.LocalName=="ControlTemplate" && (string?)e.Attribute("TargetType")==type);
            Assert.Contains(template.Descendants(),e=>e.Name.LocalName=="ItemsControl" && e.Attribute("ItemsSource")?.Value.Contains("Validation.Errors")==true);
        }
        var manager=XElement.Load(Path.Combine(App,"Manager","ManagerWindow.xaml"));
        Assert.DoesNotContain(manager.Descendants(), e=>e.Name.LocalName=="TextBlock" && e.Attribute("MaxHeight")!=null);
    }
}
