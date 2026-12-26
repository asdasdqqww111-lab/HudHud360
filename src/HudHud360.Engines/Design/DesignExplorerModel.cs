using HudHud360.Domain.Platform;

namespace HudHud360.Engines.Design;

/// <summary>
/// Read model summarising every design component of a system — the data the Unified Design
/// Environment renders as one overview of tables, relations, screens, forms, rules, workflows,
/// block graphs, queries, reports, navigation and security. Pure projection; no writes.
/// </summary>
public sealed class DesignExplorerModel
{
    public SystemDesign Design { get; }

    public DesignExplorerModel(SystemDesign design) => Design = design;

    public int TableCount => Design.Tables.Count;
    public int RelationCount => Design.Relations.Count;
    public int ScreenCount => Design.Screens.Count;
    public int FormCount => Design.Forms.Count;
    public int RuleCount => Design.Rules.Count;
    public int WorkflowCount => Design.Workflows.Count;
    public int BlockGraphCount => Design.BlockGraphs.Count;
    public int QueryCount => Design.Queries.Count;
    public int ReportCount => Design.Reports.Count;
    public int NavCount => Design.Navigation.Count;

    public IReadOnlyList<string> ScreenTitles => Design.Screens.Select(s => s.Name).ToList();
    public IReadOnlyList<string> FormTitles => Design.Forms.Select(f => f.Name).ToList();
    public IReadOnlyList<string> RelationTitles => Design.Relations.Select(r => r.DisplayName).ToList();
    public IReadOnlyList<string> NavTitles => Design.Navigation.Select(n => n.Title).ToList();

    /// <summary>Overall component inventory for the environment's summary grid.</summary>
    public IReadOnlyList<(string Label, int Count)> Inventory =>
    [
        ("الجداول", TableCount), ("العلاقات", RelationCount), ("الشاشات", ScreenCount),
        ("النماذج", FormCount), ("القواعد", RuleCount), ("سير العمل", WorkflowCount),
        ("مخططات الكتل", BlockGraphCount), ("الاستعلامات", QueryCount), ("التقارير", ReportCount),
        ("عناصر التنقل", NavCount), ("العمليات المعقدة", Design.ComplexOperations.Count)
    ];
}
