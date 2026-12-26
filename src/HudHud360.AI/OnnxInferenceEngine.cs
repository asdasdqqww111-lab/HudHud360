using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace HudHud360.AI;

/// <summary>
/// OnnxInferenceEngine (component 7) — runs a local ONNX language model on CPU via ONNX Runtime.
/// It is used only when a model file is present on disk AND its word-level vocabulary
/// (<c>&lt;model&gt;.vocab.json</c>, see <see cref="VocabularyTokenizer"/>) is loaded; without a real
/// vocabulary the engine refuses to generate instead of inventing pseudo-tokens (HH-007).
/// The platform ships with the heuristic engine always on; this adds richer generation when a model
/// is installed via the Offline AI Pack. No network access of any kind.
/// </summary>
public sealed class OnnxInferenceEngine : IDisposable
{
    private InferenceSession? _session;
    private readonly object _lock = new();
    private readonly Tokenizer _tok;
    private VocabularyTokenizer? _vocab;
    private string _modelPath = "";
    private bool _loaded;

    public OnnxInferenceEngine(Tokenizer tok) => _tok = tok;

    public bool IsLoaded => _loaded;

    /// <summary>True only when a model session and a trained vocabulary are both available.</summary>
    public bool CanGenerate { get { lock (_lock) return _loaded && _vocab is { IsTrained: true }; } }

    /// <summary>Loads the model from <paramref name="modelPath"/> plus its sibling <c>.vocab.json</c>. Returns false if the file is missing/invalid.</summary>
    public bool TryLoad(string modelPath) => TryLoad(modelPath, Path.ChangeExtension(modelPath, ".vocab.json"));

    /// <summary>Loads the model from <paramref name="modelPath"/> and the vocabulary from <paramref name="vocabPath"/> (either may be absent; generation stays unavailable until both load).</summary>
    public bool TryLoad(string modelPath, string? vocabPath)
    {
        lock (_lock)
        {
            if (!File.Exists(modelPath)) return false;
            try
            {
                var opts = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
                _session?.Dispose();
                _session = new InferenceSession(modelPath, opts);
                _modelPath = modelPath;
                _loaded = true;
            }
            catch
            {
                _session = null;
                _loaded = false;
                return false;
            }
            _vocab = null;
            if (!string.IsNullOrEmpty(vocabPath) && File.Exists(vocabPath))
            {
                try { _vocab = VocabularyTokenizer.Load(vocabPath); }
                catch { _vocab = null; }
            }
            return true;
        }
    }

    /// <summary>
    /// Runs a single-turn generation with the real vocabulary tokenizer. Returns null when no model +
    /// vocabulary pair is loaded, when the prompt encodes to nothing, or when the model rejects the
    /// input — the caller then falls back to the heuristic engine. Deterministic fake tokens are never produced.
    /// </summary>
    public string? Generate(string prompt, AiConfiguration cfg)
    {
        lock (_lock)
        {
            if (!_loaded || _session is null || _vocab is not { IsTrained: true } vocab) return null;
            var ids = vocab.Encode(prompt);
            if (ids.Length == 0) return null;
            if (ids.Length > 512) ids = ids[..512];
            try
            {
                var inputName = _session.InputMetadata.Keys.First();
                var shape = new[] { 1, ids.Length };
                var tensor = new DenseTensor<long>(ids, shape);
                // NamedOnnxValue does not implement IDisposable in ONNX Runtime 1.20.1 (the disposable
                // variant is DisposableNamedOnnxValue, which has no CreateFromTensor factory), so no using here.
                var namedInput = Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor(inputName, tensor);
                using var results = _session.Run(new[] { namedInput });
                var output = results.First().AsTensor<long>();
                var text = vocab.Decode(output.ToArray().Take(256));
                return text.Trim().Length > 0 ? text.Trim() : null;
            }
            // ONNX Runtime 1.20.1 managed API surfaces model failures as OnnxRuntimeException;
            // there is no public OrtException type in that version (verified against upstream v1.20.1 sources).
            catch (OnnxRuntimeException) { return null; }
        }
    }

    public void Dispose()
    {
        lock (_lock) { _session?.Dispose(); _session = null; _vocab = null; _loaded = false; }
    }
}
