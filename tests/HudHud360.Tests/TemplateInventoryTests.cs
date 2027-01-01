using System.Text;
using HudHud360.Engines.Templates;

namespace HudHud360.Tests;

/// <summary>TEMPORARY diagnostic: prints a runtime inventory of every catalog template via the failure message.
/// Replaced by TemplateCompletenessTests once enrichment targets are known.</summary>
[Trait("Category", "IntegrationTests")]
public class TemplateInventoryTests
{
    [Fact]
    public void Inventory()
    {
        var sb = new StringBuilder();
        foreach (var t in TemplateCatalog.All)
        {
            var r = t.Build();
            var d = r.Design;
            sb.AppendLine($"{t.Id}: Tbl={d.Tables.Count} Fld={d.Tables.Sum(x => x.Fields.Count)} Rel={d.Relations.Count} Scr={d.Screens.Count} Frm={d.Forms.Count} Rul={d.Rules.Count} Wf={d.Workflows.Count} Rpt={d.Reports.Count}Qry={d.Queries.Count} Blk={d.BlockGraphs.Count} Cpx={d.ComplexOperations.Count} Nav={d.Navigation.Count} Roles={r.Roles.Count} Inv={(d.Inventory is null ? 0 : 1)} Wh={(d.Warehouse is null ? 0 : 1)} Home={(d.HomeScreenId is null ? "-" : "Y")}");
        }
        Assert.Fail(sb.ToString());
    }
}
