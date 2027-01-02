using System.IO;
using HudHud360.Core.Localization;

namespace HudHud360.App.CommandPalette;

/// <summary>One executable row in the Command Palette (Phase 2). Score is computed by ArabicSearchNormalizer.</summary>
public sealed record CommandPaletteItem(
    string Id,
    string Title,
    string? Subtitle,
    string Category,
    string? ShortcutText,
    string? IconKey,
    double Score,
    Func<CancellationToken, Task> ExecuteAsync);

/// <summary>A source of palette items. Providers must honour the cancellation token (debounced typing).</summary>
public interface ICommandPaletteProvider
{
    /// <summary>Display category header for this provider's rows.</summary>
    string Category { get; }
    /// <summary>Ordering weight between providers (lower shows earlier on tied scores).</summary>
    int Priority { get; }
    /// <summary>Returns matching items for the normalized query (max 8 per category by contract).</summary>
    Task<IReadOnlyList<CommandPaletteItem>> SearchAsync(string normalizedQuery, CancellationToken ct);
}

/// <summary>Palette category names (single glossary spellings).</summary>
public static class PaletteCategories
{
    public const string Screens = "شاشات";
    public const string Actions = "أوامر";
    public const string Studio = "أقسام الاستوديو";
    public const string RecentRecords = "سجلات حديثة";
}

/// <summary>
/// Recent-command store (max 6, local only): %LocalAppData%\HudHud360\CommandPalette\recent.json.
/// Powers the palette's smart empty state ("آخر الأوامر المستخدمة"). Titles are stored for display;
/// execution always re-resolves the provider item by Id at open time, so a stale entry degrades to a
/// plain label instead of a broken action.
/// </summary>
public static class CommandPaletteRecent
{
    public const int MaxEntries = 6;
    private static readonly object Gate = new();

    public sealed record Entry(string Id, string Title, string Category, DateTimeOffset At);

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HudHud360", "CommandPalette", "recent.json");

    public static IReadOnlyList<Entry> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];
            var list = HudHud360.Core.Common.Json.Deserialize<List<Entry>>(File.ReadAllText(FilePath));
            return list.Take(MaxEntries).ToList();
        }
        catch (Exception) { return []; }
    }

    public static void Record(string id, string title, string category)
    {
        lock (Gate)
        {
            try
            {
                var entries = Load().Where(e => e.Id != id).ToList();
                entries.Insert(0, new Entry(id, title, category, DateTimeOffset.Now));
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, HudHud360.Core.Common.Json.Serialize(entries.Take(MaxEntries).ToList()));
            }
            catch (Exception) { /* recents are a convenience, never block the action */ }
        }
    }

    /// <summary>Scores a candidate title against the raw query with the shared Arabic normalizer.</summary>
    public static double ScoreFor(string? query, string? title) => ArabicSearchNormalizer.Score(query, title);
}

/// <summary>
/// Provider over a fixed item snapshot (studio sections, platform actions): empty query returns the
/// browse list (for recents resolution), otherwise normalizer-scored top 8.
/// </summary>
public sealed class StaticPaletteProvider(string category, int priority, IReadOnlyList<CommandPaletteItem> items) : ICommandPaletteProvider
{
    public string Category { get; } = category;
    public int Priority { get; } = priority;

    public Task<IReadOnlyList<CommandPaletteItem>> SearchAsync(string normalizedQuery, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(normalizedQuery))
            return Task.FromResult<IReadOnlyList<CommandPaletteItem>>(items);
        var scored = ArabicSearchNormalizer.TopMatches(items, i => i.Title, normalizedQuery, 8)
            .Select(t => t.Item with { Score = t.Score })
            .ToList();
        return Task.FromResult<IReadOnlyList<CommandPaletteItem>>(scored);
    }
}
