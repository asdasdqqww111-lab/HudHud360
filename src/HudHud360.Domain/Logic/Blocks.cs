namespace HudHud360.Domain.Logic;

public enum BlockCategory { Data, Screen, Form, Action, Condition, Workflow, Report, Chart, Security, Navigation, File, Automation, Notification, Calculation, Validation, Composite }
public enum PortType { Flow, Any, Text, Number, Boolean, Date, Record, RecordList, Table }
public enum PortDirection { Input, Output }

public sealed class PortDef
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    public PortType Type { get; set; }
    public PortDirection Direction { get; set; }
    public bool Required { get; set; }
}

public sealed class BlockPropertyDef
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>text, number, bool, table, field, screen, choice, expression, report, role, user</summary>
    public string Editor { get; set; } = "text";
    public List<string> Choices { get; set; } = [];
    public string? Default { get; set; }
    public bool Required { get; set; }
}

/// <summary>Catalog definition of a block type (built-in or composite).</summary>
public sealed class BlockDefinition
{
    public string BlockId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public BlockCategory Category { get; set; }
    public string Icon { get; set; } = "■";
    public string Version { get; set; } = "1.0";
    public List<PortDef> Ports { get; set; } = [];
    public List<BlockPropertyDef> Properties { get; set; } = [];
    public List<string> Dependencies { get; set; } = [];
    /// <summary>For composite blocks: the inner graph plus the mapping of exposed ports.</summary>
    public BlockGraph? Inner { get; set; }
    public List<ExposedPort> Exposed { get; set; } = [];
    /// <summary>For module (scaffold) blocks: a design fragment applied to the system.</summary>
    public SystemFragment? Fragment { get; set; }
    public IEnumerable<PortDef> Inputs => Ports.Where(p => p.Direction == PortDirection.Input);
    public IEnumerable<PortDef> Outputs => Ports.Where(p => p.Direction == PortDirection.Output);
}

public sealed class ExposedPort
{
    public string Name { get; set; } = "";
    public string InnerNodeId { get; set; } = "";
    public string InnerPort { get; set; } = "";
}

public sealed class BlockGraph
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public List<BlockNode> Nodes { get; set; } = [];
    public List<BlockLink> Links { get; set; } = [];
    public override string ToString() => Name;
}

public sealed class BlockNode
{
    public string Id { get; set; } = Ids.New();
    public string BlockId { get; set; } = "";
    public string? Title { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public string? GroupId { get; set; }
    public Dictionary<string, string> Props { get; set; } = [];
    public string? P(string key) => Props.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
}

public sealed class BlockLink
{
    public string Id { get; set; } = Ids.New();
    public string FromNodeId { get; set; } = "";
    public string FromPort { get; set; } = "";
    public string ToNodeId { get; set; } = "";
    public string ToPort { get; set; } = "";
}

/// <summary>A portable design fragment (tables, relations, forms, screens, reports…) used by module blocks, templates and the AI builder.</summary>
public sealed class SystemFragment
{
    public List<Data.TableDef> Tables { get; set; } = [];
    public List<Data.RelationDef> Relations { get; set; } = [];
    public List<Ui.FormDef> Forms { get; set; } = [];
    public List<Ui.ScreenDef> Screens { get; set; } = [];
    public List<ReportDef> Reports { get; set; } = [];
    public List<RuleDef> Rules { get; set; } = [];
    public List<WorkflowDef> Workflows { get; set; } = [];
    public List<Ui.NavItem> Navigation { get; set; } = [];
    public List<Security.RoleTemplate> Roles { get; set; } = [];
}
