using System.Collections.Immutable;

namespace HudHud360.AI;

/// <summary>
/// The 25 logical components of the HudHud AI — Local Intelligence Engine.
/// Grouped into five layers: Foundation, Inference, Knowledge, Tools/Safety, Orchestration.
/// </summary>
public static class AiComponents
{
    public static readonly ImmutableArray<string> All =
    [
        // 1. Foundation
        "AiConfiguration",          // 1  — configuration & capability flags
        "ModelRegistry",            // 2  — discovers/selects/swaps local models
        "ModelManifest",            // 3  — model metadata + licensing
        "Tokenizer",                // 4  — token counting / chunking
        "LocalInferenceRuntime",    // 5  — abstraction over an inference backend

        // 2. Inference
        "HeuristicInferenceEngine", // 6  — always-on, no-model intelligence
        "OnnxInferenceEngine",      // 7  — ONNX Runtime local LLM
        "PromptComposer",           // 8  — builds system/user prompts
        "ResponseParser",           // 9  — parses model output (text + JSON/tools)
        "InferenceScheduler",       // 10 — background inference, cancellation, dedup

        // 3. Knowledge
        "KnowledgeBase",            // 11 — platform knowledge documents
        "EmbeddingEngine",          // 12 — local embedding computation
        "VectorStore",              // 13 — persistent vector index
        "Retriever",                // 14 — RAG retrieval
        "AiMemoryStore",            // 15 — conversation memory

        // 4. Tools & Safety
        "ToolRegistry",             // 16 — tool discovery + schema
        "ToolDefinition",           // 17 — function-calling tool schema
        "PlatformToolBinder",       // 18 — binds platform engines to tools
        "PermissionGuard",          // 19 — execution-time permission enforcement
        "ApprovalGateway",          // 20 — approvals for sensitive operations
        "PromptGuard",              // 21 — prompt-injection defense

        // 5. Orchestration
        "AiChatService",            // 22 — chat orchestration
        "AiSystemGenerator",        // 23 — natural-language → system spec
        "AiDataAnalyst",            // 24 — data analysis
        "AiEngine",                 // 25 — composition root / facade
    ];

    public static readonly ImmutableArray<string> Foundation = All.Where(c => c is "AiConfiguration" or "ModelRegistry" or "ModelManifest" or "Tokenizer" or "LocalInferenceRuntime").ToImmutableArray();
    public static readonly ImmutableArray<string> Inference = All.Where(c => c is "HeuristicInferenceEngine" or "OnnxInferenceEngine" or "PromptComposer" or "ResponseParser" or "InferenceScheduler").ToImmutableArray();
    public static readonly ImmutableArray<string> Knowledge = All.Where(c => c is "KnowledgeBase" or "EmbeddingEngine" or "VectorStore" or "Retriever" or "AiMemoryStore").ToImmutableArray();
    public static readonly ImmutableArray<string> ToolsSafety = All.Where(c => c is "ToolRegistry" or "ToolDefinition" or "PlatformToolBinder" or "PermissionGuard" or "ApprovalGateway" or "PromptGuard").ToImmutableArray();
    public static readonly ImmutableArray<string> Orchestration = All.Where(c => c is "AiChatService" or "AiSystemGenerator" or "AiDataAnalyst" or "AiEngine").ToImmutableArray();
}

/// <summary>License kinds supported by the model manifest.</summary>
public enum AiModelLicenseKind { Unknown, Permissive, NonCommercial, Restricted }

/// <summary>Hardware target the engine tunes itself for.</summary>
public enum AiHardwareProfile { Auto, CpuOnly, CpuLowMemory }
