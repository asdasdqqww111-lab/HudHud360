using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Security;

namespace HudHud360.Engines.Blocks;

/// <summary>
/// The Block Debugger's engine-side controller: runs a block graph against a live
/// <see cref="BlockEngine"/> with tracing enabled and returns the ordered trace the UI renders.
/// It never touches the design; it only executes against a snapshot the caller provides.
/// </summary>
public sealed class BlockDebugController
{
    private readonly BlockEngine _engine;

    public BlockDebugController(BlockEngine engine) => _engine = engine;

    /// <summary>Result of one debug run: the engine result plus the ordered trace events.</summary>
    public sealed record DebugRun(BlockRunResult Result, IReadOnlyList<BlockTraceEvent> Trace);

    /// <summary>
    /// Runs the graph with full tracing. <paramref name="dryRun"/> simulates data-changing blocks
    /// (no writes) — the safe way to inspect a graph before saving it.
    /// </summary>
    public async Task<DebugRun> RunAsync(BlockGraph g, UserSession session, TableDef? table = null,
        long? recordId = null, IReadOnlyDictionary<string, object?>? record = null, bool dryRun = true,
        CancellationToken ct = default)
    {
        var trace = new List<BlockTraceEvent>();
        var result = await _engine.RunAsync(g, new BlockRunContext
        {
            Session = session,
            Table = table,
            RecordId = recordId,
            Record = record is null ? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, object?>(record, StringComparer.OrdinalIgnoreCase),
            DryRun = dryRun,
            OnTrace = e => trace.Add(e)
        }, ct).ConfigureAwait(false);
        return new DebugRun(result, trace);
    }

    /// <summary>
    /// Validates a graph and returns the human-readable issues (same engine validation the studio uses),
    /// for the debugger's pre-run health check.
    /// </summary>
    public List<BlockIssue> Validate(BlockGraph g, SystemDesign? design = null) => _engine.Validate(g, design);

    /// <summary>Nodes and links of a graph, ready for the debugger's node map.</summary>
    public (IReadOnlyList<BlockNode> Nodes, IReadOnlyList<BlockLink> Links) GraphMap(BlockGraph g) => (g.Nodes, g.Links);
}
