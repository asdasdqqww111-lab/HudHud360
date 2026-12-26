namespace HudHud360.AI;

/// <summary>
/// LocalInferenceRuntime (component 5) — abstraction over the active inference backend.
/// Routes a request to the heuristic engine (always available) or the ONNX local model
/// (when loaded), choosing the best available backend. No network access.
/// </summary>
public sealed class LocalInferenceRuntime
{
    private readonly ModelRegistry _models;
    private readonly AiConfiguration _cfg;

    public LocalInferenceRuntime(ModelRegistry models, AiConfiguration cfg)
    {
        _models = models;
        _cfg = cfg;
    }

    public string Backend => _models.Selected.Backend;

    /// <summary>True when the current backend can actually serve a request.</summary>
    public bool IsReady =>
        _models.Selected.Backend == "heuristic" && _cfg.HeuristicEnabled ||
        _models.Selected.Backend == "onnx" && _cfg.OnnxEnabled;

    public string Describe()
    {
        var m = _models.Selected;
        return $"النموذج الحالي: {m.DisplayName} ({m.Backend}) — {m.Description}";
    }
}
