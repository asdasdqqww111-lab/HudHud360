namespace HudHud360.AI;

/// <summary>
/// ModelManifest (component 3) — metadata describing a local AI model, including its license.
/// Used so the engine can select, validate and display models without loading them.
/// </summary>
public sealed class ModelManifest
{
    public string Id { get; init; } = "";
    public string DisplayName { get; init; } = "";
    /// <summary>Absolute path to the model file on disk, or null for the built-in heuristic engine.</summary>
    public string? Path { get; init; }
    public string Backend { get; init; } = "heuristic"; // heuristic | onnx
    public string Architecture { get; init; } = "";
    public int ParameterCountM { get; init; } // millions
    public string Quantization { get; init; } = "";
    /// <summary>Languages the model handles well.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];
    public bool SupportsFunctionCalling { get; init; }
    public bool SupportsJsonMode { get; init; }
    public AiModelLicenseKind License { get; init; } = AiModelLicenseKind.Unknown;
    public string LicenseName { get; init; } = "";
    public string LicenseUrl { get; init; } = "";
    /// <summary>Approximate RAM footprint in MB when loaded.</summary>
    public int EstimatedRamMb { get; init; }
    public string Description { get; init; } = "";

    public bool IsLicensedOk(AiModelLicenseKind required) => License switch
    {
        AiModelLicenseKind.Permissive => true,
        AiModelLicenseKind.NonCommercial => required != AiModelLicenseKind.Restricted,
        AiModelLicenseKind.Restricted => true,
        _ => false,
    };
}

/// <summary>
/// ModelRegistry (component 2) — discovers, validates and selects local models.
/// Swapping the active model never requires rebuilding the platform.
/// </summary>
public sealed class ModelRegistry
{
    private readonly Dictionary<string, ModelManifest> _models = new(StringComparer.OrdinalIgnoreCase);
    private string _selectedId;

    public ModelRegistry(AiConfiguration config)
    {
        _selectedId = config.SelectedModelId;
        RegisterBuiltin(config);
    }

    private void RegisterBuiltin(AiConfiguration config)
    {
        var heuristic = new ModelManifest
        {
            Id = "heuristic-builtin",
            DisplayName = "محرك هدهد الهيوريסטי (مدمج)",
            Path = null,
            Backend = "heuristic",
            Architecture = "Rule-based Arabic NL parser",
            ParameterCountM = 0,
            Quantization = "—",
            Languages = ["ar", "en"],
            SupportsFunctionCalling = true,
            SupportsJsonMode = true,
            License = AiModelLicenseKind.Permissive,
            LicenseName = "هدهد ٣٦٠ محلي",
            LicenseUrl = "",
            EstimatedRamMb = 0,
            Description = "ذكاء محلي دائم التشغيل يعمل فوراً دون نموذج أو إنترنت."
        };
        _models[heuristic.Id] = heuristic;
    }

    public void Register(ModelManifest m)
    {
        _models[m.Id] = m;
        if (_selectedId is null || !_models.ContainsKey(_selectedId)) _selectedId = m.Id;
    }

    public IReadOnlyCollection<ModelManifest> All => _models.Values.ToList();

    public ModelManifest? Find(string id) => _models.TryGetValue(id, out var m) ? m : null;

    public ModelManifest Selected => Find(_selectedId) ?? _models["heuristic-builtin"];

    public string SelectedId => _selectedId;

    /// <summary>Swaps the active model. Returns false if the id is unknown.</summary>
    public bool Select(string id)
    {
        if (!_models.ContainsKey(id)) return false;
        _selectedId = id;
        return true;
    }

    /// <summary>Returns true if a model with the given backend is available and enabled.</summary>
    public bool IsAvailable(AiConfiguration cfg, string backend) =>
        cfg.HeuristicEnabled && backend == "heuristic" ||
        cfg.OnnxEnabled && _models.Values.Any(m => m.Backend == "onnx" && File.Exists(m.Path));
}
