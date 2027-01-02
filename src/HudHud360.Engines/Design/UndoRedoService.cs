namespace HudHud360.Engines.Design;

/// <summary>
/// One named, reversible step in a designer's history (Phase 3). Actions are already applied when pushed;
/// <see cref="Execute"/> re-applies (redo) and <see cref="Undo"/> reverts. Descriptions are Arabic UI text
/// shown in tooltips and the history dropdown — never identifiers.
/// </summary>
public interface IUndoableAction
{
    /// <summary>Arabic description shown to the user (e.g. «تحريك بطاقة سندات الوارد»).</summary>
    string DescriptionAr { get; }
    /// <summary>When the action happened (drives the 400ms merge window).</summary>
    DateTime Timestamp { get; }
    /// <summary>History bucket (e.g. screen designer, relation studio, data editor); capped independently.</summary>
    string Scope { get; }
    void Execute();
    void Undo();
    /// <summary>True when this action and <paramref name="other"/> are the same user gesture split in two
    /// (e.g. successive drag-move notifications for one card).</summary>
    bool CanMergeWith(IUndoableAction other);
    /// <summary>Returns the merged action (earliest before-state, latest after-state) or null when not mergeable.</summary>
    IUndoableAction? TryMergeWith(IUndoableAction next) => null;
}

/// <summary>
/// Named, bounded undo/redo (Phase 3): at most <see cref="MaxPerScope"/> steps per scope, consecutive
/// same-gesture actions within <see cref="MergeWindow"/> coalesce into one step, a new action clears the
/// redo stack of its scope, and <see cref="UndoTo"/> jumps straight to any history point.
/// UI-thread confined by design (designers are single-threaded); raises <see cref="Changed"/> after every
/// mutation so toolbars can refresh tooltips/captions.
/// </summary>
public sealed class UndoRedoService
{
    public const int MaxPerScope = 50;
    public static readonly TimeSpan MergeWindow = TimeSpan.FromMilliseconds(400);

    private sealed class Entry(IUndoableAction action, long seq)
    {
        public IUndoableAction Action = action;
        public long Seq = seq;
    }

    private readonly Dictionary<string, List<Entry>> _undo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Entry>> _redo = new(StringComparer.Ordinal);
    private readonly Func<DateTime> _clock;
    private long _seq;

    public event Action? Changed;

    public UndoRedoService(Func<DateTime>? clock = null) => _clock = clock ?? (() => DateTime.Now);

    private List<Entry> ListFor(Dictionary<string, List<Entry>> map, string scope)
    {
        if (!map.TryGetValue(scope, out var list)) map[scope] = list = [];
        return list;
    }

    private Entry? Top(Dictionary<string, List<Entry>> map, string scope) =>
        map.TryGetValue(scope, out var list) && list.Count > 0 ? list[^1] : null;

    /// <summary>Records an already-applied action, merging into the top step when it is the same gesture
    /// within the merge window, then clears that scope's redo stack (a new timeline begins).</summary>
    public void Push(IUndoableAction action)
    {
        var undo = ListFor(_undo, action.Scope);
        if (undo.Count > 0)
        {
            var top = undo[^1].Action;
            var withinWindow = Math.Abs((action.Timestamp - top.Timestamp).TotalMilliseconds) <= MergeWindow.TotalMilliseconds;
            if (withinWindow && top.CanMergeWith(action) && top.TryMergeWith(action) is { } merged)
            {
                undo[^1] = new Entry(merged, _seq++);
                ListFor(_redo, action.Scope).Clear();
                Changed?.Invoke();
                return;
            }
        }
        undo.Add(new Entry(action, _seq++));
        while (undo.Count > MaxPerScope) undo.RemoveAt(0);
        ListFor(_redo, action.Scope).Clear();
        Changed?.Invoke();
    }

    public bool CanUndo(string scope) => Top(_undo, scope) is not null;
    public bool CanRedo(string scope) => Top(_redo, scope) is not null;
    public IUndoableAction? PeekUndo(string scope) => Top(_undo, scope)?.Action;
    public IUndoableAction? PeekRedo(string scope) => Top(_redo, scope)?.Action;

    /// <summary>History of a scope, newest first (for the «last 10 steps» dropdown).</summary>
    public IReadOnlyList<IUndoableAction> History(string scope) =>
        _undo.TryGetValue(scope, out var list) ? list.AsEnumerable().Reverse().Select(e => e.Action).ToList() : [];

    public bool Undo(string scope)
    {
        var list = ListFor(_undo, scope);
        if (list.Count == 0) return false;
        var entry = list[^1];
        list.RemoveAt(list.Count - 1);
        entry.Action.Undo();
        ListFor(_redo, scope).Add(entry);
        Changed?.Invoke();
        return true;
    }

    public bool Redo(string scope)
    {
        var list = ListFor(_redo, scope);
        if (list.Count == 0) return false;
        var entry = list[^1];
        list.RemoveAt(list.Count - 1);
        entry.Action.Execute();
        ListFor(_undo, scope).Add(entry);
        Changed?.Invoke();
        return true;
    }

    public bool CanUndoAny => _undo.Values.Any(l => l.Count > 0);
    public bool CanRedoAny => _redo.Values.Any(l => l.Count > 0);

    public IUndoableAction? PeekUndoLatest()
    {
        IUndoableAction? best = null; var bestSeq = -1L;
        foreach (var list in _undo.Values) if (list.Count > 0 && list[^1].Seq > bestSeq) { best = list[^1].Action; bestSeq = list[^1].Seq; }
        return best;
    }

    public IUndoableAction? PeekRedoLatest()
    {
        IUndoableAction? best = null; var bestSeq = -1L;
        foreach (var list in _redo.Values) if (list.Count > 0 && list[^1].Seq > bestSeq) { best = list[^1].Action; bestSeq = list[^1].Seq; }
        return best;
    }

    /// <summary>Newest actions across all scopes (for the «last 10 steps» jump menu), newest first.</summary>
    public IReadOnlyList<IUndoableAction> RecentHistory(int max = 10) =>
        _undo.Values.SelectMany(l => l).OrderByDescending(e => e.Seq).Take(max).Select(e => e.Action).ToList();

    /// <summary>Undoes in the scope whose latest step is newest overall (single Ctrl+Z across designers).</summary>
    public bool UndoLatest()
    {
        string? best = null; var bestSeq = -1L;
        foreach (var (scope, list) in _undo)
            if (list.Count > 0 && list[^1].Seq > bestSeq) { best = scope; bestSeq = list[^1].Seq; }
        return best is not null && Undo(best);
    }

    /// <summary>Redoes in the scope whose latest redo step is newest overall.</summary>
    public bool RedoLatest()
    {
        string? best = null; var bestSeq = -1L;
        foreach (var (scope, list) in _redo)
            if (list.Count > 0 && list[^1].Seq > bestSeq) { best = scope; bestSeq = list[^1].Seq; }
        return best is not null && Redo(best);
    }

    /// <summary>Jumps back to (and including) <paramref name="target"/> by undoing newer steps first.</summary>
    public void UndoTo(string scope, IUndoableAction target)
    {
        while (Top(_undo, scope) is { } top)
        {
            var action = top.Action;
            Undo(scope);
            if (ReferenceEquals(action, target)) break;
        }
    }

    /// <summary>Clears one scope, or every scope when <paramref name="scope"/> is null (design replaced/reloaded).</summary>
    public void Clear(string? scope = null)
    {
        if (scope is null) { _undo.Clear(); _redo.Clear(); }
        else { ListFor(_undo, scope).Clear(); ListFor(_redo, scope).Clear(); }
        Changed?.Invoke();
    }
}
