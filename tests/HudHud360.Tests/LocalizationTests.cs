using System.Text.RegularExpressions;
using HudHud360.Core.Localization;
using HudHud360.Core.Validation;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Reporting;

namespace HudHud360.Tests;

[Trait("Category", "UnitTests")]
public class LocalizationTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private static string SolutionRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "HudHud360.sln"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("HudHud360.sln");
    }

    [Fact]
    public void Every_static_runtime_string_has_an_english_translation()
    {
        var root = SolutionRoot();
        var files = Directory.GetFiles(Path.Combine(root, "src", "HudHud360.App", "Runtime"), "*.cs").Append(Path.Combine(root, "src", "HudHud360.App", "Infrastructure", "Ui.cs"));
        var keep = new HashSet<string> { "@أنا", "@اليوم" }; // expression keywords, intentionally not translated
        var rx = new Regex("(?<![$@])\"([^\"\\n{}]*[\\u0600-\\u06FF][^\"\\n{}]*)\"");
        var missing = files.SelectMany(f => rx.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value.Replace("\\n", "\n")))
            .Distinct().Where(s => !keep.Contains(s) && !Loc.Dictionary(Loc.English).ContainsKey(s)).ToList();
        Assert.True(missing.Count == 0, "بلا ترجمة: " + string.Join(" | ", missing));
    }

    [Fact]
    public void Translation_falls_back_to_arabic_and_keeps_decorations()
    {
        Assert.Equal("Delete", Loc.T("حذف", "en"));
        Assert.Equal("حذف", Loc.T("حذف", "ar"));
        Assert.Equal("نص غير معروف", Loc.T("نص غير معروف", "en"));
        Assert.Equal("  Delete ", Loc.T("  حذف ", "en"));
    }

    [Fact]
    public void Display_options_apply_date_format_and_number_culture_with_safe_fallbacks()
    {
        var money = new FieldDef { Name = "M", Type = FieldType.Money };
        money.Settings.Decimals = 2;
        var date = new FieldDef { Name = "D", Type = FieldType.Date };
        var de = DisplayOptions.From("dd/MM/yyyy", "de-DE", "en", false);
        Assert.Equal("1.234,50", FieldValues.Display(money, 1234.5m, de));
        Assert.Equal("31/12/2026", FieldValues.Display(date, new DateTime(2026, 12, 31), de));
        Assert.Equal("Yes", FieldValues.Display(new FieldDef { Name = "B", Type = FieldType.Boolean }, true, de));
        // defaults are unchanged from v1.0.0
        Assert.Equal("1,234.50", FieldValues.Display(money, 1234.5m));
        Assert.Equal("2026/12/31", FieldValues.Display(date, new DateTime(2026, 12, 31)));
        Assert.Equal("نعم", FieldValues.Display(new FieldDef { Name = "B", Type = FieldType.Boolean }, true));
        var bad = DisplayOptions.From("%", "xx-NOPE-zz", "fr", true);
        Assert.Equal("ar", bad.Language);
        Assert.Equal("yyyy/MM/dd", bad.DateFormat);
        Assert.Equal("1,234.50", FieldValues.Display(money, 1234.5m, bad));
    }

    [Fact]
    public void System_settings_drive_report_formatting_and_legacy_number_culture_is_neutralised()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أ", ["Balance"] = 1234.5m });
        var rep = new ReportDef { Name = "ر", TableId = t.Id, Columns = [new ReportColumn { Path = "Balance" }] };
        Assert.Equal("1,234.50", ReportDataBuilder.Build(sys, admin, rep).Groups[0].Rows[0][0]);

        var d = sys.Context.CloneDesign();
        d.Settings.NumberCulture = "fr-FR";
        sys.Context.SaveDesign(d, "admin");
        var fr = ReportDataBuilder.Build(sys, admin, rep).Groups[0].Rows[0][0];
        Assert.Contains(",50", fr);
        Assert.Equal("fr-FR", sys.Context.Design.Settings.NumberCulture);

        // a v1.0.0 design stored "ar-SA" that was never applied; loading/saving it must not change number display
        var legacy = sys.Context.CloneDesign();
        legacy.Settings.SettingsVersion = 0; legacy.Settings.NumberCulture = "ar-SA";
        sys.Context.SaveDesign(legacy, "admin");
        Assert.Equal("", sys.Context.Design.Settings.NumberCulture);
        Assert.Equal(2, sys.Context.Design.Settings.SettingsVersion); // v1 neutralises legacy ar-SA; v2 adds the password-strength policy
    }
}
