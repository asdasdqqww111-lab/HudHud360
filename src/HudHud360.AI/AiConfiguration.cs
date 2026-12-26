using HudHud360.Engines.Platform;

namespace HudHud360.AI;

/// <summary>
/// AiConfiguration (component 1) — the AI engine's configuration and capability flags.
/// All values are stored locally, never sent anywhere. Telemetry is permanently disabled.
/// </summary>
public sealed class AiConfiguration
{
    /// <summary>When true the engine never makes any outbound network call (hard guarantee).</summary>
    public bool LocalOnly { get; set; } = true;

    /// <summary>When true no diagnostic/analytics telemetry of any kind is produced.</summary>
    public bool TelemetryDisabled { get; set; } = true;

    /// <summary>Hardware profile the engine tunes inference for.</summary>
    public AiHardwareProfile Hardware { get; set; } = AiHardwareProfile.Auto;

    /// <summary>Maximum context (in tokens) fed to the model.</summary>
    public int MaxContextTokens { get; set; } = 2048;

    /// <summary>Maximum output tokens generated per turn.</summary>
    public int MaxOutputTokens { get; set; } = 512;

    /// <summary>Number of RAG documents retrieved per turn.</summary>
    public int RetrievalTopK { get; set; } = 4;

    /// <summary>Whether the heuristic engine is enabled (the always-on, no-model baseline).</summary>
    public bool HeuristicEnabled { get; set; } = true;

    /// <summary>Whether ONNX local LLM inference is enabled (needs a model on disk).</summary>
    public bool OnnxEnabled { get; set; } = true;

    /// <summary>Whether tool (function) calling is permitted.</summary>
    public bool ToolCallingEnabled { get; set; } = true;

    /// <summary>Whether the AI requires explicit user approval before executing sensitive tools.</summary>
    public bool ApprovalRequired { get; set; } = true;

    /// <summary>Whether prompt-injection defense is active.</summary>
    public bool PromptGuardEnabled { get; set; } = true;

    /// <summary>Number of turns of conversation memory retained.</summary>
    public int MemoryTurns { get; set; } = 6;

    /// <summary>Default model id selected in the registry.</summary>
    public string SelectedModelId { get; set; } = "heuristic-builtin";

    /// <summary>Resolves the hardware profile from a detected machine profile.</summary>
    public AiHardwareProfile ResolveHardware(AiHardwareProfile detected) =>
        Hardware == AiHardwareProfile.Auto ? detected : Hardware;

    public static AiConfiguration Default => new();
}
