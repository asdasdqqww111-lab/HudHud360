using System.Text;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Reporting;
using HudHud360.Reporting.Import;

namespace HudHud360.Tests;

[Trait("Category", "EngineTests")]
public class ReportingTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private (SystemServices, UserSession, TableDef) Seed()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "شركة أ", ["Balance"] = 100, ["Status"] = "نشط" });
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "شركة ب", ["Balance"] = 250, ["Status"] = "نشط" });
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "=HYPERLINK(\"x\")", ["Balance"] = 50, ["Status"] = "موقوف" });
        return (sys, admin, t);
    }

    [Fact]
    public void Report_groups_and_totals_and_hides_secret_fields()
    {
        var (sys, admin, t) = Seed();
        var rep = new ReportDef { Name = "أرصدة العملاء", TableId = t.Id, Columns = [new ReportColumn { Path = "Name" }, new ReportColumn { Path = "Balance", Aggregate = AggregateKind.Sum }], GroupBy = "Status" };
        var data = ReportDataBuilder.Build(sys, admin, rep);
        Assert.Equal(3, data.RowCount);
        Assert.Equal(2, data.Groups.Count);
        Assert.Contains("400", data.GrandTotals[1]);
        Assert.Contains(data.Groups, g => g.Key == "نشط" && g.Rows.Count == 2);
        Assert.DoesNotContain(ReportDataBuilder.DefaultColumns(t), c => c.Path == "Pin");
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("xlsx")]
    [InlineData("csv")]
    public void Table_export_produces_valid_files(string format)
    {
        var (sys, admin, t) = Seed();
        var path = Path.Combine(_env.Root, "out." + format);
        sys.Exporter!.ExportTable(admin, t, format, path);
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 50);
        switch (format)
        {
            case "pdf": Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4)); break;
            case "xlsx": Assert.Equal("PK", Encoding.ASCII.GetString(bytes, 0, 2)); break;
            case "csv":
                Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
                var text = Encoding.UTF8.GetString(bytes);
                Assert.Contains("شركة أ", text);
                Assert.Contains("'=HYPERLINK", text);
                break;
        }
    }

    [Fact]
    public void Csv_escaping_quotes_separators_and_formula_prefixes()
    {
        Assert.Equal("\"a,b\"", CsvRenderer.Escape("a,b"));
        Assert.Equal("\"قال \"\"مرحبا\"\"\"", CsvRenderer.Escape("قال \"مرحبا\""));
        Assert.Equal("'+cmd", CsvRenderer.Escape("+cmd"));
        Assert.Equal("'@SUM(A1)", CsvRenderer.Escape("@SUM(A1)"));
        Assert.Equal("-5", CsvRenderer.Escape("-5"));
        Assert.Equal("عادي", CsvRenderer.Escape("عادي"));
    }

    [Fact]
    public void Csv_import_with_automap_preview_validation_and_undo()
    {
        var (sys, admin, t) = Seed();
        var csv = Path.Combine(_env.Root, "in.csv");
        File.WriteAllText(csv, "الاسم;الهاتف;الرصيد;الحالة\nعميل مستورد 1;0555111222;300;نشط\n;0555;abc;غير موجود\nعميل مستورد 2;;\"1,250\";موقوف\nشركة أ;;1;نشط\n", new UTF8Encoding(true));
        var file = TabularReader.Read(csv);
        Assert.Equal(4, file.Headers.Count);
        Assert.Equal(4, file.Rows.Count);
        var imp = new ImportService(sys);
        var map = ImportService.AutoMap(t, file);
        Assert.Equal(t.Field("Name")!.Id, map[0]);
        Assert.Equal(t.Field("Balance")!.Id, map[2]);
        var preview = imp.Preview(admin, t, file, map);
        Assert.Equal(4, preview.Rows.Count);
        Assert.Contains(preview.Rows, r => r.RowNumber == 3 && r.Errors.Count > 0);
        var before = sys.Records.Count(admin, t);
        var result = imp.Import(admin, t, file, map, skipInvalid: true);
        Assert.Equal(before + result.Inserted, sys.Records.Count(admin, t));
        Assert.True(result.Inserted >= 2);
        var batch = imp.Batches(admin, t.Id).Single();
        imp.Undo(admin, batch.Id);
        Assert.Equal(before, sys.Records.Count(admin, t));
    }
}
