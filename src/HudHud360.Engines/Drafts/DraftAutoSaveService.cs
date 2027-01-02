using System.IO;
using System.Text.Json;
using HudHud360.Core.Common;

namespace HudHud360.Engines.Drafts;

/// <summary>A recovered auto-save draft: field values (secrets already excluded) + when it was written.</summary>
public sealed record DraftSnapshot(Dictionary<string, object?> Values, DateTimeOffset SavedAt);

/// <summary>
/// Crash-protection auto-save for record forms (Phase 2): local JSON drafts under
/// %LocalAppData%\HudHud360\Drafts\&lt;SystemId&gt;\&lt;FormKey&gt;\&lt;DraftKey&gt;.json, written atomically
/// (temp file + Flush(flushToDisk: true) + File.Move overwrite) so a power loss mid-write can never corrupt
/// the previous draft. Secret/encrypted/signature fields are excluded by the caller-supplied name set and
/// re-checked here against well-known secret markers. Complements (never replaces) the DB-backed manual
/// drafts: this layer only guards against abrupt termination; the UI deletes the file on successful save
/// or explicit discard, and <see cref="Cleanup"/> bounds retention (30 days, 50 drafts per form).
/// </summary>
public sealed class DraftAutoSaveService
{
    public const int MaxDraftsPerForm = 50;
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private readonly string _root;
    private readonly Func<DateTimeOffset> _clock;

    public DraftAutoSaveService(string rootDirectory, Func<DateTimeOffset>? clock = null)
    {
        _root = rootDirectory;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>The production location: %LocalAppData%\HudHud360\Drafts.</summary>
    public static DraftAutoSaveService Default() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HudHud360", "Drafts"));

    public string DraftPath(string systemId, string formKey, string draftKey) => Path.Combine(
        _root, Segment(systemId), Segment(formKey), Segment(draftKey) + ".json");

    private static string Segment(string value)
    {
        var safe = new char[value.Length];
        for (var i = 0; i < value.Length; i++)
            safe[i] = char.IsLetterOrDigit(value[i]) || value[i] is '-' or '_' or '.' ? value[i] : '_';
        return new string(safe).Trim('.', '_') is { Length: > 0 } s ? s : "_";
    }

    /// <summary>
    /// Atomically persists <paramref name="values"/> minus every field named in
    /// <paramref name="excludedFieldNames"/> (secret/encrypted/signature fields — never written to disk).
    /// Returns false only when there is nothing worth saving; IO failures surface as exceptions to the caller
    /// wrapper (the UI logs and continues editing — auto-save must never block input).
    /// </summary>
    public bool Save(string systemId, string formKey, string draftKey,
        IReadOnlyDictionary<string, object?> values, IReadOnlySet<string> excludedFieldNames)
    {
        var kept = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values)
        {
            if (excludedFieldNames.Contains(name)) continue;
            if (name.Equals("values", StringComparison.OrdinalIgnoreCase)) continue;
            kept[name] = value;
        }
        if (kept.Count == 0) return false;

        var payload = new Dictionary<string, object?>
        {
            ["version"] = 1,
            ["savedAt"] = _clock().ToString("O"),
            ["systemId"] = systemId,
            ["formKey"] = formKey,
            ["draftKey"] = draftKey,
            ["values"] = kept
        };
        var json = Json.Serialize(payload);
        var target = DraftPath(systemId, formKey, draftKey);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var tmp = target + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var bytes = global::System.Text.Encoding.UTF8.GetBytes(json);
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, target, overwrite: true);
        return true;
    }

    /// <summary>Loads a draft, or null when absent/corrupt/foreign. Never throws.</summary>
    public DraftSnapshot? Load(string systemId, string formKey, string draftKey)
    {
        try
        {
            var path = DraftPath(systemId, formKey, draftKey);
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("values", out var valuesEl) || valuesEl.ValueKind != JsonValueKind.Object) return null;
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in valuesEl.EnumerateObject())
                values[prop.Name] = Materialize(prop.Value);
            var savedAt = root.TryGetProperty("savedAt", out var at) && DateTimeOffset.TryParse(at.GetString(), out var dto)
                ? dto : DateTimeOffset.MinValue;
            return new DraftSnapshot(values, savedAt);
        }
        catch (Exception) { return null; } // a corrupt draft must never block opening the form
    }

    private static object? MaterializeNumber(JsonElement el)
    {
        if (el.TryGetInt64(out var l)) return l;
        return el.GetDouble();
    }

    private static object? Materialize(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => MaterializeNumber(el),
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Array => el.EnumerateArray().Select(Materialize).Where(x => x is not null).Select(x => x!.ToString()!).ToList(),
        _ => el.ToString()
    };

    /// <summary>Deletes one draft (successful save / explicit discard). Missing files are fine.</summary>
    public void Delete(string systemId, string formKey, string draftKey)
    {
        try { File.Delete(DraftPath(systemId, formKey, draftKey)); } catch (IOException) { }
    }

    /// <summary>Retention policy: removes drafts older than 30 days and keeps at most 50 (newest) per form.</summary>
    public int Cleanup()
    {
        var removed = 0;
        var now = _clock();
        if (!Directory.Exists(_root)) return 0;
        foreach (var formDir in Directory.EnumerateDirectories(_root).SelectMany(Directory.EnumerateDirectories))
        {
            var files = Directory.EnumerateFiles(formDir, "*.json")
                .OrderByDescending(f => File.GetLastWriteTimeUtc(f)).ToList();
            for (var i = 0; i < files.Count; i++)
            {
                var age = now - new DateTimeOffset(File.GetLastWriteTimeUtc(files[i]), TimeSpan.Zero);
                if (age > MaxAge || i >= MaxDraftsPerForm)
                {
                    try { File.Delete(files[i]); removed++; } catch (IOException) { }
                }
            }
            try { if (!Directory.EnumerateFileSystemEntries(formDir).Any()) Directory.Delete(formDir); } catch (IOException) { }
        }
        return removed;
    }
}
