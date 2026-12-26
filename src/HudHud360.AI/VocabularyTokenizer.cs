using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HudHud360.AI;

/// <summary>
/// Word-level tokenizer with a real, trainable vocabulary for the ONNX engine (HH-007).
/// Text is NFKC-normalized and Arabic-normalized (أ/إ/آ→ا, ة→ه, ى→ي, ؤ→و, ئ→ي, diacritics and tatweel
/// removed) so spelling variants share one token. Dates, times and numbers stay intact as single tokens.
/// Unknown words are decomposed into in-vocabulary character pieces — never into invented ids such as
/// <c>w12345</c> — and decoding is the exact inverse of encoding for in-vocabulary text.
/// Word-initial pieces carry the SentencePiece-style "▁" marker so decoding can restore spaces.
/// </summary>
public sealed partial class VocabularyTokenizer
{
    public const long PadId = 0, UnkId = 1;
    private const string WordStart = "▁"; // U+2581

    private readonly Dictionary<string, long> _toId = new(StringComparer.Ordinal);
    private readonly List<string> _toToken = ["<pad>", "<unk>"];

    public bool IsTrained => _toToken.Count > 2;
    public int Count => _toToken.Count;

    private static readonly Regex TokenRegex = TokenPattern();

    [GeneratedRegex(@"(?<date>\d{4}[-/]\d{1,2}[-/]\d{1,2}(?:[ T]\d{1,2}:\d{2}(?::\d{2})?)?|\d{1,2}:\d{2}(?::\d{2})?)|(?<num>\d+(?:[.,]\d+)?)|(?<word>[\p{L}\p{M}]+(?:['’ʼ][\p{L}\p{M}]+)*)|(?<punct>[^\s\p{L}\p{M}\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    /// <summary>NFKC + Arabic normalization shared by training and encoding (idempotent).</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var s = text.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch == 'ـ') continue; // tatweel
            if (ch is >= 'ً' and <= 'ٟ') continue; // Arabic vowel marks
            if (ch == 'ٰ') continue; // superscript alef
            sb.Append(ch switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                'ؤ' => 'و',
                'ئ' => 'ي',
                _ => ch
            });
        }
        return sb.ToString().ToLowerInvariant();
    }

    /// <summary>Normalized tokens as (text, wordish). Dates/times/numbers/words are wordish; punctuation is not.</summary>
    internal static IReadOnlyList<(string Text, bool Wordish)> Segment(string? text)
    {
        var result = new List<(string, bool)>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (Match m in TokenRegex.Matches(Normalize(text)))
            result.Add((m.Value, !m.Groups["punct"].Success));
        return result;
    }

    /// <summary>Builds the vocabulary from a corpus: most frequent wordish tokens first, then every character piece (for decomposition).</summary>
    public void Train(IEnumerable<string> corpus, int maxTokens = 32000)
    {
        var texts = corpus.ToList(); // materialize once: the corpus is segmented in two passes below
        _toId.Clear();
        _toToken.Clear();
        _toToken.AddRange(["<pad>", "<unk>"]);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var chars = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var text in texts)
            foreach (var (token, wordish) in Segment(text))
            {
                if (!wordish) continue;
                counts[token] = counts.GetValueOrDefault(token) + 1;
                foreach (var ch in token) chars.Add(ch.ToString());
            }
        void Add(string piece)
        {
            if (_toToken.Count >= maxTokens || _toId.ContainsKey(piece)) return;
            _toId[piece] = _toToken.Count;
            _toToken.Add(piece);
        }
        foreach (var kv in counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)) Add(WordStart + kv.Key);
        foreach (var token in counts.Keys)
            for (var i = 0; i < token.Length; i++)
                Add(i == 0 ? WordStart + token[i] : token[i].ToString());
        foreach (var ch in chars) { Add(WordStart + ch); Add(ch); }
        // Single-character punctuation seen in the corpus stays representable too.
        foreach (var text in texts)
            foreach (var (token, wordish) in Segment(text))
                if (!wordish && token.Length == 1) Add(token);
    }

    public long[] Encode(string? text)
    {
        if (!IsTrained) return [];
        var ids = new List<long>();
        foreach (var (token, wordish) in Segment(text))
        {
            if (!wordish)
            {
                if (_toId.TryGetValue(token, out var pid)) ids.Add(pid);
                continue; // unseen punctuation is dropped, never invented
            }
            if (_toId.TryGetValue(WordStart + token, out var wid)) { ids.Add(wid); continue; }
            // Unknown word: decompose into in-vocabulary character pieces (first char word-initial).
            for (var i = 0; i < token.Length; i++)
            {
                var piece = i == 0 ? WordStart + token[i] : token[i].ToString();
                if (_toId.TryGetValue(piece, out var cid)) ids.Add(cid);
            }
        }
        return ids.ToArray();
    }

    public string Decode(IEnumerable<long> ids)
    {
        var sb = new StringBuilder();
        foreach (var id in ids)
        {
            if (id is PadId or UnkId || id < 0 || id >= _toToken.Count) continue;
            var piece = _toToken[(int)id];
            if (piece.StartsWith(WordStart, StringComparison.Ordinal)) sb.Append(' ').Append(piece[1..]);
            else sb.Append(piece);
        }
        return sb.ToString().Trim();
    }

    public void Save(string path)
    {
        var json = JsonSerializer.Serialize(new VocabFile { Tokens = _toToken });
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, json);
    }

    public static VocabularyTokenizer Load(string path)
    {
        var file = JsonSerializer.Deserialize<VocabFile>(File.ReadAllText(path))
            ?? throw new InvalidDataException("ملف مفردات غير صالح.");
        // Structural validation: a malformed file must never silently shift token ids.
        if (file.Tokens.Count < 2 || file.Tokens[0] != "<pad>" || file.Tokens[1] != "<unk>" ||
            file.Tokens.Any(string.IsNullOrEmpty) || file.Tokens.Distinct(StringComparer.Ordinal).Count() != file.Tokens.Count)
            throw new InvalidDataException("ملف مفردات غير صالح: بنية غير متوقعة.");
        var tokenizer = new VocabularyTokenizer();
        tokenizer._toToken.Clear();
        tokenizer._toId.Clear();
        tokenizer._toToken.AddRange(file.Tokens);
        for (var i = 0; i < file.Tokens.Count; i++) tokenizer._toId[file.Tokens[i]] = i;
        return tokenizer;
    }

    private sealed class VocabFile
    {
        public int Version { get; set; } = 1;
        public List<string> Tokens { get; set; } = [];
    }
}
