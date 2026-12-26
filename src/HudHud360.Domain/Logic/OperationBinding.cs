namespace HudHud360.Domain.Logic;

/// <summary>Reference only; the runtime resolves a published operation in the current system.
/// Inputs map variable names to field ids, selected query columns (alias.field) or KPI Value/Count.
/// An omitted mapping uses the input's own name. No expressions or executable graphs are stored here.</summary>
public sealed class OperationBinding
{
    public string OperationId { get; set; } = "";
    public string Output { get; set; } = "Result";
    public Dictionary<string, string> Inputs { get; set; } = [];

    public OperationBinding Clone() => new() { OperationId = OperationId, Output = Output, Inputs = new(Inputs) };
}
