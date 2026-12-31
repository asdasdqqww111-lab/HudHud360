using HudHud360.Core.Common;

namespace HudHud360.Engines.Operations;

/// <summary>Per-system studio preferences persisted under {Root}/Layouts/operations-studio.json. Loading never throws; a corrupt file falls back to defaults (and is left untouched until the next save).</summary>
public sealed class OperationStudioPreferences
{
    /// <summary>false = simple guided mode (home first), true = advanced flow editor.</summary>
    public bool AdvancedMode { get; set; }
    /// <summary>Debounced auto-save of the design while editing in the studio.</summary>
    public bool AutoSave { get; set; } = true;
    /// <summary>Font scale for the simplified panels and home (0.85–1.4).</summary>
    public double FontScale { get; set; } = 1.0;
    /// <summary>Default flow canvas zoom (0.12–2.5).</summary>
    public double FlowZoom { get; set; } = 1.0;
    public bool ShowHints { get; set; } = true;
    public string? LastOperationId { get; set; }
    public string? LastHomeView { get; set; }
    public List<string> CompletedLessons { get; set; } = [];
    public Dictionary<string, int> LessonSteps { get; set; } = [];

    public static string FilePath(string root) => Path.Combine(root, "Layouts", "operations-studio.json");

    public static OperationStudioPreferences Load(string root)
    {
        try
        {
            var path = FilePath(root);
            if (!File.Exists(path)) return new OperationStudioPreferences();
            var prefs = Json.Deserialize<OperationStudioPreferences>(File.ReadAllText(path));
            prefs.FontScale = Math.Clamp(prefs.FontScale <= 0 ? 1.0 : prefs.FontScale, 0.85, 1.4);
            prefs.FlowZoom = Math.Clamp(prefs.FlowZoom <= 0 ? 1.0 : prefs.FlowZoom, 0.12, 2.5);
            prefs.CompletedLessons ??= [];
            prefs.LessonSteps ??= [];
            return prefs;
        }
        catch (Exception) { return new OperationStudioPreferences(); }
    }

    public void Save(string root)
    {
        try
        {
            var path = FilePath(root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, Json.Serialize(this));
            File.Move(tmp, path, true);
        }
        catch (Exception) { /* Preferences are best-effort convenience; failing to persist them must never break editing. */ }
    }
}
