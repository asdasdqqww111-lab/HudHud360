using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HudHud360.Core.Localization;

namespace HudHud360.App.Controls;

/// <summary>One selectable lookup row (record id + display title).</summary>
public sealed record LookupEntry(long Id, string Title);

/// <summary>
/// LookupComboBox (Phase 2): editable combo with instant Arabic-aware filtering
/// (<see cref="ArabicSearchNormalizer"/> — "مدرسه" finds "المدرسة"), a pinned
/// "+ إضافة &lt;كيان&gt; جديد..." row (only when <see cref="CanAddNew"/>), and keyboard access:
/// F2 opens the selected card, F3 opens advanced search, Alt+↓ opens the list.
/// The host owns data loading and the add-new flow (opens the add form, then calls
/// <see cref="SetEntries"/> + <see cref="SelectedId"/> to auto-select the new record).
/// </summary>
public sealed class LookupComboBox : ComboBox
{
    private const long AddNewSentinel = long.MinValue;

    private IReadOnlyList<LookupEntry> _all = [];
    private bool _syncing;
    private long? _selectedId;

    /// <summary>Raised when the user picks (or clears) a record.</summary>
    public event Action<long?>? ValueChanged;
    /// <summary>Raised when the pinned "+ إضافة جديد" row is chosen; host opens the add form.</summary>
    public event Action? AddNewRequested;
    /// <summary>Raised on F2 (open the selected record's card).</summary>
    public event Action? OpenRequested;
    /// <summary>Raised on F3 (advanced search / record picker).</summary>
    public event Action? AdvancedSearchRequested;

    /// <summary>Whether the pinned add-new row is shown (host checks Add permission).</summary>
    public bool CanAddNew { get; set; }
    /// <summary>Entity name used in the pinned row text: "+ إضافة {EntityName} جديد...".</summary>
    public string EntityName { get; set; } = "سجل";
    /// <summary>When false, a "— بدون —" clear row is offered; when true the field is required.</summary>
    public bool IsRequired { get; set; }

    public LookupComboBox()
    {
        IsEditable = true;
        MinWidth = 160;
        ToolTip = "اختيار سريع — اكتب للفلترة الفورية، F2 لفتح البطاقة، F3 للبحث المتقدم، Alt+↓ للقائمة";

        // NOTE: WPF ComboBox has no TextChanged event — filtering hooks the template's editable
        // TextBox in OnApplyTemplate below.
        SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            if (SelectedItem is ComboBoxItem { Tag: null } && !IsRequired)
            {
                _selectedId = null;
                _syncing = true;
                try { Text = ""; }
                finally { _syncing = false; }
                ValueChanged?.Invoke(null);
                return;
            }
            if (SelectedItem is ComboBoxItem { Tag: long tag })
            {
                if (tag == AddNewSentinel)
                {
                    // Revert the text to the current selection, then let the host open the add form.
                    _syncing = true;
                    try { Text = TitleOf(_selectedId) ?? ""; ApplyFilter(""); SyncSelectionToId(); }
                    finally { _syncing = false; }
                    AddNewRequested?.Invoke();
                    return;
                }
                _selectedId = tag;
                _syncing = true;
                try { Text = TitleOf(tag) ?? Text; }
                finally { _syncing = false; }
                ValueChanged?.Invoke(tag);
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F2) { OpenRequested?.Invoke(); e.Handled = true; }
            else if (e.Key == Key.F3) { AdvancedSearchRequested?.Invoke(); e.Handled = true; }
            else if (e.Key == Key.Down && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                ApplyFilter(_syncing ? "" : Text);
                IsDropDownOpen = true;
                e.Handled = true;
            }
        };
        // Losing focus with un-picked filter text restores the selected title (no phantom values).
        LostFocus += (_, _) =>
        {
            if (_syncing) return;
            _syncing = true;
            try { Text = TitleOf(_selectedId) ?? ""; ApplyFilter(""); SyncSelectionToId(); }
            finally { _syncing = false; }
        };
    }

    /// <summary>Current record id (null = no selection / cleared).</summary>
    public long? SelectedId
    {
        get => _selectedId;
        set
        {
            _selectedId = value;
            _syncing = true;
            try
            {
                ApplyFilter("");
                Text = TitleOf(value) ?? "";
                SyncSelectionToId();
            }
            finally { _syncing = false; }
            ValueChanged?.Invoke(value);
        }
    }

    /// <summary>Replaces the row source (call after loading or after an add-new save).</summary>
    public void SetEntries(IReadOnlyList<LookupEntry> entries, long? selectedId = null)
    {
        _all = entries;
        _syncing = true;
        try
        {
            _selectedId = selectedId ?? entries.FirstOrDefault()?.Id;
            if (!IsRequired && selectedId is null) _selectedId = null;
            ApplyFilter("");
            Text = TitleOf(_selectedId) ?? "";
            SyncSelectionToId();
        }
        finally { _syncing = false; }
    }

    private bool _hookedTextBox;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (!_hookedTextBox && GetTemplateChild("PART_EditableTextBox") is TextBox tb)
        {
            _hookedTextBox = true;
            tb.TextChanged += (_, _) =>
            {
                if (_syncing) return;
                ApplyFilter(tb.Text);
                if (!IsDropDownOpen && _all.Count > 0) IsDropDownOpen = true;
            };
        }
    }

    private string? TitleOf(long? id) => id is null ? null : _all.FirstOrDefault(e => e.Id == id.Value)?.Title;

    private void ApplyFilter(string? query)
    {
        var keepOpen = IsDropDownOpen;
        Items.Clear();
        if (!IsRequired) Items.Add(new ComboBoxItem { Content = "— بدون —", Tag = null });
        var q = (query ?? "").Trim();
        // When the box shows the selected title itself, don't filter by it.
        if (q.Length > 0 && string.Equals(q, TitleOf(_selectedId), StringComparison.Ordinal))
            q = "";
        var rows = q.Length == 0
            ? _all
            : _all.Where(e => ArabicSearchNormalizer.Matches(q, e.Title)).ToList();
        foreach (var e in rows)
            Items.Add(new ComboBoxItem { Content = e.Title, Tag = e.Id });
        if (CanAddNew)
        {
            var addItem = new ComboBoxItem
            {
                Content = $"+ إضافة {EntityName} جديد...",
                Tag = AddNewSentinel,
                FontWeight = FontWeights.SemiBold
            };
            addItem.SetResourceReference(ForegroundProperty, "Hud.Txt.BrandText");
            Items.Add(addItem);
        }
        if (keepOpen) IsDropDownOpen = true;
    }

    private void SyncSelectionToId()
    {
        foreach (ComboBoxItem item in Items)
        {
            if (item.Tag is long tag && tag == _selectedId) { SelectedItem = item; return; }
            if (item.Tag is null && _selectedId is null) { SelectedItem = item; return; }
        }
        SelectedItem = null;
    }
}
