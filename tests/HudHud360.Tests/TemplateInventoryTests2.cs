using System.Text;
using HudHud360.Engines.Templates;

namespace HudHud360.Tests;

/// <summary>TEMPORARY diagnostic (2/2): runtime inventory for the templates not covered by the first pass.</summary>
[Trait("Category", "IntegrationTests")]
public class TemplateInventoryTests2
{
    private static string Line(TemplateInfo t)
    {
        var r = t.Build();
        var d = r.Design;
        return $"{t.Id}: Tbl={d.Tables.Count} Fld={d.Tables.Sum(x => x.Fields.Count)} Rel={d.Relations.Count} Scr={d.Screens.Count} Frm={d.Forms.Count} Rul={d.Rules.Count} Wf={d.Workflows.Count} Rpt={d.Reports.Count} Qry={d.Queries.Count} Blk={d.BlockGraphs.Count} Cpx={d.ComplexOperations.Count} Nav={d.Navigation.Count} Roles={r.Roles.Count}";
    }

    [Fact]
    public void InventoryA()
    {
        var ids = new[] { "OfficialCorrespondence", "school", "university", "hr", "company", "hospital", "projects", "complaints" };
        var sb = new StringBuilder();
        foreach (var t in TemplateCatalog.All.Where(t => ids.Contains(t.Id))) sb.AppendLine(Line(t));
        Assert.Fail(sb.ToString());
    }

    [Fact]
    public void InventoryB()
    {
        var ids = new[] { "archive", "correspondence", "realestate", "library", "sales", "purchases", "assets", "maintenance", "association", "crm", "tasks" };
        var sb = new StringBuilder();
        foreach (var t in TemplateCatalog.All.Where(t => ids.Contains(t.Id))) sb.AppendLine(Line(t));
        Assert.Fail(sb.ToString());
    }
}
