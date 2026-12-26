using System.Collections.Immutable;
using System.Security.Cryptography;

namespace HudHud360.AI;

/// <summary>
/// EmbeddingEngine (component 12) — deterministic, local, dependency-free embeddings.
/// Uses a hashing bag-of-words/character-ngram vector. No model, no network. Stable across runs.
/// </summary>
public sealed class EmbeddingEngine
{
    private const int Dim = 256;

    public ImmutableArray<float> Embed(string text)
    {
        var vec = new float[Dim];
        if (string.IsNullOrWhiteSpace(text)) return vec.ToImmutableArray();

        foreach (var token in Tokenize(text))
        {
            var h = StableHash(token) % Dim;
            var sign = (StableHash(token + "#s") % 2 == 0) ? 1f : -1f;
            vec[h] += sign;
        }
        // Also add character trigrams for Arabic robustness
        var normalized = text.Replace(" ", "").Replace("\r", "").Replace("\n", "").ToLowerInvariant();
        for (int i = 0; i + 2 < normalized.Length; i++)
        {
            var tri = normalized.Substring(i, 3);
            var h2 = StableHash(tri) % Dim;
            vec[h2] += 0.5f;
        }
        // L2 normalize
        float norm = 0;
        foreach (var v in vec) norm += v * v;
        norm = (float)Math.Sqrt(norm);
        if (norm > 0) for (int i = 0; i < Dim; i++) vec[i] /= norm;
        return vec.ToImmutableArray();
    }

    private static IEnumerable<string> Tokenize(string s)
    {
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(s, @"[؀-ۿ]+|[A-Za-z0-9_]+"))
            yield return m.Value.ToLowerInvariant();
    }

    private static uint StableHash(string s)
    {
        // FNV-1a for deterministic, order-stable hashing
        uint h = 2166136261;
        foreach (var c in s)
        {
            h ^= c;
            h *= 16777619;
        }
        return h;
    }
}

/// <summary>
/// VectorStore (component 13) — persistent, local vector index backed by a JSON file.
/// Stores document metadata + embeddings. No external service.
/// </summary>
public sealed class VectorStore
{
    private readonly string _path;
    private readonly EmbeddingEngine _embedder;
    private readonly List<StoredDoc> _docs = [];
    private readonly object _lock = new();

    private sealed class StoredDoc
    {
        public string Id { get; set; } = "";
        public string Text { get; set; } = "";
        public string Source { get; set; } = "";
        public string Category { get; set; } = "";
        public ImmutableArray<float> Vector { get; set; } = [];
    }

    public VectorStore(string storePath, EmbeddingEngine embedder)
    {
        _path = storePath;
        _embedder = embedder;
        Load();
    }

    public int Count { get { lock (_lock) return _docs.Count; } }

    public void Add(string id, string text, string source, string category)
    {
        var vec = _embedder.Embed(text);
        lock (_lock)
        {
            _docs.RemoveAll(d => d.Id == id);
            _docs.Add(new StoredDoc { Id = id, Text = text, Source = source, Category = category, Vector = vec });
        }
        Persist();
    }

    public IReadOnlyList<(string Text, string Source, double Score)> Search(string query, int topK)
    {
        var qv = _embedder.Embed(query);
        lock (_lock)
        {
            return _docs
                .Select(d => (d: d, score: Cosine(qv, d.Vector)))
                .OrderByDescending(x => x.score)
                .Take(topK)
                .Select(x => (x.d.Text, x.d.Source, x.score))
                .ToList();
        }
    }

    public static double Cosine(ImmutableArray<float> a, ImmutableArray<float> b)
    {
        float dot = 0, na = 0, nb = 0;
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        if (na == 0 || nb == 0) return 0;
        return dot / ((float)Math.Sqrt(na) * (float)Math.Sqrt(nb));
    }

    private void Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_path)) return;
            try
            {
                var json = File.ReadAllText(_path);
                var docs = System.Text.Json.JsonSerializer.Deserialize<List<StoredDoc>>(json);
                if (docs != null) _docs.AddRange(docs);
            }
            catch { /* corrupt store — start fresh, never crash the platform */ }
        }
    }

    private void Persist()
    {
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(_docs);
            File.WriteAllText(_path, json);
        }
        catch { /* best-effort persistence; never crash the platform */ }
    }
}

/// <summary>
/// Retriever (component 14) — RAG retrieval. Wraps the VectorStore and returns the top-K snippets.
/// </summary>
public sealed class Retriever
{
    private readonly VectorStore _store;
    public Retriever(VectorStore store) => _store = store;

    public IReadOnlyList<string> Retrieve(string query, int topK)
    {
        return _store.Search(query, topK)
            .Select(x => $"{x.Text}  (المصدر: {x.Source})")
            .ToList();
    }
}
