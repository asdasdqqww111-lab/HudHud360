using System.Text;
using System.Text.RegularExpressions;

namespace HudHud360.AI;

/// <summary>
/// Tokenizer (component 4) — lightweight, dependency-free token estimation.
/// Uses a conservative heuristic: Arabic/CJK chars ~1 token, latin words ~1.3 tokens.
/// Sufficient for context budgeting and chunking without loading a model tokenizer.
/// </summary>
public sealed partial class Tokenizer
{
    private static readonly Regex LatinWord = LatinWordRegex();
    private static readonly Regex ArabicChar = ArabicCharRegex();

    [GeneratedRegex(@"[A-Za-z0-9_]+")]
    private static partial Regex LatinWordRegex();

    [GeneratedRegex(@"[؀-ۿ]")]
    private static partial Regex ArabicCharRegex();

    public int Count(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int tokens = 0;
        tokens += LatinWord.Matches(text).Count * 2;   // ~1.3/word rounded up to be safe
        tokens += ArabicChar.Matches(text).Count;       // Arabic ~1 token/char
        tokens += text.Length / 8;                       // punctuation/whitespace allowance
        return Math.Max(1, tokens);
    }

    /// <summary>Chunks text into pieces no larger than <paramref name="maxTokens"/> tokens, on sentence/paragraph breaks.</summary>
    public IReadOnlyList<string> Chunk(string text, int maxTokens)
    {
        var chunks = new List<string>();
        if (string.IsNullOrEmpty(text)) return chunks;
        var paragraphs = text.Split('\n');
        var current = new StringBuilder();
        int currentTokens = 0;

        foreach (var para in paragraphs)
        {
            int paraTokens = Count(para);
            if (paraTokens > maxTokens)
            {
                // flush current, then split the long paragraph on sentences
                if (currentTokens > 0) { chunks.Add(current.ToString().Trim()); current.Clear(); currentTokens = 0; }
                foreach (var sentence in SplitSentences(para))
                {
                    int sTokens = Count(sentence);
                    if (sTokens > maxTokens)
                    {
                        // hard-split by character count as last resort
                        for (int i = 0; i < sentence.Length; i += maxTokens)
                            chunks.Add(sentence.Substring(i, Math.Min(maxTokens, sentence.Length - i)));
                    }
                    else if (currentTokens + sTokens > maxTokens)
                    {
                        chunks.Add(current.ToString().Trim()); current.Clear(); currentTokens = 0;
                        current.Append(sentence).Append(' '); currentTokens += sTokens + 1;
                    }
                    else
                    {
                        current.Append(sentence).Append(' '); currentTokens += sTokens + 1;
                    }
                }
            }
            else if (currentTokens + paraTokens + 1 > maxTokens)
            {
                chunks.Add(current.ToString().Trim()); current.Clear(); currentTokens = 0;
                current.Append(para).Append(' '); currentTokens += paraTokens + 1;
            }
            else
            {
                current.Append(para).Append(' '); currentTokens += paraTokens + 1;
            }
        }
        if (currentTokens > 0) chunks.Add(current.ToString().Trim());
        return chunks.Where(c => c.Length > 0).ToList();
    }

    private static IEnumerable<string> SplitSentences(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text)
        {
            sb.Append(ch);
            if (ch is '.' or '!' or '؟')
            {
                yield return sb.ToString();
                sb.Clear();
            }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }
}
