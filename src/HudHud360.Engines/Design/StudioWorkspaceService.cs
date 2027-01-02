using System.Collections.ObjectModel;

namespace HudHud360.Engines.Design;

/// <summary>
/// One open designer surface inside the multi-tab Studio workspace (Phase 3). Implementations are thin
/// adapters over existing studio sections; the workspace itself is UI-free so its contract is unit-tested
/// with fakes. <see cref="IsDirty"/> is the adapter's own unsaved-work signal — closing a dirty document
/// raises the service's CloseRequested event and only proceeds after an explicit discard confirmation.
/// </summary>
public interface IStudioDocument
{
    string TabId { get; }
    string Title { get; }
    string IconKey { get; }
    string DocumentType { get; }
    /// <summary>Stable identity for de-duplication (same EntityKey always activates the open tab).</summary>
    string EntityKey { get; }
    bool IsDirty { get; }
    bool CanClose { get; }
    Task<bool> SaveAsync();
    void Discard();
    void Focus();
}

/// <summary>
/// Multi-tab workspace state (Phase 3): open-or-activate by EntityKey (never a duplicate tab), pinning,
/// close-others/close-all honoring pins and dirty prompts, Ctrl+Tab cycling, and per-tab view-state
/// storage so scroll/selection/zoom survive tab switches. UI (TabControl in StudioWindow) binds to this
/// service; all policy decisions live here and are unit-tested.
/// </summary>
public sealed class StudioWorkspaceService
{
    private readonly HashSet<string> _pinned = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object?> _viewStates = new(StringComparer.Ordinal);

    public ObservableCollection<IStudioDocument> OpenTabs { get; } = [];
    public IStudioDocument? ActiveTab { get; private set; }

    /// <summary>Raised when a dirty document is asked to close: the UI shows حفظ | تجاهل | إلغاء and then
    /// calls <see cref="CloseConfirmed"/> or the document's own SaveAsync + Close.</summary>
    public event Action<IStudioDocument>? CloseRequested;
    public event Action? TabsChanged;
    public event Action? ActiveTabChanged;

    /// <summary>Opens a document by EntityKey, or activates the already-open one (never duplicates).</summary>
    public IStudioDocument OpenOrActivate(Func<IStudioDocument> create, string entityKey)
    {
        var existing = OpenTabs.FirstOrDefault(d => string.Equals(d.EntityKey, entityKey, StringComparison.Ordinal));
        if (existing is not null)
        {
            Activate(existing);
            return existing;
        }
        var doc = create();
        OpenTabs.Add(doc);
        TabsChanged?.Invoke();
        Activate(doc);
        return doc;
    }

    public void Activate(IStudioDocument doc)
    {
        if (!OpenTabs.Contains(doc)) return;
        if (ReferenceEquals(ActiveTab, doc)) { doc.Focus(); return; }
        ActiveTab = doc;
        ActiveTabChanged?.Invoke();
        doc.Focus();
    }

    public bool IsPinned(IStudioDocument doc) => _pinned.Contains(doc.TabId);
    public void SetPinned(IStudioDocument doc, bool pinned = true)
    {
        if (pinned) _pinned.Add(doc.TabId); else _pinned.Remove(doc.TabId);
        TabsChanged?.Invoke();
    }

    /// <summary>Attempts a polite close: dirty documents raise <see cref="CloseRequested"/> and stay open.</summary>
    public bool TryClose(IStudioDocument doc)
    {
        if (!OpenTabs.Contains(doc) || !doc.CanClose) return false;
        if (doc.IsDirty) { CloseRequested?.Invoke(doc); return false; }
        return CloseInternal(doc);
    }

    /// <summary>Closes after the user explicitly confirmed discarding unsaved work (discard runs first).</summary>
    public bool CloseConfirmed(IStudioDocument doc)
    {
        if (!OpenTabs.Contains(doc) || !doc.CanClose) return false;
        if (doc.IsDirty) doc.Discard();
        return CloseInternal(doc);
    }

    /// <summary>Closes every tab except <paramref name="keep"/> (pinned tabs always survive).
    /// Dirty tabs are prompted individually and skipped when not discarded. Returns the closed count.</summary>
    public int CloseOthers(IStudioDocument keep)
    {
        var closed = 0;
        foreach (var doc in OpenTabs.Where(d => !ReferenceEquals(d, keep) && !IsPinned(d)).ToList())
            if (TryClose(doc)) closed++;
        return closed;
    }

    /// <summary>Closes all non-pinned tabs (dirty ones prompt and are skipped). Returns the closed count.</summary>
    public int CloseAll()
    {
        var closed = 0;
        foreach (var doc in OpenTabs.Where(d => !IsPinned(d)).ToList())
            if (TryClose(doc)) closed++;
        return closed;
    }

    private bool CloseInternal(IStudioDocument doc)
    {
        var index = OpenTabs.IndexOf(doc);
        OpenTabs.Remove(doc);
        _pinned.Remove(doc.TabId);
        _viewStates.Remove(doc.TabId);
        if (ReferenceEquals(ActiveTab, doc))
        {
            ActiveTab = OpenTabs.Count == 0 ? null : OpenTabs[Math.Clamp(index, 0, OpenTabs.Count - 1)];
            ActiveTabChanged?.Invoke();
            ActiveTab?.Focus();
        }
        TabsChanged?.Invoke();
        return true;
    }

    /// <summary>Ctrl+Tab: activates the next tab (wrapping). Returns the newly active tab.</summary>
    public IStudioDocument? MoveNext() => Move(1);
    /// <summary>Ctrl+Shift+Tab: activates the previous tab (wrapping).</summary>
    public IStudioDocument? MovePrevious() => Move(-1);

    private IStudioDocument? Move(int delta)
    {
        if (OpenTabs.Count == 0) return null;
        var index = ActiveTab is null ? -1 : OpenTabs.IndexOf(ActiveTab);
        var next = OpenTabs[(index + delta + OpenTabs.Count) % OpenTabs.Count];
        Activate(next);
        return next;
    }

    /// <summary>Persists opaque per-tab UI state (scroll offset, selection, zoom…) across switches.</summary>
    public void SaveViewState(string tabId, object? state) => _viewStates[tabId] = state;
    public object? GetViewState(string tabId) => _viewStates.TryGetValue(tabId, out var s) ? s : null;
}
