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

namespace HudHud360.App.Runtime;

/// <summary>Dynamic data-entry form generated from a FormDef (or the table when no form exists).
/// Applies field permissions and live rules; the service layer re-validates everything on save.
/// Used inside <see cref="RecordFormWindow"/> and embedded in screens (Form component).</summary>
public sealed class RecordFormPanel : DockPanel
{
    private readonly SystemSession _s;
    private readonly TableDef _t;
    private readonly FormDef? _form;
    private readonly IActionHost? _host;
    private readonly bool _embedded;
    private long? _id;
    private readonly Dictionary<string, FieldEditor> _editors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FrameworkElement> _rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _labels = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBlock _messages = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
    private readonly IDictionary<string, object?>? _defaults;
    private bool _dirty, _loading;
    public long? RecordId => _id;
    public TableDef Table => _t;
    public bool IsDirty => _dirty;
    /// <summary>Raised after a successful save (id, closeRequested).</summary>
    public event Action<long, bool>? Saved;
    public event Action<long>? Deleted;
    public event Action? CloseRequested;
    public event Action<string>? TitleChanged;

    public RecordFormPanel(SystemSession s, TableDef t, long? id, FormDef? form, IDictionary<string, object?>? defaults, IActionHost? host, bool embedded = false)
    {
        _s = s; _t = t; _form = form; _id = id; _defaults = defaults; _host = host; _embedded = embedded;
        _messages.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
        Build();
        LoadValues();
    }

    public string Caption => (_form?.ToString() is { Length: > 0 } ft ? ft : _t.DisplayName) + (_id is null ? " — إضافة" : $" — سجل رقم {_id}");

    /// <summary>Switches an embedded form to another record (or a new one).</summary>
    public void LoadRecord(long? id)
    {
        _id = id;
        Children.Clear(); _editors.Clear(); _rows.Clear(); _labels.Clear();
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
        var canEdit = _id is null ? _s.User.Can(_t.Id, TablePermission.Add) : _s.User.Can(_t.Id, TablePermission.Edit);
        var body = new StackPanel { Margin = new Thickness(16, 10, 16, 10) };
        if (_messages.Parent is Panel oldPanel) oldPanel.Children.Remove(_messages);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_messages, System.Windows.Automation.AutomationLiveSetting.Polite);
        body.Children.Add(_messages);
        var steps = _form?.Steps ?? [];
        var stepPanels = new List<StackPanel>();
        for (var i = 0; i < Math.Max(1, steps.Count); i++) stepPanels.Add(new StackPanel());
        foreach (var (sec, fields) in Layout())
        {
            var cols = Math.Clamp(sec.Columns, 1, 4);
            var grid = new Grid();
            var spans = new List<int>();
            foreach (var (f, ff) in fields)
            {
                var access = _s.User.FieldAccessFor(_t.Id, f.Id);
                if (access == FieldAccess.Hidden || f.Settings.HideInForms) continue;
                var ed = new FieldEditor(_s, _t, f, ff?.Required ?? f.Required) { CurrentRecordId = _id };
                ed.ReadOnly = !canEdit || access == FieldAccess.ReadOnly || (ff?.ReadOnly ?? false);
                ed.Changed += () => OnFieldChanged(f);
                _editors[f.Name] = ed;
                var required = ff?.Required ?? f.Required;
                var label = new TextBlock { Text = (ff?.Label ?? f.DisplayName) + (required && !ed.Computed ? " *" : ""), Margin = new Thickness(0, 6, 0, 2), TextWrapping = TextWrapping.Wrap };
                label.FontWeight = FontWeights.SemiBold;
                System.Windows.Automation.AutomationProperties.SetLabeledBy(ed.Element, label);
                System.Windows.Automation.AutomationProperties.SetIsRequiredForForm(ed.Element, required && !ed.Computed);
                _labels[f.Name] = label;
                var cell = new StackPanel { Margin = new Thickness(4, 0, 4, 2), Children = { label, ed.Element } };
                if (f.Settings.HelpText is { } help) cell.Children.Add(Ui.Text(help, 11, muted: true, wrap: true));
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
            var box = new GroupBox { Header = sec.Title, Content = grid };
            stepPanels[Math.Clamp(sec.Step, 0, stepPanels.Count - 1)].Children.Add(box);
        }
        if (steps.Count > 1)
        {
            var tabs = new TabControl();
            for (var i = 0; i < steps.Count; i++) tabs.Items.Add(new TabItem { Header = $"{i + 1}. {steps[i]}", Content = stepPanels[i] });
            body.Children.Add(tabs);
        }
        else body.Children.Add(stepPanels[0]);

        if (_id is not null) body.Children.Add(BuildRelatedTabs());

        var save = Ui.Btn("💾 حفظ", () => Ui.Run(() => Save(false), "حفظ السجل"), "Hh.PrimaryButton");
        var saveNew = Ui.Btn("حفظ وجديد", () => Ui.Run(() => Save(true), "حفظ السجل"));
        var draft = Ui.Btn("حفظ كمسودة", SaveDraft, tooltip: "حفظ مؤقت دون تحقق، يمكن استكماله لاحقاً من نفس النموذج");
        var drafts = Ui.Btn("المسودات", LoadDraft);
        var del = Ui.Btn("🗑 حذف", () => Ui.Run(Delete, "حذف السجل"), "Hh.DangerButton");
        var close = Ui.Btn(_embedded ? "جديد" : "إغلاق", () => { if (_embedded) { if (!_dirty || Ui.Confirm("تجاهل التغييرات غير المحفوظة؟")) LoadRecord(null); } else CloseRequested?.Invoke(); });
        save.IsEnabled = saveNew.IsEnabled = canEdit;
        draft.Visibility = drafts.Visibility = (_form?.AllowDrafts ?? true) && canEdit ? Visibility.Visible : Visibility.Collapsed;
        del.Visibility = _id is not null && _s.User.Can(_t.Id, TablePermission.Delete) ? Visibility.Visible : Visibility.Collapsed;
        saveNew.Visibility = _id is null && !_embedded ? Visibility.Visible : Visibility.Collapsed;
        var bar = new DockPanel { Margin = new Thickness(12, 6, 12, 10) };
        var right = Ui.Row(save, saveNew, draft, drafts); var left = Ui.Row(del, close);
        DockPanel.SetDock(left, Dock.Right); bar.Children.Add(left); bar.Children.Add(right);
        DockPanel.SetDock(bar, Dock.Bottom);
        var sep = new Border { Height = 1 }; sep.SetResourceReference(Border.BackgroundProperty, "Hh.Border"); DockPanel.SetDock(sep, Dock.Bottom);
        Children.Add(bar); Children.Add(sep);
        Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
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
            var list = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, Height = 230 };
            list.Columns.Add(new DataGridTextColumn { Header = "الوقت", Binding = new System.Windows.Data.Binding(nameof(AuditEntry.At)), Width = 140 });
            list.Columns.Add(new DataGridTextColumn { Header = "المستخدم", Binding = new System.Windows.Data.Binding(nameof(AuditEntry.UserName)), Width = 110 });
            list.Columns.Add(new DataGridTextColumn { Header = "العملية", Binding = new System.Windows.Data.Binding(nameof(AuditEntry.Operation)), Width = 90 });
            list.Columns.Add(new DataGridTextColumn { Header = "قبل", Binding = new System.Windows.Data.Binding(nameof(AuditEntry.OldValues)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            list.Columns.Add(new DataGridTextColumn { Header = "بعد", Binding = new System.Windows.Data.Binding(nameof(AuditEntry.NewValues)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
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
        _loading = true;
        try
        {
            Dictionary<string, object?> values;
            if (_id is { } id)
                values = _s.Sys.Records.Get(_s.User, _t, id) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "السجل غير موجود أو لا تملك صلاحية عرضه.");
            else
            {
                values = _s.Sys.Records.Defaults(_s.User, _t);
                if (_form is not null)
                    foreach (var ff in _form.AllFields.Where(x => x.DefaultValue is not null))
                        if (_t.Field(ff.FieldId) is { } f) values[f.Name] = ff.DefaultValue!.StartsWith('=') ? ExpressionEvaluator.Evaluate(ff.DefaultValue[1..], new DictionaryScope(values, userName: _s.User.UserName, roles: _s.User.RoleNames)) : ff.DefaultValue;
                if (_defaults is not null) foreach (var (k, v) in _defaults) values[k] = v;
            }
            foreach (var (name, ed) in _editors) ed.Value = values.TryGetValue(name, out var v) ? v : null;
            ApplyRules(RuleTrigger.FormLoad);
        }
        finally { _loading = false; }
        _dirty = false;
    }

    private void OnFieldChanged(FieldDef f)
    {
        if (_loading) return;
        _dirty = true;
        Ui.Run(() => ApplyRules(RuleTrigger.FieldChange), "تطبيق القواعد");
    }

    private void ApplyRules(RuleTrigger trigger)
    {
        var values = CurrentValues();
        if (_id is not null) values[SystemColumns.Id] = _id;
        var o = _s.Sys.Rules.Evaluate(_t, values, trigger, _s.User);
        foreach (var (name, ed) in _editors)
        {
            var f = ed.Field;
            if (_rows.TryGetValue(name, out var row)) row.Visibility = o.IsHidden(f.Id) || o.IsHidden(f.Name) ? Visibility.Collapsed : Visibility.Visible;
            if (o.IsDisabled(f.Id) || o.IsDisabled(f.Name)) ed.ReadOnly = true;
            var req = o.Required.Contains(f.Id) || o.Required.Contains(f.Name) || f.Required;
            if (_labels.TryGetValue(name, out var l)) l.Text = l.Text.TrimEnd(' ', '*') + (req && !ed.Computed ? " *" : "");
        }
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

    /// <summary>Validates and saves. Throws on validation/permission errors (shown by the caller's error handler).</summary>
    public long Save(bool andNew = false)
    {
        var values = CurrentValues(commit: true);
        var r = _s.Sys.Records.Save(_s.User, _t, _id, values, new SaveOptions { Source = "نموذج" + (_form is null ? "" : $": {_form}") });
        var pending = _editors.Values.SelectMany(e => e.PendingAttachments).ToList();
        if (pending.Count > 0) _s.Sys.Attachments.LinkToRecord(_s.User, pending, _t.Id, r.Id);
        foreach (var e in _editors.Values) e.PendingAttachments.Clear();
        _dirty = false;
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

    private async Task RunAfterSave(List<ActionStep> steps, ActionContext ctx)
    {
        var res = await _s.Sys.Actions.ExecuteAsync(steps, ctx);
        if (!res.Success && !res.Cancelled) Ui.Error(res.Error ?? "فشل تنفيذ إجراءات ما بعد الحفظ.", "إجراءات ما بعد الحفظ");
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
        Content = _panel;
        Closing += (_, e) =>
        {
            if (_panel.IsDirty && DialogResult is null && !Ui.Confirm("توجد تغييرات غير محفوظة. هل تريد الإغلاق دون حفظ؟", "تغييرات غير محفوظة", yes: "إغلاق دون حفظ", no: "متابعة التحرير")) e.Cancel = true;
        };
    }

    /// <summary>Opens the form modally. Returns the saved (or deleted) record id, or null when cancelled.</summary>
    public static long? Open(SystemSession s, TableDef t, long? id, FormDef? form, IDictionary<string, object?>? defaults = null, IActionHost? host = null)
    {
        s.User.Demand(t.Id, id is null ? TablePermission.Add : TablePermission.View, t.DisplayName);
        form ??= s.Sys.Context.Design.Forms.FirstOrDefault(f => f.TableId == t.Id);
        var w = new RecordFormWindow(s, t, id, form, defaults, host);
        w.ShowDialog();
        return w.SavedId;
    }
}
