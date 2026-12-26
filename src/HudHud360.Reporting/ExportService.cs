using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines;
using HudHud360.Engines.Actions;
using HudHud360.Security;

namespace HudHud360.Reporting;

/// <summary>Exports reports and tables to PDF, XLSX and CSV. Permission checks happen in <see cref="ReportDataBuilder"/>.</summary>
public sealed class ExportService(Func<SystemServices> services) : IExportService
{
    public string ExportReport(UserSession s, string reportId, string format, string path, ConditionNode? extraFilter = null)
    {
        var sys = services();
        var r = sys.Context.Design.Report(reportId) ?? throw new HudHudException(ErrorCategory.NotFound, "التقرير غير موجود.");
        return Write(ReportDataBuilder.Build(sys, s, r, extraFilter, exporting: true), format, path);
    }

    public string ExportTable(UserSession s, TableDef table, string format, string path, ConditionNode? filter = null, string? search = null, ConditionNode? userFilter = null) =>
        Write(ReportDataBuilder.ForTable(services(), s, table, filter, search, userFilter), format, path);

    public string ExportTabular(UserSession s, TabularExport t, string format, string path)
    {
        var sys = services();
        var data = new ReportData
        {
            Title = t.Title, Subtitle = t.Subtitle, FilterDescription = t.FilterDescription, Landscape = t.Landscape, SystemName = sys.Context.Info.Name,
            PrintedBy = s.User.ToString(), LogoPath = File.Exists(sys.Context.Paths.Logo) ? sys.Context.Paths.Logo : null
        };
        for (var i = 0; i < t.Columns.Count; i++)
        {
            var (header, numeric, width) = t.Columns[i];
            data.Columns.Add(new ReportColumnInfo { Header = header, Path = numeric ? "=c" + i : "c" + i, Width = width <= 0 ? 1 : width });
        }
        var g = new ReportGroup();
        foreach (var r in t.Rows) { g.Rows.Add(r.Select(x => x ?? "").ToArray()); g.Raw.Add(r.Cast<object?>().ToArray()); }
        data.Groups.Add(g);
        data.GrandTotals = t.Totals;
        data.Signatures.AddRange(t.Signatures);
        return Write(data, format, path);
    }

    public static string Write(ReportData data, string format, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        switch (format.ToLowerInvariant().TrimStart('.'))
        {
            case "pdf": File.WriteAllBytes(path, PdfRenderer.Render(data)); break;
            case "xlsx": XlsxRenderer.Render(data, path); break;
            case "csv": CsvRenderer.Render(data, path); break;
            default: throw new HudHudException(ErrorCategory.Validation, $"صيغة التصدير «{format}» غير مدعومة.");
        }
        return path;
    }
}
