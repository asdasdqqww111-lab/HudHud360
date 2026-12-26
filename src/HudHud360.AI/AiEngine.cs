using HudHud360.Engines.Platform;
using HudHud360.Engines.Security;

namespace HudHud360.AI;

/// <summary>
/// AiEngine (component 25) — the composition root and public facade for the HudHud AI —
/// Local Intelligence Engine. Wires all 25 components together, exposes a simple API for the
/// UI, and enforces local-only operation. Construct once per platform session.
/// </summary>
public sealed class AiEngine : IDisposable
{
    public AiConfiguration Config { get; }
    public ModelRegistry Models { get; }
    public Tokenizer Tokenizer { get; }
    public LocalInferenceRuntime Inference { get; }
    public HeuristicInferenceEngine Heuristic { get; }
    public OnnxInferenceEngine Onnx { get; }
    public PromptComposer Composer { get; }
    public ResponseParser Parser { get; }
    public InferenceScheduler Scheduler { get; }
    public KnowledgeBase Knowledge { get; }
    public EmbeddingEngine Embedder { get; }
    public VectorStore VectorStore { get; }
    public Retriever Retriever { get; }
    public AiMemoryStore Memory { get; }
    public ToolRegistry Tools { get; }
    public PermissionGuard Permission { get; }
    public ApprovalGateway Approval { get; }
    public PromptGuard PromptGuard { get; }
    public AiChatService Chat { get; }
    public AiSystemGenerator SystemGenerator { get; }
    public AiDataAnalyst DataAnalyst { get; }

    private readonly string _dataRoot;
    private readonly bool _ownsOnnx;

    public AiEngine(
        AiConfiguration cfg,
        string dataRoot,
        PlatformSecurityService? security = null,
        PlatformSession? session = null,
        string systemId = "",
        Func<string, bool>? approver = null,
        IAiToolBackend? toolBackend = null)
    {
        _dataRoot = dataRoot;
        Config = cfg;
        Models = new ModelRegistry(cfg);
        Tokenizer = new Tokenizer();
        Inference = new LocalInferenceRuntime(Models, cfg);
        Heuristic = new HeuristicInferenceEngine(Tokenizer);
        Onnx = new OnnxInferenceEngine(Tokenizer);
        _ownsOnnx = true;
        Composer = new PromptComposer();
        Parser = new ResponseParser();
        Scheduler = new InferenceScheduler();
        Knowledge = new KnowledgeBase();
        Embedder = new EmbeddingEngine();
        var storeDir = Path.Combine(dataRoot, "Ai", "vectors");
        Directory.CreateDirectory(storeDir);
        VectorStore = new VectorStore(Path.Combine(storeDir, "store.json"), Embedder);
        Retriever = new Retriever(VectorStore);
        Memory = new AiMemoryStore(cfg);

        // Ingest knowledge base into the vector store on first use.
        IngestKnowledge();

        Tools = new PlatformToolBinder(new ToolRegistry(), toolBackend).RegisterStandardTools();
        Permission = security is not null ? new PermissionGuard(security) : new PermissionGuard(null!);
        Approval = new ApprovalGateway();
        PromptGuard = new PromptGuard();

        Chat = new AiChatService(cfg, Models, Tokenizer, Heuristic, Onnx, Composer, Parser,
            Retriever, Memory, Tools, Permission, Approval, PromptGuard, Scheduler,
            session, systemId, approver ?? (_ => false));
        SystemGenerator = new AiSystemGenerator(Tokenizer);
        DataAnalyst = new AiDataAnalyst(Tokenizer);
    }

    /// <summary>Ingests the knowledge base into the vector store (idempotent).</summary>
    private void IngestKnowledge()
    {
        foreach (var doc in Knowledge.Documents)
        {
            VectorStore.Add(doc.Id, doc.Text, doc.Source, doc.Category);
        }
    }

    /// <summary>Attempts to load a local ONNX model from disk. Returns success.</summary>
    public bool LoadModel(string modelPath)
    {
        if (!Config.OnnxEnabled) return false;
        var ok = Onnx.TryLoad(modelPath);
        if (ok)
        {
            // Register the model in the registry so it can be selected.
            Models.Register(new ModelManifest
            {
                Id = "onnx-" + Path.GetFileNameWithoutExtension(modelPath),
                DisplayName = Path.GetFileName(modelPath),
                Path = modelPath,
                Backend = "onnx",
                Architecture = "ONNX local model",
                Languages = ["ar", "en"],
                SupportsFunctionCalling = true,
                SupportsJsonMode = true,
                License = AiModelLicenseKind.Permissive,
                LicenseName = "مرخص للاستخدام المحلي",
                EstimatedRamMb = 1024,
                Description = "نموذج محلي مُحمّل من الحزمة المخصصة للعمل دون اتصال خارجي."
            });
            Models.Select("onnx-" + Path.GetFileNameWithoutExtension(modelPath));
        }
        return ok;
    }

    /// <summary>First-run / health checks. Returns a report of what is ready.</summary>
    public AiHealthReport RunFirstRunChecks()
    {
        var report = new AiHealthReport();
        report.Components = AiComponents.All.ToList();
        report.Config = Config;
        report.HeuristicReady = Config.HeuristicEnabled;
        report.OnnxReady = Onnx.IsLoaded;
        report.ModelCount = Models.All.Count;
        report.SelectedModel = Models.Selected.DisplayName;
        report.ToolCount = Tools.All.Count;
        report.KnowledgeCount = Knowledge.Documents.Count;
        report.VectorCount = VectorStore.Count;
        report.LocalOnly = Config.LocalOnly;
        report.TelemetryDisabled = Config.TelemetryDisabled;
        report.Hardware = Config.ResolveHardware(DetectHardware());
        report.AllChecksPassed = report.HeuristicReady && report.LocalOnly && report.TelemetryDisabled;
        return report;
    }

    /// <summary>Detects a conservative hardware profile (CPU-only, low memory).</summary>
    private static AiHardwareProfile DetectHardware()
    {
        var memMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024);
        return memMb < 4096 ? AiHardwareProfile.CpuLowMemory : AiHardwareProfile.CpuOnly;
    }

    public string GenerateSystemPlan(string description)
    {
        var plan = SystemGenerator.Generate(description, new AiContext { Config = Config }, Models.SelectedId);
        return SystemGenerator.ToJson(plan);
    }

    public void Dispose()
    {
        if (_ownsOnnx) Onnx.Dispose();
    }
}

public sealed class AiHealthReport
{
    public IReadOnlyList<string> Components { get; set; } = [];
    public AiConfiguration Config { get; set; } = new();
    public bool HeuristicReady { get; set; }
    public bool OnnxReady { get; set; }
    public int ModelCount { get; set; }
    public string SelectedModel { get; set; } = "";
    public int ToolCount { get; set; }
    public int KnowledgeCount { get; set; }
    public int VectorCount { get; set; }
    public bool LocalOnly { get; set; }
    public bool TelemetryDisabled { get; set; }
    public AiHardwareProfile Hardware { get; set; }
    public bool AllChecksPassed { get; set; }
}
