using Microsoft.Extensions.Logging;
using HudHud360.Core.Validation;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Records;
using HudHud360.Engines.System;
using HudHud360.Engines.Design;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HudHud360.App.Controls;
using HudHud360.Engines.Drafts;

namespace HudHud360.App.Runtime;

/// <summary>Dynamic data-entry form generated from a FormDef (or the table when no form exists).
/// Applies field permissions and live rules; the service layer re-validates everything on save.
/// Used inside <see cref="RecordFormWindow"/> and embedded in screens (Form component).</summary>
public sealed class RecordFormPanel : DockPanel, IDraftableForm
{
    private readonly SystemSession _s;
    private readonly TableDef _t;
    private readonly FormDef? _form;
    private readonly IActionHost? _host;
    private readonly bool _embedded;
    private readonly bool _preview;
    private long? _id;
    /// <summary>Optimistic-concurrency token captured at load (Phase 4): save fails with a visible
    /// conflict dialog when another user changed the record meanwhile — never a silent overwrite.</summary>
    private long? _loadedVersion;
    private readonly Dictionary<string, FieldEditor> _editors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FrameworkElement> _rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _labels = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBlock _messages = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
    private readonly IDictionary<string, object?>? _defaults;
    private bool _dirty, _loading;
    private FormConditionState? _formConditions;
    private IReadOnlyList<string> _focusOrder = [];
    private readonly Dictionary<string, bool> _baseReadOnly = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FormFieldDef> _formFields = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FrameworkElement> _sectionBoxes = new(StringComparer.OrdinalIgnoreCase);
    private TextBlock? _financeSummary;
    // Phase 2: crash-protection drafts + document status stepper
    private readonly DraftAutoSaveService _draftAutoSave = DraftAutoSaveService.Default();
    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private DocumentStatusStepper? _stepper;
    private FieldEditor? _statusEditor;
    private Border? _restoreBar;
    private TextBlock? _restoreText;
    private TextBlock? _draftNote;
    private DraftSnapshot? _pendingDraft;
    private IReadOnlySet<string> _excludedDraftFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private bool _draftEnabled;
    private int _tabIndexCounter;
    public long? RecordId => _id;
    public TableDef Table => _t;
    public bool IsDirty => _dirty;
    /// <summary>Raised after a successful save (id, closeRequested).</summary>
    public event Action<long, bool>? Saved;
    public event Action<long>? Deleted;
    public event Action? CloseRequested;
    public event Action<string>? TitleChanged;

    public RecordFormPanel(SystemSession s, TableDef t, long? id, FormDef? form, IDictionary<string, object?>? defaults, IActionHost? host, bool embedded = false, bool preview = false)
    {
        _s = s; _t = t; _form = form; _id = id; _defaults = defaults; _host = host; _embedded = embedded; _preview = preview;
        _messages.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
        _draftTimer.Tick += (_, _) =>
        {
            _draftTimer.Stop();
            if (!_dirty || _loading || !_draftEnabled) return;
            try { if (SaveDraftSnapshot()) UpdateDraftNote(); }
            catch (Exception ex) { AppHost.Log("Drafts").LogWarning(ex, "تعذر حفظ المسودة التلقائية"); }
        };
        Build();
        LoadValues();
        // Phase 4: barcode-scanner wedge — a fast burst ending in Enter fills the code field
        // (or the first editable text field) instead of being typed character by character.
        BarcodeWedgeInput.Attach(this, code =>
        {
            var target = _editors.Values.FirstOrDefault(ed => !ed.Computed && IsCodeField(ed.Field))
                ?? _editors.Values.FirstOrDefault(ed => !ed.Computed && !ed.ReadOnly);
            if (target is null) return false;
            target.Value = code;
            try { target.Element.Focus(); } catch (Exception) { }
            Toasts.Success($"تم مسح الرمز: {code}");
            return true;
        });
    }

    /// <summary>Heuristic: a field that semantically holds an item/product code for scanner input.</summary>
    private static bool IsCodeField(HudHud360.Domain.Data.FieldDef f) =>
        f.Name.Contains("code", StringComparison.OrdinalIgnoreCase)
        || f.Name.Contains("barcode", StringComparison.OrdinalIgnoreCase)
        || f.Name.Contains("sku", StringComparison.OrdinalIgnoreCase)
        || f.DisplayName.Contains("كود", StringComparison.Ordinal)
        || f.DisplayName.Contains("باركود", StringComparison.Ordinal)
        || f.DisplayName.Contains("رمز", StringComparison.Ordinal);

    public string Caption => (_form?.ToString() is { Length: > 0 } ft ? ft : _t.DisplayName) + (_id is null ? " — إضافة" : $" — سجل رقم {_id}");

    /// <summary>Per-user preference key holding the runtime layout-template override for this table.</summary>
    public string TemplatePreferenceKey => "formtemplate:" + _t.Id;

    /// <summary>The UI-Kit template actually applied: the user's saved runtime choice wins over the designer default.</summary>
    public FormLayoutTemplate EffectiveTemplate()
    {
        try
        {
            var pref = _s.Sys.Users.GetPreference(_s.User, TemplatePreferenceKey);
            if (Enum.TryParse<FormLayoutTemplate>(pref, ignoreCase: true, out var chosen)) return chosen;
        }
        catch (Exception) { /* preferences are best-effort; the designer default always applies */ }
        return _form?.LayoutTemplate ?? FormLayoutTemplate.Classic;
    }

    /// <summary>Persists the user's template choice for this table and rebuilds the form with it.</summary>
    public void ApplyTemplate(FormLayoutTemplate template)
    {
        try { _s.Sys.Users.SetPreference(_s.User, TemplatePreferenceKey, template.ToString()); } catch (Exception) { }
        LoadRecord(_id);
    }

    /// <summary>Document-layout section: title with a short gold rule over the fields (record/letter look).</summary>
    private static Border DocumentSection(string title, UIElement content)
    {
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(Ui.Text(string.IsNullOrWhiteSpace(title) ? "القسم" : title, 16, bold: true));
        var rule = new Border { Height = 2, Width = 64, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        rule.SetResourceReference(Border.BackgroundProperty, "Hh.Primary");
        head.Children.Add(rule);
        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(content);
        var card = new Border { Child = body, Margin = new Thickness(6) };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Hh.Card");
        return card;
    }

    /// <summary>Finance-layout totals strip: live sum of the entered Money/Decimal fields (invariant grouping).</summary>
    private Border BuildFinanceStrip()
    {
        _financeSummary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        System.Windows.Automation.AutomationProperties.SetName(_financeSummary, "finance-summary");
        var body = new StackPanel();
        body.Children.Add(Ui.Text("ملخص مالي", 14, bold: true));
        body.Children.Add(_financeSummary);
        var strip = new Border { Child = body, Margin = new Thickness(6) };
        strip.SetResourceReference(FrameworkElement.StyleProperty, "Hh.CardAccent");
        RefreshFinanceSummary();
        return strip;
    }

    private void RefreshFinanceSummary()
    {
        if (_financeSummary is null) return;
        decimal total = 0;
        var count = 0;
        foreach (var ed in _editors.Values)
            if (ed.Field.Type is FieldType.Money or FieldType.Decimal && Values.TryNumber(ed.Value, out var v)) { total += v; count++; }
        _financeSummary.Text = count == 0
            ? "لا توجد قيم مالية مُدخلة بعد"
            : total.ToString("N2", System.Globalization.CultureInfo.InvariantCulture) + "  •  حقول مالية ممتلئة: " + count;
    }

    /// <summary>Switches an embedded form to another record (or a new one).</summary>
    public void LoadRecord(long? id)
    {
        _id = id;
        Children.Clear(); _editors.Clear(); _rows.Clear(); _labels.Clear(); _baseReadOnly.Clear(); _formFields.Clear(); _sectionBoxes.Clear();
        Build(); LoadValues();
        TitleChanged?.Invoke(Caption);
    }

    private IEnumerable<(FormSection Section, List<(FieldDef Field, FormFieldDef? Def)> Fields)> Layout()
    {
        if (_form is not null && _form.Sections.Count > 0)
            foreach (var sec in _form.Sections)
                yield return (sec, sec.Fields.Select(ff => (_t.Field(ff.FieldId), (FormFieldDef?)ff)).Where(x => x.Item1 is not null && !(x.Item2?.Hidden ?? false)).Select(x => (x.Item1!, x.Item2)).ToList());
        else
            yield return (new FormSection { Title = "البيانات", Columns = 2 }, _t.OrderedFields.Select(f => (f, (FormFieldDef?)null)).ToList());
    }

    private void Build()
    {
        _financeSummary = null;
        _tabIndexCounter = 0;
        _stepper = null;
        _statusEditor = null;
        var canEdit = _id is null ? _s.User.Can(_t.Id, TablePermission.Add) : _s.User.Can(_t.Id, TablePermission.Edit);
        var template = EffectiveTemplate();
        var compact = template == FormLayoutTemplate.CompactEntry || _form?.Density == FormDensity.Compact;
        var body = new StackPanel { Margin = compact ? new Thickness(12, 6, 12, 6) : new Thickness(16, 10, 16, 10) };
        if (_form?.Background is { Length: > 0 } bg)
        {
            try { body.Background = bg.StartsWith('#') ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(bg)) : (Brush)FindResource(bg); }
            catch (Exception) { /* an invalid background is ignored, never blocks the form */ }
        }
        if (template == FormLayoutTemplate.Document)
        {
            // Document layout: a centered reading column like a printed record/letter.
            body.MaxWidth = 800;
            body.HorizontalAlignment = HorizontalAlignment.Center;
        }
        if (_messages.Parent is Panel oldPanel) oldPanel.Children.Remove(_messages);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_messages, System.Windows.Automation.AutomationLiveSetting.Polite);
        body.Children.Add(_messages);
        var layoutList = Layout().ToList();
        var explicitSteps = _form?.Steps;
        var steps = explicitSteps is { Count: > 0 } ? explicitSteps
            : template == FormLayoutTemplate.Wizard
                ? layoutList.Select(x => string.IsNullOrWhiteSpace(x.Section.Title) ? "الخطوة" : x.Section.Title).ToList()
                : [];
        var autoWizard = template == FormLayoutTemplate.Wizard && explicitSteps is not { Count: > 0 };
        var stepPanels = new List<StackPanel>();
        for (var i = 0; i < Math.Max(1, steps.Count); i++) stepPanels.Add(new StackPanel());
        var sectionIndex = -1;
        var tabSections = new List<TabItem>();
        foreach (var (sec, fields) in layoutList)
        {
            sectionIndex++;
            var cols = template switch
            {
                FormLayoutTemplate.Dense => Math.Clamp(sec.Columns + 1, 2, 4),
                FormLayoutTemplate.CompactEntry or FormLayoutTemplate.QuickEntry or FormLayoutTemplate.Document => 1,
                _ => Math.Clamp(sec.Columns, 1, 4)
            };
            var grid = new Grid();
            var spans = new List<int>();
            foreach (var (f, ff) in fields)
            {
                var access = _s.User.FieldAccessFor(_t.Id, f.Id);
                if (access == FieldAccess.Hidden || f.Settings.HideInForms) continue;
                var ed = new FieldEditor(_s, _t, f, ff?.Required ?? f.Required) { CurrentRecordId = _id };
                var baseRo = !canEdit || access == FieldAccess.ReadOnly || (ff?.ReadOnly ?? false);
                ed.ReadOnly = baseRo;
                _baseReadOnly[f.Name] = baseRo;
                if (ff is not null) _formFields[f.Name] = ff;
                ed.Changed += () => OnFieldChanged(f);
                if (template == FormLayoutTemplate.Finance) ed.Changed += RefreshFinanceSummary;
                var capturedField = f; var capturedDef = ff;
                ed.Element.PreviewKeyDown += (_, e) => OnEditorKeyDown(e, capturedField, capturedDef);
                if (ed.Element is Control tabControl) tabControl.TabIndex = ++_tabIndexCounter; // logical top-right -> bottom-left tab order (RTL creation order)
                _editors[f.Name] = ed;
                var required = ff?.Required ?? f.Required;
                var label = new TextBlock { Text = (ff?.Label ?? f.DisplayName) + (required && !ed.Computed ? " *" : ""), Margin = new Thickness(0, compact ? 3 : 6, 0, compact ? 1 : 2), TextWrapping = TextWrapping.Wrap };
                label.FontWeight = FontWeights.SemiBold;
                System.Windows.Automation.AutomationProperties.SetLabeledBy(ed.Element, label);
                System.Windows.Automation.AutomationProperties.SetIsRequiredForForm(ed.Element, required && !ed.Computed);
                _labels[f.Name] = label;
                FrameworkElement cellCore;
                if (template == FormLayoutTemplate.Dense)
                {
                    // Dense layout: label inline beside the editor — maximum fields per screen for data-heavy tables.
                    var row = new Grid { Margin = new Thickness(4, 1, 4, 1) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    label.Margin = new Thickness(0, 3, 6, 0);
                    Grid.SetColumn(label, 0);
                    Grid.SetColumn(ed.Element, 1);
                    row.Children.Add(label);
                    row.Children.Add(ed.Element);
                    cellCore = row;
                }
                else
                {
                    cellCore = new StackPanel { Margin = new Thickness(4, 0, 4, compact ? 1 : 2), Children = { label, ed.Element } };
                }
                FrameworkElement cell = cellCore;
                if ((ff?.HelpText ?? f.Settings.HelpText) is { } help)
                {
                    var wrap = new StackPanel();
                    wrap.Children.Add(cellCore);
                    wrap.Children.Add(Ui.Text(help, 11, muted: true, wrap: true));
                    cell = wrap;
                }
                var span = Math.Clamp(ff?.ColumnSpan ?? (f.Type is FieldType.LongText or FieldType.RichText or FieldType.MultiChoice or FieldType.Signature ? cols : 1), 1, cols);
                spans.Add(span);
                grid.Children.Add(cell);
                _rows[f.Name] = cell;
            }
            void Arrange(int count)
            {
                if (grid.ColumnDefinitions.Count == count) return;
                grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
                for (int i = 0; i < count; ++i) grid.ColumnDefinitions.Add(new ColumnDefinition());
                int index = 0;
                foreach (var (r, c, span) in AdaptiveFields.Arrange(count, spans))
                {
                    while (grid.RowDefinitions.Count <= r) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var cell = grid.Children[index++];
                    Grid.SetRow(cell, r); Grid.SetColumn(cell, c); Grid.SetColumnSpan(cell, span);
                }
            }
            Arrange(cols);
            grid.SizeChanged += (_, e) => { if (e.WidthChanged) Arrange(AdaptiveFields.Columns(cols, e.NewSize.Width)); };
            var stepIndex = Math.Clamp(autoWizard ? sectionIndex : sec.Step, 0, stepPanels.Count - 1);
            if (template == FormLayoutTemplate.Tabs)
            {
                // Tabs layout: each section is a free-navigation tab; section visibility rules collapse its TabItem.
                var tab = new TabItem { Header = string.IsNullOrWhiteSpace(sec.Title) ? "القسم" : sec.Title, Content = grid };
                tabSections.Add(tab);
                _sectionBoxes[sec.Id] = tab;
            }
            else if (template == FormLayoutTemplate.Cards)
            {
                var card = UiKit.SectionCard(sec.Title, grid, null, "Hh.CardElevated");
                card.Margin = new Thickness(6);
                _sectionBoxes[sec.Id] = card;
                stepPanels[stepIndex].Children.Add(card);
            }
            else if (template == FormLayoutTemplate.Document)
            {
                var doc = DocumentSection(sec.Title, grid);
                _sectionBoxes[sec.Id] = doc;
                stepPanels[stepIndex].Children.Add(doc);
            }
            else
            {
                var box = new GroupBox { Header = sec.Title, Content = grid };
                _sectionBoxes[sec.Id] = box;
                stepPanels[stepIndex].Children.Add(box);
            }
        }
        _focusOrder = FormFocusOrder.Compute(_form ?? EffectiveForm(), _t);
        ApplyTabIndexes();
        if (template == FormLayoutTemplate.Tabs)
        {
            var sectionTabs = new TabControl();
            foreach (var tab in tabSections) sectionTabs.Items.Add(tab);
            body.Children.Add(sectionTabs);
        }
        else if (steps.Count > 1)
        {
            var tabs = new TabControl();
            for (var i = 0; i < steps.Count; i++) tabs.Items.Add(new TabItem { Header = $"{i + 1}. {steps[i]}", Content = stepPanels[i] });
            body.Children.Add(tabs);
        }
        else body.Children.Add(stepPanels[0]);

        if (template == FormLayoutTemplate.Finance) body.Children.Add(BuildFinanceStrip());

        if (_id is not null) body.Children.Add(BuildRelatedTabs());

        // Phase 2: crash-protection drafts for editable forms; secret/signature fields never leave the form.
        _draftEnabled = !_preview && canEdit;
        _excludedDraftFields = new HashSet<string>(_editors.Values
            .Where(e => e.Field.Type is FieldType.Secret or FieldType.Signature
                        || e.Field.Name.Contains("password", StringComparison.OrdinalIgnoreCase)
                        || e.Field.Name.Contains("secret", StringComparison.OrdinalIgnoreCase)
                        || e.Field.Name.Contains("token", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Field.Name), StringComparer.OrdinalIgnoreCase);
        if (_draftEnabled) { try { _draftAutoSave.Cleanup(); } catch (Exception) { } }

        var save = Ui.Btn("حفظ", () => Ui.Run(() => Save(false), "حفظ السجل"), "Hud.Btn.Primary");
        var saveNew = Ui.Btn("حفظ وجديد", () => Ui.Run(() => Save(true), "حفظ السجل"), "Hud.Btn.Secondary");
        var draft = Ui.Btn("حفظ كمسودة", SaveDraft, tooltip: "حفظ مؤقت دون تحقق، يمكن استكماله لاحقاً من نفس النموذج");
        var drafts = Ui.Btn("المسودات", LoadDraft);
        var del = Ui.Btn("حذف", () => Ui.Run(Delete, "حذف السجل"), "Hud.Btn.Danger");
        var close = Ui.Btn(_embedded ? "جديد" : "إغلاق", () => { if (_embedded) { if (!_dirty || Ui.Confirm("تجاهل التغييرات غير المحفوظة؟")) LoadRecord(null); } else CloseRequested?.Invoke(); }, "Hud.Btn.Secondary");
        save.IsEnabled = saveNew.IsEnabled = canEdit && !_preview;
        draft.Visibility = drafts.Visibility = (_form?.AllowDrafts ?? true) && canEdit && !_preview ? Visibility.Visible : Visibility.Collapsed;
        del.Visibility = _id is not null && _s.User.Can(_t.Id, TablePermission.Delete) ? Visibility.Visible : Visibility.Collapsed;
        saveNew.Visibility = _id is null && !_embedded ? Visibility.Visible : Visibility.Collapsed;
        // Footer grouping (Phase 4): primary actions at the start edge; draft actions on their own
        // row (المسودات must never sit directly beside حفظ); destructive/close at the trailing edge.
        var bar = new DockPanel();
        var rightGroup = Ui.Row(save, saveNew);
        var leftGroup = Ui.Row(del, close);
        DockPanel.SetDock(leftGroup, Dock.Right);
        bar.Children.Add(leftGroup);
        bar.Children.Add(rightGroup);
        var draftsRow = Ui.Row(draft, drafts);
        draftsRow.HorizontalAlignment = HorizontalAlignment.Left;
        var footSep = new Border { Height = 1, Margin = new Thickness(0, 4, 0, 4) };
        footSep.SetResourceReference(Border.BackgroundProperty, "Hh.Border");
        _draftNote = new TextBlock { FontSize = 12, Visibility = Visibility.Collapsed, Margin = new Thickness(2, 0, 0, 4) };
        _draftNote.SetResourceReference(TextBlock.ForegroundProperty, "Hud.Txt.TextSecondary");
        var barStack = new StackPanel { Margin = new Thickness(12, 6, 12, 10) };
        barStack.Children.Add(_draftNote);
        barStack.Children.Add(bar);
        if (draftsRow.Visibility == Visibility.Visible || draft.Visibility == Visibility.Visible)
        {
            barStack.Children.Add(footSep);
            barStack.Children.Add(draftsRow);
        }
        DockPanel.SetDock(barStack, Dock.Bottom);
        var sep = new Border { Height = 1 }; sep.SetResourceReference(Border.BackgroundProperty, "Hh.Border"); DockPanel.SetDock(sep, Dock.Bottom);
        Children.Add(barStack); Children.Add(sep);
        // Phase 2: document status stepper over the form's real status choices (docked above fields).
        _stepper = DocumentStatusStepper.ForTable(_t);
        if (_stepper is not null)
        {
            if (_stepper.Tag is string statusName && _editors.TryGetValue(statusName, out var statusEd))
                _statusEditor = statusEd;
            var stepHost = new Border { Child = _stepper, Padding = new Thickness(16, 8, 16, 2) };
            DockPanel.SetDock(stepHost, Dock.Top);
            Children.Add(stepHost);
        }
        // Phase 2: crash-draft restore bar (collapsed until a differing draft is found at load).
        _restoreBar = BuildRestoreBar();
        DockPanel.SetDock(_restoreBar, Dock.Top);
        Children.Add(_restoreBar);
        SyncStepper();
        Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        if (template == FormLayoutTemplate.QuickEntry && !_preview)
        {
            // Quick entry starts typing immediately: move keyboard focus to the first field.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                try { _editors.Values.FirstOrDefault()?.Element.Focus(); } catch (Exception) { }
            }));
        }
        if (_handlerAttached) return;
        _handlerAttached = true;
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.S && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control && save.IsEnabled) { Ui.Run(() => Save(false), "حفظ السجل"); e.Handled = true; } };
    }

    private bool _handlerAttached;

    private TabControl BuildRelatedTabs()
    {
        var tabs = new TabControl { Margin = new Thickness(0, 12, 0, 0), MinHeight = 260 };
        var design = _s.Sys.Context.Design;
        var rels = design.Relations.Where(r => r.FromTableId == _t.Id && r.Type != RelationType.ManyToMany && (_form is null || _form.ChildRelationIds.Count == 0 || _form.ChildRelationIds.Contains(r.Id)));
        foreach (var rel in rels)
        {
            var child = design.Table(rel.ToTableId); var fk = rel.ForeignKeyFieldId is null ? null : child?.Field(rel.ForeignKeyFieldId);
            if (child is null || fk is null || !_s.User.Can(child.Id, TablePermission.View)) continue;
            var grid = new RecordGrid(_s, child, null, _host) { FixedFilter = ConditionNode.Compare(fk.Id, CompareOp.Equals, _id!.Value.ToString()), Defaults = new() { [fk.Name] = _id } };
            grid.Height = 240;
            grid.Reload();
            tabs.Items.Add(new TabItem { Header = $"{child.Icon} {child.DisplayName}", Content = grid });
        }
        foreach (var rel in design.Relations.Where(r => r.Type == RelationType.ManyToMany && (r.FromTableId == _t.Id || r.ToTableId == _t.Id)))
        {
            var j = rel.JunctionTableId is null ? null : design.Table(rel.JunctionTableId);
            var myFk = j?.Fields.FirstOrDefault(f => f.Type == FieldType.Relation && f.Settings.RelationTableId == _t.Id);
            if (j is null || myFk is null || !_s.User.Can(j.Id, TablePermission.View)) continue;
            var other = design.Table(rel.FromTableId == _t.Id ? rel.ToTableId : rel.FromTableId);
            var grid = new RecordGrid(_s, j, null, _host) { FixedFilter = ConditionNode.Compare(myFk.Id, CompareOp.Equals, _id!.Value.ToString()), Defaults = new() { [myFk.Name] = _id } };
            grid.Height = 240; grid.Reload();
            tabs.Items.Add(new TabItem { Header = $"⟷ {other?.DisplayName ?? j.DisplayName}", Content = grid });
        }
        if (_form?.ShowAttachments ?? true) tabs.Items.Add(new TabItem { Header = "📎 المرفقات", Content = new AttachmentsPanel(_s, _t, _id!.Value) });
        if (_s.User.Has(SystemPermission.ViewAudit))
        {
            var list = Grids.CreateReadOnly();
            list.Height = 230;
            list.Columns.Add(Grids.Text("الوقت", nameof(AuditEntry.At), 140, 80));
            list.Columns.Add(Grids.Text("المستخدم", nameof(AuditEntry.UserName), 110, 70));
            list.Columns.Add(Grids.Text("العملية", nameof(AuditEntry.Operation), 90, 60));
            list.Columns.Add(Grids.Text("قبل", nameof(AuditEntry.OldValues), 280, 80));
            list.Columns.Add(Grids.Text("بعد", nameof(AuditEntry.NewValues), 280, 80));
            GridAttach.Attach(list, _s, "recordaudit.columns");
            var tab = new TabItem { Header = "🕘 السجل", Content = list };
            tab.Loaded += (_, _) => Ui.Run(() => list.ItemsSource = _s.Sys.Audit.Query(new AuditFilter { TableId = _t.Id, RecordId = _id, Limit = 300 }, _s.User));
            tabs.Items.Add(tab);
        }
        tabs.Items.Add(new TabItem { Header = "☑ المهام", Content = new RecordTasksPanel(_s, _t, _id!.Value) });
        return tabs;
    }

    private Dictionary<string, object?> CurrentValues(bool commit = false)
    {
        var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, ed) in _editors) if (!ed.Computed) d[name] = commit ? ed.CommitAndGet() : ed.Value;
        return d;
    }

    private void LoadValues()
    {
        var perfSw = System.Diagnostics.Stopwatch.StartNew();
        _loading = true;
        try
        {
            Dictionary<string, object?> values;
            if (_id is { } id)
            {
                values = _s.Sys.Records.Get(_s.User, _t, id) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "السجل غير موجود أو لا تملك صلاحية عرضه.");
                _loadedVersion = values.TryGetValue(SystemColumns.Version, out var ver) && ver is not null ? Convert.ToInt64(ver) : null;
            }
            else
            {
                values = _s.Sys.Records.Defaults(_s.User, _t);
                _loadedVersion = null;
                if (_form is not null)
                    foreach (var ff in _form.AllFields.Where(x => x.DefaultValue is not null))
                        if (_t.Field(ff.FieldId) is { } f) values[f.Name] = ff.DefaultValue!.StartsWith('=') ? ExpressionEvaluator.Evaluate(ff.DefaultValue[1..], new DictionaryScope(values, userName: _s.User.UserName, roles: _s.User.RoleNames)) : ff.DefaultValue;
                if (_defaults is not null) foreach (var (k, v) in _defaults) values[k] = v;
            }
            foreach (var (name, ed) in _editors) ed.Value = values.TryGetValue(name, out var v) ? v : null;
            ApplyRules(RuleTrigger.FormLoad);
        }
        finally { _loading = false; }
        RefreshFinanceSummary();
        _dirty = false;
        SyncStepper();
        CheckDraftRestore();
        // Phase 4 §8: local perf diagnostics (log-only) against the form-open budget (150ms).
        perfSw.Stop();
        var formBudget = HudHud360.Core.Common.PerfTelemetry.Budgets["form-open"];
        if (perfSw.Elapsed.TotalMilliseconds > formBudget)
            AppHost.Log("Perf").LogWarning("فتح نموذج {Table} استغرق {Ms:F0} م.ث — يتجاوز ميزانية {Budget} م.ث", _t.DisplayName, perfSw.Elapsed.TotalMilliseconds, formBudget);
    }

    private void OnFieldChanged(FieldDef f)
    {
        if (_loading) return;
        _dirty = true;
        SyncStepper();
        if (_draftEnabled) { _draftTimer.Stop(); _draftTimer.Start(); } // 5s debounce after last edit
        Ui.Run(() => ApplyRules(RuleTrigger.FieldChange), "تطبيق القواعد");
    }

    private void ApplyRules(RuleTrigger trigger)
    {
        var values = CurrentValues();
        if (_id is not null) values[SystemColumns.Id] = _id;
        var o = _s.Sys.Rules.Evaluate(_t, values, trigger, _s.User);
        // form-local design conditions (VisibleWhen/EnabledWhen/RequiredWhen), evaluated live
        _formConditions = _form is null ? null : FormConditions.Evaluate(_form, _t, values, _s.User.UserName, _s.User.RoleNames);
        foreach (var (name, ed) in _editors)
        {
            var f = ed.Field;
            var condHidden = _formConditions?.HiddenFields.Contains(f.Name) == true;
            if (_rows.TryGetValue(name, out var row)) row.Visibility = condHidden || o.IsHidden(f.Id) || o.IsHidden(f.Name) ? Visibility.Collapsed : Visibility.Visible;
            var baseRo = _baseReadOnly.TryGetValue(name, out var b) && b;
            ed.ReadOnly = baseRo || o.IsDisabled(f.Id) || o.IsDisabled(f.Name) || _formConditions?.DisabledFields.Contains(f.Name) == true;
            var req = o.Required.Contains(f.Id) || o.Required.Contains(f.Name) || f.Required || _formConditions?.RequiredFields.Contains(f.Name) == true;
            if (_labels.TryGetValue(name, out var l)) l.Text = l.Text.TrimEnd(' ', '*') + (req && !ed.Computed ? " *" : "");
        }
        foreach (var (secId, box) in _sectionBoxes)
            box.Visibility = _formConditions?.HiddenSections.Contains(secId) == true ? Visibility.Collapsed : Visibility.Visible;
        if (o.SetValues.Count > 0)
        {
            var wasLoading = _loading; _loading = true;
            try
            {
                foreach (var (k, v) in o.SetValues)
                {
                    var f = _t.Field(k);
                    if (f is not null && _editors.TryGetValue(f.Name, out var ed) && !Values.Equals(ed.Value, v)) ed.Value = v;
                }
            }
            finally { _loading = wasLoading; }
        }
        var msgs = o.Messages.Concat(o.BlockSaveMessages.Select(m => "⛔ " + m)).Concat(o.Errors.Select(e => "⚠ " + e)).ToList();
        _messages.Text = string.Join("\n", msgs);
        _messages.Visibility = msgs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Ephemeral layout used when no FormDef exists (mirrors the table-field fallback in Layout()).</summary>
    private FormDef EffectiveForm()
    {
        var form = new FormDef { TableId = _t.Id, EnterBehavior = FormEnterBehavior.NextField };
        var section = new FormSection { Title = "البيانات", Columns = 2 };
        foreach (var f in _t.OrderedFields)
            section.Fields.Add(new FormFieldDef { FieldId = f.Id, ReadOnly = f.Type is FieldType.AutoNumber or FieldType.Calculated or FieldType.Formula });
        form.Sections.Add(section);
        return form;
    }

    private void ApplyTabIndexes()
    {
        for (int i = 0; i < _focusOrder.Count; i++)
        {
            var name = _focusOrder[i];
            if (_rows.TryGetValue(name, out var row) && row is Control rowControl) rowControl.TabIndex = i + 1;
            if (_editors.TryGetValue(name, out var ed) && ed.Element is Control c) c.TabIndex = i + 1;
        }
        int tail = _focusOrder.Count + 1000;
        foreach (var (name, row) in _rows)
            if (IndexInOrder(name) < 0 && row is Control rowControl) rowControl.TabIndex = tail++;
    }

    private int IndexInOrder(string name)
    {
        for (int i = 0; i < _focusOrder.Count; i++)
            if (string.Equals(_focusOrder[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>Enter navigation (§7): advances within the explicit focus order; NEVER saves.
    /// Multi-line editors keep their newline; an open combo-box keeps its selection; buttons keep their click.</summary>
    private void OnEditorKeyDown(KeyEventArgs e, FieldDef field, FormFieldDef? ffDef)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        if (Keyboard.FocusedElement is Button) return;
        if (_editors.TryGetValue(field.Name, out var self) && self.Element is ComboBox { IsDropDownOpen: true }) return;
        var action = FormFocusOrder.Enter(_form ?? EffectiveForm(), ffDef, field, field.Name, _focusOrder);
        switch (action)
        {
            case FormEnterAction.InsertNewline:
                return; // the multi-line editor handles Enter itself
            case FormEnterAction.Stay:
                e.Handled = true;
                return;
            case FormEnterAction.MoveNext:
                if (FocusNextField(field.Name)) e.Handled = true;
                return;
            case FormEnterAction.WrapToFirst:
                if (FocusFirstField()) e.Handled = true;
                return;
        }
    }

    private bool FocusNextField(string current)
    {
        int i = IndexInOrder(current);
        for (int k = i + 1; k < _focusOrder.Count; k++)
            if (FocusField(_focusOrder[k])) return true;
        return false;
    }

    private bool FocusFirstField()
    {
        foreach (var name in _focusOrder)
            if (FocusField(name)) return true;
        return false;
    }

    private bool FocusField(string name)
    {
        if (!_editors.TryGetValue(name, out var ed)) return false;
        if (_rows.TryGetValue(name, out var row) && row.Visibility == Visibility.Collapsed) return false;
        return FocusDeep(ed.Element);
    }

    private static bool FocusDeep(DependencyObject root)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is Control c && c.Focusable && c.IsEnabled)
            {
                c.Focus();
                if (Keyboard.FocusedElement == c) return true;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
        return false;
    }

    /// <summary>Validates and saves. Throws on validation/permission errors (shown by the caller's error handler).</summary>
    public long Save(bool andNew = false)
    {
        var values = CurrentValues(commit: true);
        // form-local conditional requirements (RequiredWhen): enforced here, service validation stays authoritative
        if (_formConditions is { RequiredFields.Count: > 0 } cond)
        {
            var missing = cond.RequiredFields
                .Where(name => !cond.HiddenFields.Contains(name))
                .Where(name => !values.TryGetValue(name, out var v) || Values.IsEmpty(v))
                .Select(name => _t.Field(name)?.DisplayName ?? name)
                .ToList();
            if (missing.Count > 0)
                throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Validation,
                    "حقول إلزامية شرطياً فارغة: " + string.Join("، ", missing));
        }
        SaveResult r;
        try
        {
            r = _s.Sys.Records.Save(_s.User, _t, _id, values, new SaveOptions { Source = "نموذج" + (_form is null ? "" : $": {_form}"), ExpectedVersion = _id is null ? null : _loadedVersion });
        }
        catch (Core.Common.HudHudException ex) when (ex.Category == Core.Common.ErrorCategory.Conflict && _id is not null)
        {
            r = ResolveSaveConflict(values, ex);
        }
        try
        {
            if (_id is not null && _s.Sys.Records.Get(_s.User, _t, _id.Value) is { } savedNow)
                _loadedVersion = savedNow.TryGetValue(SystemColumns.Version, out var nv) && nv is not null ? Convert.ToInt64(nv) : _loadedVersion;
        }
        catch (Exception) { /* version refresh is best-effort; the next load recaptures it */ }
        var pending = _editors.Values.SelectMany(e => e.PendingAttachments).ToList();
        if (pending.Count > 0) _s.Sys.Attachments.LinkToRecord(_s.User, pending, _t.Id, r.Id);
        foreach (var e in _editors.Values) e.PendingAttachments.Clear();
        _dirty = false;
        _draftTimer.Stop();
        try { _draftAutoSave.Delete(_s.SystemId, DraftFormKey, DraftKey); } catch (Exception) { } // successful save clears the crash draft
        if (_draftNote is not null) _draftNote.Visibility = Visibility.Collapsed;
        if (r.Messages.Count > 0) Ui.Info(string.Join("\n", r.Messages), "تم الحفظ");
        if (_form?.AfterSave.Count > 0)
        {
            var ctx = new ActionContext { Session = _s.User, Host = _host, Table = _t, RecordId = r.Id, Record = _s.Sys.Records.Get(_s.User, _t, r.Id) ?? [], Source = "بعد الحفظ" };
            _ = RunAfterSave(_form.AfterSave, ctx);
        }
        if (andNew)
        {
            _id = null;
            foreach (var e in _editors.Values) e.CurrentRecordId = null;
            LoadValues();
            TitleChanged?.Invoke($"{_t.DisplayName} — إضافة (تم حفظ السجل {r.Id})");
            Saved?.Invoke(r.Id, false);
            return r.Id;
        }
        if (_embedded && r.Created) LoadRecord(r.Id);
        Saved?.Invoke(r.Id, !_embedded);
        return r.Id;
    }

    /// <summary>Phase 4 conflict dialog: shows field-level differences between the stored record and the
    /// values being saved, then lets the user reload the newest values, force-overwrite explicitly, or
    /// keep editing. The user's edits are never silently discarded or overwritten.</summary>
    private SaveResult ResolveSaveConflict(Dictionary<string, object?> attempted, Core.Common.HudHudException conflict)
    {
        Dictionary<string, object?>? fresh = null;
        try { fresh = _id is { } id ? _s.Sys.Records.Get(_s.User, _t, id) : null; } catch (Exception) { }
        var win = new HhWindow("تعارض حفظ — تغيّر السجل أثناء التحرير", 680, 540, true);
        var root = new DockPanel { Margin = new Thickness(14) };
        var intro = Ui.Text("عدّل مستخدم آخر هذا السجل منذ أن فتحته. فروق القيم المخزّنة الآن مقابل قيمك:", 13, wrap: true);
        DockPanel.SetDock(intro, Dock.Top);
        root.Children.Add(intro);
        var list = new ListBox { Margin = new Thickness(0, 8, 0, 8), FontSize = 12.5 };
        try
        {
            var oldMap = fresh is null ? new Dictionary<string, object?>() : fresh.Where(kv => !SystemColumns.All.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            var newMap = attempted.Where(kv => !SystemColumns.All.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var line in AuditDiff.Describe(HudHud360.Core.Common.Json.Serialize(oldMap, false), HudHud360.Core.Common.Json.Serialize(newMap, false))) list.Items.Add(line);
        }
        catch (Exception) { list.Items.Add("تعذر عرض فروق القيم تلقائياً — راجع الحقول قبل المتابعة."); }
        DockPanel.SetDock(list, Dock.Top);
        root.Children.Add(list);
        var choice = 0;
        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var b in new[]
        {
            Ui.Btn("عرض القيم الأحدث وتحديث النموذج", () => { choice = 1; win.DialogResult = true; }, "Hud.Btn.Primary"),
            Ui.Btn("الكتابة فوق القيم الحالية", () => { choice = 2; win.DialogResult = true; }),
            Ui.Btn("متابعة التحرير دون حفظ", () => { choice = 0; win.DialogResult = true; })
        }) { b.Margin = new Thickness(0, 0, 8, 4); buttons.Children.Add(b); }
        var bottom = new Border { Child = buttons, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0) };
        bottom.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        win.Content = root;
        win.ShowDialog();
        if (choice == 2)
            return _s.Sys.Records.Save(_s.User, _t, _id, attempted, new SaveOptions { Source = "نموذج (كتابة فوق بعد تعارض)", ExpectedVersion = null });
        if (choice == 1)
        {
            LoadValues();
            throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Validation, "تم تحديث النموذج بأحدث القيم المخزّنة — راجعها ثم احفظ مرة أخرى.");
        }
        throw conflict;
    }

    private async Task RunAfterSave(List<ActionStep> steps, ActionContext ctx)
    {
        var res = await _s.Sys.Actions.ExecuteAsync(steps, ctx);
        if (!res.Success && !res.Cancelled) Ui.Error(res.Error ?? "فشل تنفيذ إجراءات ما بعد الحفظ.", "إجراءات ما بعد الحفظ");
    }

    // ---- Phase 2: crash-protection drafts (IDraftableForm) ----
    public string DraftFormKey => _form?.Id ?? _t.Id;
    public string DraftKey => _id?.ToString() ?? "new";
    public bool DraftIsDirty => _dirty;
    public IReadOnlyDictionary<string, object?> DraftValues => CurrentValues();
    public IReadOnlySet<string> DraftExcludedFields => _excludedDraftFields;

    public bool SaveDraftSnapshot()
    {
        if (!_dirty) return false;
        return _draftAutoSave.Save(_s.SystemId, DraftFormKey, DraftKey, CurrentValues(), _excludedDraftFields);
    }

    public void ApplyDraftValues(IReadOnlyDictionary<string, object?> values)
    {
        _loading = true;
        try
        {
            foreach (var (k, v) in values)
                if (_editors.TryGetValue(k, out var ed)) ed.Value = v;
        }
        finally { _loading = false; }
        _dirty = true;
        ApplyRules(RuleTrigger.FieldChange);
        SyncStepper();
    }

    private Border BuildRestoreBar()
    {
        _restoreText = Ui.Text("توجد مسودة غير محفوظة — هل تريد استعادتها؟", 13);
        var restore = Ui.Btn("استعادة المسودة", RestoreDraft, "Hud.Btn.Primary");
        var ignore = Ui.Btn("تجاهل", IgnoreDraft, "Hud.Btn.Ghost");
        var row = Ui.Row(_restoreText, restore, ignore);
        row.Margin = new Thickness(12, 8, 12, 8);
        var bar = new Border { Child = row, Visibility = Visibility.Collapsed, Margin = new Thickness(12, 8, 12, 0) };
        bar.SetResourceReference(FrameworkElement.StyleProperty, "Hh.CardAccent");
        return bar;
    }

    private void SyncStepper()
    {
        if (_stepper is null) return;
        try
        {
            var v = _statusEditor?.Value?.ToString();
            _stepper.CurrentStatus = string.IsNullOrWhiteSpace(v) ? _stepper.Steps.FirstOrDefault() : v;
        }
        catch (Exception) { /* the stepper is a visual aid; never block editing */ }
    }

    private void CheckDraftRestore()
    {
        if (!_draftEnabled || _restoreBar is null || _restoreText is null) return;
        try
        {
            var snap = _draftAutoSave.Load(_s.SystemId, DraftFormKey, DraftKey);
            if (snap is null || snap.Values.Count == 0) return;
            var differs = snap.Values.Any(kv => _editors.TryGetValue(kv.Key, out var ed)
                && !Values.IsEmpty(kv.Value)
                && !Values.Equals(ed.Value, kv.Value)
                && !string.Equals(Values.Text(ed.Value), Values.Text(kv.Value), StringComparison.Ordinal));
            if (!differs) return;
            _pendingDraft = snap;
            _restoreText.Text = $"توجد مسودة غير محفوظة من الساعة {snap.SavedAt.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)} — هل تريد استعادتها؟";
            _restoreBar.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { AppHost.Log("Drafts").LogWarning(ex, "تعذر فحص مسودة الاسترداد"); }
    }

    private void RestoreDraft()
    {
        if (_pendingDraft is null) return;
        ApplyDraftValues(_pendingDraft.Values);
        _pendingDraft = null;
        if (_restoreBar is not null) _restoreBar.Visibility = Visibility.Collapsed;
        Toasts.Info("تمت استعادة المسودة المحلية.", "المسودات");
    }

    private void IgnoreDraft()
    {
        try { _draftAutoSave.Delete(_s.SystemId, DraftFormKey, DraftKey); } catch (Exception) { }
        _pendingDraft = null;
        if (_restoreBar is not null) _restoreBar.Visibility = Visibility.Collapsed;
    }

    private void UpdateDraftNote()
    {
        if (_draftNote is null) return;
        _draftNote.Text = $"تم حفظ مسودة محلية {DateTime.Now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)}";
        _draftNote.Visibility = Visibility.Visible;
    }

    private void SaveDraft()
    {
        var values = CurrentValues();
        values.Remove(_editors.Values.FirstOrDefault(e => e.Field.Type == FieldType.Signature)?.Field.Name ?? "");
        foreach (var e in _editors.Values.Where(e => e.Field.Type == FieldType.Secret)) values.Remove(e.Field.Name);
        _s.Sys.Records.CreateDraft(_s.User, _form?.Id, _t, _id, values);
        _dirty = false;
        Ui.Info("تم حفظ المسودة. يمكنك استكمالها لاحقاً من زر «المسودات».");
    }

    private void LoadDraft()
    {
        var drafts = _s.Sys.Records.Drafts(_s.User, _t.Id);
        if (drafts.Count == 0) { Ui.Info("لا توجد مسودات محفوظة لهذا الجدول."); return; }
        var items = drafts.Select(d => new DraftItem(d.Id, d.SavedAt, d.Values)).ToList();
        var pick = Ui.Choose("المسودات", "اختر مسودة لتحميلها:", items, d => $"{d.SavedAt} — {string.Join("، ", d.Values.Values.Where(v => !Values.IsEmpty(v)).Take(3).Select(v => Values.Text(v is JsonElement je ? je.ToString() : v)))}");
        if (pick is null) return;
        _loading = true;
        try
        {
            foreach (var (k, v) in pick.Values)
                if (_editors.TryGetValue(k, out var ed)) ed.Value = v is JsonElement je ? (je.ValueKind == JsonValueKind.Array ? je.EnumerateArray().Select(x => x.ToString()).ToList() : je.ValueKind is JsonValueKind.Null ? null : je.ToString()) : v;
        }
        finally { _loading = false; }
        _s.Sys.Records.DeleteDraft(_s.User, pick.Id);
        _dirty = true;
        ApplyRules(RuleTrigger.FormLoad);
    }

    private sealed record DraftItem(long Id, string SavedAt, Dictionary<string, object?> Values);

    private void Delete()
    {
        if (_id is not { } id) return;
        var impact = _s.Sys.Records.AnalyzeDelete(_t, id);
        if (!impact.CanDelete) { Ui.Error("لا يمكن حذف السجل:\n" + string.Join("\n", impact.Blocking), "حذف غير مسموح"); return; }
        var details = impact.Cascades.Count > 0 ? "\n\nسيتم أيضاً حذف:\n" + string.Join("\n", impact.Cascades) : "";
        if (impact.Nullified.Count > 0) details += "\n\nسيتم فك الارتباط عن:\n" + string.Join("\n", impact.Nullified);
        if (!Ui.Confirm($"هل تريد حذف السجل رقم {id} نهائياً؟{details}", "تأكيد الحذف", danger: true, yes: "حذف")) return;
        var reason = _s.Sys.Context.Design.Settings.RequireDeleteReason ? Ui.Prompt("سبب الحذف", "اكتب سبب الحذف (يُسجل في سجل التدقيق):") : null;
        if (_s.Sys.Context.Design.Settings.RequireDeleteReason && string.IsNullOrWhiteSpace(reason)) return;
        _s.Sys.Records.Delete(_s.User, _t, id, reason, "نموذج");
        _dirty = false;
        Deleted?.Invoke(id);
        if (_embedded) LoadRecord(null);
    }
}

/// <summary>Modal window hosting a <see cref="RecordFormPanel"/>.</summary>
public sealed class RecordFormWindow : HhWindow, ISystemWindow
{
    private readonly RecordFormPanel _panel;
    public string SystemId { get; }
    public long? SavedId { get; private set; }

    private RecordFormWindow(SystemSession s, TableDef t, long? id, FormDef? form, IDictionary<string, object?>? defaults, IActionHost? host)
        : base(t.DisplayName, form is { Width: > 0 } ? Math.Max(560, form.Width + 80) : 760, 700, true)
    {
        SystemId = s.SystemId;
        _panel = new RecordFormPanel(s, t, id, form, defaults, host);
        Title = _panel.Caption;
        _panel.TitleChanged += c => Title = c;
        _panel.Saved += (sid, close) => { SavedId = sid; if (close) DialogResult = true; };
        _panel.Deleted += did => { SavedId = did; DialogResult = true; };
        _panel.CloseRequested += Close;
        // UI-Kit template switcher: the user picks how this table's form lays out (saved per user/table).
        var templateLabels = new Dictionary<FormLayoutTemplate, string>
        {
            [FormLayoutTemplate.Classic] = "كلاسيكي احترافي",
            [FormLayoutTemplate.Cards] = "بطاقات حديثة",
            [FormLayoutTemplate.Wizard] = "معالج متعدد الخطوات",
            [FormLayoutTemplate.CompactEntry] = "مدمج",
            [FormLayoutTemplate.QuickEntry] = "إدخال سريع",
            [FormLayoutTemplate.Tabs] = "تبويبات الأقسام",
            [FormLayoutTemplate.Dense] = "بيانات كثيفة",
            [FormLayoutTemplate.Document] = "سجلات ووثائق",
            [FormLayoutTemplate.Finance] = "عمليات مالية وحسابية"
        };
        var templateBox = new ComboBox
        {
            MinWidth = 170,
            ToolTip = "قالب عرض النموذج — يُحفظ اختيارك لهذا الجدول"
        };
        System.Windows.Automation.AutomationProperties.SetName(templateBox, "قالب عرض النموذج");
        foreach (var kv in templateLabels) templateBox.Items.Add(new ComboBoxItem { Content = kv.Value, Tag = kv.Key });
        var current = _panel.EffectiveTemplate();
        foreach (var item in templateBox.Items.Cast<ComboBoxItem>()) if (item.Tag is FormLayoutTemplate tag && tag == current) templateBox.SelectedItem = item;
        templateBox.SelectionChanged += (_, _) =>
        {
            if (templateBox.SelectedItem is not ComboBoxItem { Tag: FormLayoutTemplate chosen } || chosen == _panel.EffectiveTemplate()) return;
            if (_panel.IsDirty && !Ui.Confirm("سيُعاد تحميل قيم النموذج الحالية من السجل عند تغيير القالب. متابعة؟", "تغيير قالب العرض", yes: "تغيير القالب", no: "إلغاء"))
            {
                var keep = _panel.EffectiveTemplate();
                foreach (var item in templateBox.Items.Cast<ComboBoxItem>()) if (item.Tag is FormLayoutTemplate t2 && t2 == keep) templateBox.SelectedItem = item;
                return;
            }
            _panel.ApplyTemplate(chosen);
        };
        var bar = Ui.Row(Ui.Text("قالب العرض:", 13, muted: true), templateBox);
        bar.Margin = new Thickness(12, 8, 12, 0);
        var dockHost = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dockHost.Children.Add(bar);
        dockHost.Children.Add(_panel);
        Content = dockHost;
        Closing += (_, e) =>
        {
            if (_panel.IsDirty && DialogResult is null && !Ui.Confirm("توجد تغييرات غير محفوظة. هل تريد الإغلاق دون حفظ؟", "تغييرات غير محفوظة", yes: "إغلاق دون حفظ", no: "متابعة التحرير")) e.Cancel = true;
        };
        // Phase 2 fast-entry shortcuts: Ctrl+S save, Ctrl+Shift+N save+new, Esc close (confirm when dirty).
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Ui.Run(() => _panel.Save(false), "حفظ السجل");
                e.Handled = true;
            }
            else if (e.Key == Key.N && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                Ui.Run(() => _panel.Save(true), "حفظ السجل");
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && DialogResult is null && !(e.OriginalSource is ComboBox { IsDropDownOpen: true }))
            {
                Close(); // Closing handler confirms when dirty (HhWindow's own Esc already ran for dialogs)
                e.Handled = true;
            }
        };
    }

    /// <summary>Opens the form modally. Returns the saved (or deleted) record id, or null when cancelled.</summary>
    public static long? Open(SystemSession s, TableDef t, long? id, FormDef? form, IDictionary<string, object?>? defaults = null, IActionHost? host = null)
    {
        s.User.Demand(t.Id, id is null ? TablePermission.Add : TablePermission.View, t.DisplayName);
        form ??= s.Sys.Context.Design.Forms.Where(f => f.TableId == t.Id).OrderByDescending(f => f.Enabled).FirstOrDefault();
        var w = new RecordFormWindow(s, t, id, form, defaults, host);
        w.ShowDialog();
        return w.SavedId;
    }
}
