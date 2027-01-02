namespace HudHud360.Engines.Inventory;

/// <summary>
/// Barcode-scanner wedge detector (Phase 4): scanners type very fast (often &lt; 30ms between keys) and end with
/// Enter, while humans type slower and irregularly. Pure timing logic over caller-supplied timestamps —
/// the UI feeds it key/text input events and acts on <see cref="TryScan"/> completions.
/// </summary>
public sealed class BarcodeWedgeListener
{
    /// <summary>Maximum average gap between characters for a burst to count as scanner input.</summary>
    public const double MaxAverageGapMs = 50;
    /// <summary>A gap above this resets the burst (human-paced input).</summary>
    public const double ResetGapMs = 150;
    public const int MinLength = 3;

    private readonly List<char> _buffer = [];
    private long _firstAtMs, _lastAtMs;
    private int _gaps;

    /// <summary>Feeds one character at <paramref name="nowMs"/> (monotonic). Returns the scanned code when the
    /// character is the terminator (Enter/CR) closing a scanner-speed burst; otherwise null.</summary>
    public string? Feed(char ch, long nowMs)
    {
        if (ch is '\r' or '\n')
        {
            var code = _buffer.Count >= MinLength && _gaps > 0 && (nowMs - _firstAtMs) / (double)_gaps <= MaxAverageGapMs
                ? new string(_buffer.ToArray())
                : null;
            Reset();
            return code;
        }
        if (_buffer.Count == 0) { _firstAtMs = nowMs; }
        else if (nowMs - _lastAtMs > ResetGapMs) { Reset(); _firstAtMs = nowMs; }
        else _gaps++;
        _buffer.Add(ch);
        _lastAtMs = nowMs;
        return null;
    }

    /// <summary>Feeds a whole string as if typed/pasted at the given start time with per-char pacing (tests, paste paths).</summary>
    public string? FeedText(string text, long startMs, double gapMs = 10)
    {
        string? result = null;
        for (var i = 0; i < text.Length; i++)
            result = Feed(text[i], startMs + (long)(i * gapMs)) ?? result;
        return result;
    }

    public void Reset() { _buffer.Clear(); _gaps = 0; _firstAtMs = _lastAtMs = 0; }
    public int BufferedLength => _buffer.Count;
}
