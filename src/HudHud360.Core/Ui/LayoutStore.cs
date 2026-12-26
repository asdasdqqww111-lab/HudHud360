using System.Text.RegularExpressions;
using HudHud360.Core.Common;
using HudHud360.Domain.Ui;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace HudHud360.Core.Ui;

/// <summary>
/// Crash-safe persistence of UI layouts (panel positions/sizes/states, named layouts). One JSON file per scope
/// ("manager", "studio-{systemId}", "runtime-{systemId}", "global") under {Root}/Layouts. Layout files contain UI state
/// only; they are separate from system databases and never read or write business data.
/// <list type="bullet">
/// <item>Writes are atomic: temp file + flush + replace, the previous file is kept as .bak.</item>
/// <item>Loading a corrupt/unreadable file falls back to the .bak, then to defaults; the bad file is preserved as .corrupt-{time}.</item>
/// <item>Every loaded layout is migrated and sanitised (<see cref="LayoutRules"/>).</item>
/// </list>
/// </summary>
public sealed partial class LayoutStore
{
    private readonly string _dir;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, LayoutFile> _cache = new(StringComparer.Ordinal);

    public const string GlobalScope = "global";

    /// <summary>Platform JSON settings plus NaN support ("unset size" is stored as NaN).</summary>
    private static readonly System.Text.Json.JsonSerializerOptions Opts = new(Json.Options) { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
    private static string Ser<T>(T v) => System.Text.Json.JsonSerializer.Serialize(v, Opts);
    private static T De<T>(string s) => System.Text.Json.JsonSerializer.Deserialize<T>(s, Opts) ?? throw new HudHudException(ErrorCategory.Integrity, "ملف تخطيط فارغ أو غير صالح.");

    public LayoutStore(string directory, ILogger? log = null)
    {
        _dir = directory;
        _log = log ?? NullLogger.Instance;
        Directory.CreateDirectory(_dir);
    }

    /// <summary>Last load problems per scope (shown once to the user, also logged).</summary>
    public Dictionary<string, List<string>> Problems { get; } = new(StringComparer.Ordinal);

    [GeneratedRegex(@"[^A-Za-z0-9_\-\.]")]
    private static partial Regex UnsafeChars();

    public static string SafeScope(string scope)
    {
        var s = UnsafeChars().Replace(scope ?? "", "_");
        return string.IsNullOrEmpty(s) ? GlobalScope : s.Length > 100 ? s[..100] : s;
    }

    public string PathOf(string scope) => Path.Combine(_dir, SafeScope(scope) + ".layout.json");

    /// <summary>Loads (or returns cached) the layout file of a scope. Never throws for bad files: it recovers and records the problem.</summary>
    public LayoutFile Load(string scope)
    {
        scope = SafeScope(scope);
        lock (_gate)
        {
            if (_cache.TryGetValue(scope, out var cached)) return cached;
            var problems = new List<string>();
            var file = TryRead(PathOf(scope), problems) ?? TryRead(PathOf(scope) + ".bak", problems, isBackup: true) ?? new LayoutFile();
            file.Scope = scope;
            file.Current ??= new UiLayout();
            file.Named ??= new(StringComparer.Ordinal);
            file.Named = new Dictionary<string, UiLayout>(file.Named.Where(n => n.Value is not null), StringComparer.Ordinal);
            foreach (var l in file.Named.Values.Append(file.Current))
            {
                LayoutRules.Migrate(l);
                problems.AddRange(LayoutRules.Sanitize(l));
            }
            if (string.IsNullOrWhiteSpace(file.ActiveName)) file.ActiveName = file.Current.Name;
            file.Version = UiLayout.CurrentVersion;
            if (problems.Count > 0)
            {
                Problems[scope] = problems;
                _log.LogWarning("Layout {Scope}: {Problems}", scope, string.Join("; ", problems));
            }
            _cache[scope] = file;
            return file;
        }
    }

    private LayoutFile? TryRead(string path, List<string> problems, bool isBackup = false)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var text = File.ReadAllText(path);
            var f = De<LayoutFile>(text);
            if (isBackup) problems.Add("استُعيد آخر تخطيط سليم من النسخة الاحتياطية.");
            return f;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or HudHudException or NotSupportedException or InvalidOperationException)
        {
            problems.Add((isBackup ? "النسخة الاحتياطية للتخطيط تالفة: " : "ملف التخطيط تالف: ") + ex.Message);
            _log.LogWarning(ex, "Unreadable layout file {Path}", path);
            try { File.Copy(path, path + $".corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", overwrite: true); }
            catch (Exception copyEx) when (copyEx is IOException or UnauthorizedAccessException) { _log.LogWarning(copyEx, "Could not keep a copy of the corrupt layout {Path}", path); }
            return null;
        }
    }

    /// <summary>Atomically writes a scope file (temp + replace, previous version kept as .bak).</summary>
    public void Save(string scope)
    {
        scope = SafeScope(scope);
        LayoutFile file;
        lock (_gate) { if (!_cache.TryGetValue(scope, out file!)) return; }
        string json;
        lock (_gate) { file.Current.UpdatedUtc = DateTime.UtcNow; json = Ser(file); }
        var path = PathOf(scope);
        var tmp = path + ".tmp";
        lock (_gate)
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
            {
                w.Write(json);
                w.Flush();
                fs.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
            else File.Move(tmp, path);
        }
    }

    /// <summary>The effective layout of a scope = its current layout with global defaults underneath.</summary>
    public UiLayout Effective(string scope)
    {
        var f = Load(scope);
        return SafeScope(scope) == GlobalScope ? f.Current : LayoutRules.Merge(f.Current, Load(GlobalScope).Current);
    }

    public PanelState? GetPanel(string scope, string key) { lock (_gate) return Load(scope).Current.Panels.GetValueOrDefault(key)?.Clone(); }

    public void SetPanel(string scope, PanelState state)
    {
        var f = Load(scope);
        lock (_gate) f.Current.Panels[state.Id] = state.Clone();
    }

    public double? GetValue(string scope, string key) { lock (_gate) return Load(scope).Current.Values.TryGetValue(key, out var v) ? v : null; }

    public void SetValue(string scope, string key, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return;
        var f = Load(scope);
        lock (_gate) f.Current.Values[key] = value;
    }

    /// <summary>Removes the stored state of every panel/value of a host (e.g. "studio.screens") - "reset layout of this screen".</summary>
    public int ResetHost(string scope, string host)
    {
        var f = Load(scope);
        lock (_gate)
        {
            var keys = f.Current.Panels.Keys.Where(k => LayoutRules.HostOf(k) == host).ToList();
            foreach (var k in keys) f.Current.Panels.Remove(k);
            var vals = f.Current.Values.Keys.Where(k => LayoutRules.HostOf(k) == host).ToList();
            foreach (var k in vals) f.Current.Values.Remove(k);
            return keys.Count + vals.Count;
        }
    }

    /// <summary>Resets the whole scope to defaults. Named layouts are kept (they are the user's own saved copies).</summary>
    public void ResetAll(string scope)
    {
        var f = Load(scope);
        lock (_gate) { f.Current = new UiLayout { Name = f.ActiveName }; }
    }

    // ---------------- named layouts ----------------
    public IReadOnlyList<string> Names(string scope) { lock (_gate) return Load(scope).Named.Keys.OrderBy(k => k, StringComparer.CurrentCulture).ToList(); }

    public string ActiveName(string scope) => Load(scope).ActiveName;

    /// <summary>Saves the current layout under a name (overwrites only when <paramref name="overwrite"/> is true).</summary>
    public void SaveAs(string scope, string name, bool overwrite = false)
    {
        name = LayoutRules.ValidateName(name);
        var f = Load(scope);
        lock (_gate)
        {
            if (f.Named.ContainsKey(name) && !overwrite) throw new InvalidOperationException($"يوجد تخطيط باسم «{name}».");
            if (!f.Named.ContainsKey(name) && f.Named.Count >= LayoutRules.MaxNamedLayouts) throw new InvalidOperationException($"الحد الأقصى {LayoutRules.MaxNamedLayouts} تخطيطاً محفوظاً.");
            var copy = f.Current.Clone(); copy.Name = name; copy.UpdatedUtc = DateTime.UtcNow;
            f.Named[name] = copy;
            f.ActiveName = name;
        }
    }

    /// <summary>Switches to a named layout (the current state is first kept under the previously active name if that name exists).</summary>
    public void Switch(string scope, string name)
    {
        var f = Load(scope);
        lock (_gate)
        {
            if (!f.Named.TryGetValue(name, out var target)) throw new KeyNotFoundException($"لا يوجد تخطيط باسم «{name}».");
            if (f.Named.ContainsKey(f.ActiveName) && f.ActiveName != name) { var keep = f.Current.Clone(); keep.Name = f.ActiveName; f.Named[f.ActiveName] = keep; }
            f.Current = target.Clone();
            f.ActiveName = name;
        }
    }

    public void Copy(string scope, string from, string to)
    {
        to = LayoutRules.ValidateName(to);
        var f = Load(scope);
        lock (_gate)
        {
            if (!f.Named.TryGetValue(from, out var src)) throw new KeyNotFoundException($"لا يوجد تخطيط باسم «{from}».");
            if (f.Named.ContainsKey(to)) throw new InvalidOperationException($"يوجد تخطيط باسم «{to}».");
            var c = src.Clone(); c.Name = to; f.Named[to] = c;
        }
    }

    public void Rename(string scope, string from, string to)
    {
        to = LayoutRules.ValidateName(to);
        var f = Load(scope);
        lock (_gate)
        {
            if (!f.Named.Remove(from, out var src)) throw new KeyNotFoundException($"لا يوجد تخطيط باسم «{from}».");
            if (f.Named.ContainsKey(to)) { f.Named[from] = src; throw new InvalidOperationException($"يوجد تخطيط باسم «{to}»."); }
            src.Name = to; f.Named[to] = src;
            if (f.ActiveName == from) f.ActiveName = to;
        }
    }

    /// <summary>Deletes a named layout (the UI asks for confirmation first). The current on-screen layout is not changed.</summary>
    public bool Delete(string scope, string name)
    {
        var f = Load(scope);
        lock (_gate) return f.Named.Remove(name);
    }

    /// <summary>Exports one named layout (or the current one when <paramref name="name"/> is null) to a JSON file.</summary>
    public void Export(string scope, string? name, string path)
    {
        var f = Load(scope);
        UiLayout l;
        lock (_gate) l = name is null ? f.Current.Clone() : f.Named.TryGetValue(name, out var n) ? n.Clone() : throw new KeyNotFoundException(name);
        File.WriteAllText(path, Ser(l), new System.Text.UTF8Encoding(false));
    }

    /// <summary>Imports a layout file as a new named layout. It is validated and sanitised; an invalid file throws and changes nothing.</summary>
    public string Import(string scope, string path, string? name = null)
    {
        var info = new FileInfo(path);
        if (info.Length > 2 * 1024 * 1024) throw new InvalidOperationException("ملف التخطيط أكبر من الحد المسموح (2 م.ب).");
        UiLayout l;
        try { l = De<UiLayout>(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or HudHudException or NotSupportedException) { throw new InvalidOperationException("الملف ليس ملف تخطيط صالحاً: " + ex.Message, ex); }
        LayoutRules.Migrate(l);
        LayoutRules.Sanitize(l);
        var f = Load(scope);
        lock (_gate)
        {
            var baseName = LayoutRules.ValidateName(name ?? l.Name);
            var final = baseName; var i = 2;
            while (f.Named.ContainsKey(final)) final = $"{baseName} ({i++})";
            l.Name = final; f.Named[final] = l;
            return final;
        }
    }

    /// <summary>Drops the in-memory copy (tests / after a restore).</summary>
    public void Forget(string scope) { lock (_gate) _cache.Remove(SafeScope(scope)); }
}
