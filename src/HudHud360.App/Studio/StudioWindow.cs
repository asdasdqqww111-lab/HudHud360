using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Data.Schema;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using Microsoft.Extensions.Logging;

namespace HudHud360.App.Studio;

/// <summary>A Studio section (data designer, screen designer, rules...). Sections never hold object references across
/// <see cref="Reload"/>: after undo/redo/save the design object is replaced and sections re-resolve by id.</summary>
public interface IStudioSection
{
    string Title { get; }
    string Icon { get; }
    FrameworkElement View { get; }
    void Reload();
}

/// <summary>The visual designer of one system. Edits a working copy of the design with whole-design undo/redo
/// snapshots; "Save" shows the database migration plan, takes an automatic backup when existing data is affected,
/// applies the migration atomically and records a design version. Data is never dropped silently.</summary>
public sealed class StudioWindow : HhWindow, ISystemWindow, Infrastructure.Layout.ILayoutScope
{
    public SystemSession S { get; }
    public SystemDesign Design { get; private set; }
    public string SystemId => S.SystemId;
    /// <summary>Studio panel layouts are stored per system ({Root}/Layouts/studio-{id}.layout.json).</summary>
    public string LayoutScope => "studio-" + SystemId;
    private readonly Stack<string> _undo = new(), _redo = new();
    private string _savedJson;
    private const int MaxUndo = 100;
    private readonly ListBox _nav = new();
    private readonly TextBox _filter = new();
    private readonly ContentControl _host = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    private readonly Button _undoBtn, _redoBtn, _saveBtn;
    // Descriptors are cheap: create a designer only when it is first selected, then keep its editing state.
    private sealed record Section(string Title, string Icon, Type Designer, Func<IStudioSection> Create)
    {
        private IStudioSection? _value;
        internal IStudioSection Value => _value ??= Create();
        internal string Key { get; } = Kit.SearchKey(Title);
    }
    private readonly List<Section> _sections = [];
    /// <summary>Raised after undo/redo/save replaced the design; sections reload.</summary>
    public event Action? DesignReplaced;

    public StudioWindow(SystemSession session) : base(session.Sys.Context.Info.Name, 1440, 900)
    {
        S = session;
        session.User.Demand(SystemPermission.Design);
        SystemSessions.Attach(session, this);
        WindowState = WindowState.Maximized;
        Design = session.Sys.Context.CloneDesign();
        _savedJson = Json.Serialize(Design, false);
        Title = $"الاستوديو — {session.Sys.Context.Info.Name} — {Brand.Name}";

        _saveBtn = Ui.Btn("💾 حفظ وتطبيق", Save, "Hh.PrimaryButton", "حفظ التصميم وتطبيق التغييرات على قاعدة البيانات (Ctrl+S)");
        _undoBtn = Ui.Btn("↶ تراجع", Undo, tooltip: "Ctrl+Z");
        _redoBtn = Ui.Btn("↷ إعادة", Redo, tooltip: "Ctrl+Y");
        var run = Ui.Btn("▶ تشغيل", OpenRuntime, tooltip: "فتح بيئة التشغيل (التصميم المحفوظ)");
        Grid? body = null;
        var navToggle = Ui.Btn("☰", () => { if (body is not null) Infrastructure.Layout.LayoutKit.ToggleSide(body); }, tooltip: "إخفاء/إظهار قائمة الأقسام (Ctrl+B)");
        var layouts = Ui.Btn("🗂 التخطيطات", () => Infrastructure.Layout.LayoutManagerDialog.Show(LayoutScope), tooltip: "حفظ تخطيطات اللوحات وتبديلها واستيرادها وتصديرها وإعادة تعيينها");
        AutomationProperties.SetName(navToggle, "إظهار أو إخفاء الأقسام");
        Kit.LiveStatus(_status);
        var history=new List<ListBoxItem>(); int cursor=-1; bool traveling=false;
        var back=Ui.Btn("رجوع",()=>Travel(-1),tooltip:"الاستوديو السابق · Alt + Left");
        var forward=Ui.Btn("تقدم",()=>Travel(1),tooltip:"الاستوديو التالي · Alt + Right");
        void Travel(int delta)
        {
            var next=cursor+delta;if(next<0 || next>=history.Count)return;
            traveling=true;
            try{_filter.Clear();cursor=next;_nav.SelectedItem=history[next];_nav.ScrollIntoView(history[next]);}
            finally{traveling=false;}
        }
        CancellationTokenSource? inspection=null;
        Closed+=(_,_)=>inspection?.Cancel();
        var diagnose=Ui.Btn("فحص المحركات",()=>
        {
            if(inspection!=null){inspection.Cancel();return;}
            _=Ui.RunAsync(async ()=>
            {
                using var token=new CancellationTokenSource();inspection=token;
                _status.Text="يجري فحص النظام محلياً. اضغط فحص المحركات للإلغاء.";
                try
                {
                    var result=await S.Sys.Diagnostics.InspectAsync(S.User,token.Token);
                    if(IsVisible&&!token.IsCancellationRequested)Ui.Info(result.Summary(),"تشخيص المحركات والنظام المحفوظ");
                }
                catch(OperationCanceledException){_status.Text="ألغي الفحص.";}
                finally{inspection=null;if(!token.IsCancellationRequested)_status.Text="";UpdateState();}
            },"فحص المحركات");
        },tooltip:"فحص القاعدة والعلاقات والمخطط والتدقيق والعمليات المحفوظة دون تعديلها");
        var bar = Kit.Tools(navToggle,back,forward, _saveBtn, _undoBtn, _redoBtn, run, layouts, diagnose, _status);
        bar.Margin = new Thickness(10, 8, 10, 8);
        var barBorder = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        barBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        barBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");

        _sections.AddRange([
            new Section("البيانات", "🗄", typeof(DataDesigner), () => new DataDesigner(this)),
            new Section("الشاشات", "🖥", typeof(ScreenDesigner), () => new ScreenDesigner(this)),
            new Section("النماذج", "🧾", typeof(FormsDesigner), () => new FormsDesigner(this)),
            new Section("التنقل", "☰", typeof(NavigationDesigner), () => new NavigationDesigner(this)),
            new Section("الثيم والهوية", "🎨", typeof(ThemeDesigner), () => new ThemeDesigner(this)),
            new Section("القواعد", "⚖", typeof(RulesDesigner), () => new RulesDesigner(this)),
            new Section("سير العمل", "🔀", typeof(WorkflowsDesigner), () => new WorkflowsDesigner(this)),
            new Section("استوديو الكتل", "🧩", typeof(BlockStudio), () => new BlockStudio(this)),
            new Section("التقارير", "📄", typeof(ReportsDesigner), () => new ReportsDesigner(this)),
            new Section("الاستعلامات", "🔗", typeof(QueriesDesigner), () => new QueriesDesigner(this)),
            new Section("لوحات المعلومات", "📊", typeof(DashboardsDesigner), () => new DashboardsDesigner(this)),
            new Section("المستخدمون والصلاحيات", "🔐", typeof(SecurityDesigner), () => new SecurityDesigner(this)),
            new Section("الإصدارات", "🕘", typeof(VersionsDesigner), () => new VersionsDesigner(this)),
            new Section("إعدادات النظام", "⚙", typeof(SettingsDesigner), () => new SettingsDesigner(this)),
            new Section("المساعد الذكي", "✨", typeof(SmartBuilder), () => new SmartBuilder(this)),
            new Section("استوديو العلاقات", "⇄", typeof(RelationshipStudio), () => new RelationshipStudio(this)),
            new Section("تصحيح الكتل", "🐛", typeof(BlockDebugger), () => new BlockDebugger(this)),
            new Section("البيئة الموحدة", "🧭", typeof(UnifiedDesignEnvironment), () => new UnifiedDesignEnvironment(this)),
            new Section(ComplexOperationsStudio.Caption, ComplexOperationsStudio.Glyph, typeof(ComplexOperationsStudio), () => new ComplexOperationsStudio(this))
        ]);
        AutomationProperties.SetName(_nav, "أقسام الاستوديو");
        foreach (var s in _sections)
        {
            var item = new ListBoxItem { Content = new TextBlock { Text = $"{s.Icon}  {s.Title}", TextWrapping = TextWrapping.Wrap }, Tag = s, Padding = new Thickness(10, 7, 10, 7) };
            AutomationProperties.SetName(item, s.Title);
            _nav.Items.Add(item);
        }
        var current = Ui.Text("", 16, true, wrap: true);
        current.Margin = new Thickness(14, 6, 14, 6);
        current.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
        _nav.SelectionChanged += (_, _) =>
        {
            if (_nav.SelectedItem is not ListBoxItem { Tag: Section sec } active) return;
            if(!traveling && (cursor<0 || history[cursor]!=active))
            {
                history.RemoveRange(cursor+1,history.Count-1-cursor);history.Add(active);
                if(history.Count>80)history.RemoveAt(0);cursor=history.Count-1;
            }
            back.IsEnabled=cursor>0;forward.IsEnabled=cursor+1<history.Count;
            current.Text = $"{sec.Icon}  {sec.Title}   /   {S.Sys.Context.Info.Name}";
            _host.Content = Ui.Text("تعذر عرض القسم. اختر قسماً آخر ثم أعد المحاولة.", muted: true, wrap: true);
            Ui.Run(() => { S.Sys.LoadStudio(S.User,sec.Value.Reload); _host.Content = sec.Value.View; }, "تحميل القسم");
        };
        var sidebar = new DockPanel { FlowDirection = FlowDirection.RightToLeft };
        _filter.SetResourceReference(StyleProperty, "Hh.StudioSearch");
        Hint.SetText(_filter, "بحث الأقسام…");
        _filter.ToolTip = "Ctrl+K للبحث، Enter للفتح، Esc للمسح";
        AutomationProperties.SetName(_filter, "بحث في أقسام الاستوديو");
        AutomationProperties.SetAcceleratorKey(_filter, "Ctrl+K");
        var matches = new TextBlock { Margin = new Thickness(8, 0, 8, 6), Visibility = Visibility.Collapsed };
        Kit.LiveStatus(matches);
        _filter.TextChanged += (_, _) =>
        {
            var key = Kit.SearchKey(_filter.Text);
            int count = 0;
            foreach (ListBoxItem item in _nav.Items)
            {
                var section = (Section)item.Tag;
                var show = section.Key.Contains(key, StringComparison.OrdinalIgnoreCase) || section.Designer.Name.Contains(key, StringComparison.OrdinalIgnoreCase);
                item.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show) count++;
            }
            matches.Visibility = key.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            matches.Text = count == 0 ? "لا توجد أقسام مطابقة" : $"الأقسام المطابقة: {count}";
            if (count > 0) _nav.ScrollIntoView(_nav.Items.OfType<ListBoxItem>().First(i => i.Visibility == Visibility.Visible));
        };
        _filter.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { _filter.Clear(); e.Handled = true; }
            else if (e.Key is Key.Enter or Key.Down && _nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Visibility == Visibility.Visible) is { } first)
            {
                _nav.SelectedItem = first;
                _nav.ScrollIntoView(first);
                first.Focus(); e.Handled = true;
            }
        };
        DockPanel.SetDock(_filter, Dock.Top); DockPanel.SetDock(matches, Dock.Top);
        sidebar.Children.Add(_filter); sidebar.Children.Add(matches); sidebar.Children.Add(_nav);
        var navBorder = new Border { Child = sidebar, BorderThickness = new Thickness(1, 0, 1, 0) };
        navBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        navBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        var root = new DockPanel();
        DockPanel.SetDock(barBorder, Dock.Top);
        var work = new DockPanel();
        DockPanel.SetDock(current, Dock.Top);
        work.Children.Add(current); work.Children.Add(_host);
        body = Infrastructure.Layout.LayoutKit.ResizableSide(navBorder, work, "studio/nav", 228, 160, 420);
        root.Children.Add(barBorder); root.Children.Add(body);
        Content = root;
        _nav.SelectedIndex = 0;
        UpdateState();

        PreviewKeyDown += (_, e) =>
        {
            if(Keyboard.Modifiers==ModifierKeys.Alt && e.SystemKey is Key.Left or Key.Right && e.OriginalSource is not (TextBox or RichTextBox or PasswordBox))
            {Travel(e.SystemKey==Key.Left?-1:1);e.Handled=true;return;}
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.K)
            {
                OpenCommandPalette(); e.Handled = true; return;
            }
            if (e.OriginalSource is TextBox or RichTextBox or PasswordBox) return;
            if (e.Key == Key.Z) { Ui.Run(Undo); e.Handled = true; }
            else if (e.Key == Key.Y) { Ui.Run(Redo); e.Handled = true; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.S || Keyboard.Modifiers != ModifierKeys.Control) return;
            // Inspector text is committed on focus loss, before the save snapshot.
            if (Keyboard.FocusedElement is TextBox) _saveBtn.Focus();
            Ui.Run(Save, "حفظ التصميم"); e.Handled = true;
        };
        Closing += (_, e) =>
        {
            if (!IsDirty) return;
            var choice = Ui.Choose("تغييرات غير محفوظة", "يوجد تعديلات على التصميم لم تُحفظ. ماذا تريد؟", ["حفظ وتطبيق ثم إغلاق", "إغلاق دون حفظ", "إلغاء"], x => x);
            if (choice == "حفظ وتطبيق ثم إغلاق") { Ui.Run(Save, "حفظ التصميم"); if (IsDirty) e.Cancel = true; }
            else if (choice != "إغلاق دون حفظ") e.Cancel = true;
        };
        AppHost.Log("Studio").LogInformation("فتح الاستوديو للنظام {Id} بواسطة {User}", SystemId, session.User.UserName);
    }

    public bool IsDirty => Json.Serialize(Design, false) != _savedJson;

    /// <summary>Applies a design change as one undoable step.</summary>
    public void Change(string description, Action mutate)
    {
        var before = Json.Serialize(Design, false);
        try { mutate(); }
        catch
        {
            // Never retain half of a failed multi-element design command.
            if (Json.Serialize(Design, false) != before) Replace(before);
            throw;
        }
        if (Json.Serialize(Design, false) == before) return;
        _undo.Push(before);
        Trim();
        _redo.Clear();
        _status.Text = "آخر تعديل: " + description;
        UpdateState();
    }

    /// <summary>Activates a studio section by its exact title (cross-section navigation, e.g. the query studio sends the user to the data designer). Returns false when no such section exists.</summary>
    public bool ShowSection(string title)
    {
        foreach (ListBoxItem item in _nav.Items)
            if (item.Tag is Section sec && sec.Title == title) { _nav.SelectedItem = item; return true; }
        return false;
    }

    /// <summary>Records the current state as an undo point before an interactive edit (drag/resize/typing); call <see cref="Commit"/> afterwards.</summary>
    public string BeginEdit() => Json.Serialize(Design, false);

    public void Commit(string snapshot, string description)
    {
        if (Json.Serialize(Design, false) == snapshot) return;
        _undo.Push(snapshot); Trim(); _redo.Clear();
        _status.Text = "آخر تعديل: " + description;
        UpdateState();
    }

    private void Trim()
    {
        if (_undo.Count <= MaxUndo) return;
        var keep = _undo.Take(MaxUndo).Reverse().ToList();
        _undo.Clear();
        foreach (var k in keep) _undo.Push(k);
    }

    private void Replace(string json)
    {
        Design = Json.Deserialize<SystemDesign>(json);
        DesignReplaced?.Invoke();
        if (_nav.SelectedItem is ListBoxItem { Tag: Section sec }) sec.Value.Reload();
        UpdateState();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(Json.Serialize(Design, false));
        Replace(_undo.Pop());
        _status.Text = "تم التراجع";
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(Json.Serialize(Design, false));
        Replace(_redo.Pop());
        _status.Text = "تمت الإعادة";
    }

    public void UpdateState()
    {
        _undoBtn.IsEnabled = _undo.Count > 0;
        _redoBtn.IsEnabled = _redo.Count > 0;
        var dirty = IsDirty;
        _saveBtn.Content = dirty ? "💾 حفظ وتطبيق •" : "💾 حفظ وتطبيق";
        if (!dirty && _status.Text.Length == 0) _status.Text = "كل التغييرات محفوظة";
    }

    /// <summary>Shows the migration plan, backs up when existing data changes, applies atomically, records a version.</summary>
    public void Save()
    {
        if (!IsDirty) { _status.Text = "لا توجد تغييرات لحفظها."; return; }
        var ctx = S.Sys.Context;
        var plan = ctx.Schema.Plan(Design);
        if (!plan.CanApply) { Ui.Error("لا يمكن تطبيق التصميم:\n\n" + string.Join("\n", plan.Errors), "أخطاء في التصميم"); return; }
        if (plan.HasChanges && !ConfirmPlan(plan)) return;
        if (plan.RequiresBackup)
        {
            var b = AppHost.Platform.Backup(AppHost.S, SystemId, "pre-migration", note: "تلقائي قبل تعديل بنية البيانات من الاستوديو");
            _status.Text = "تم أخذ نسخة أمان: " + System.IO.Path.GetFileName(b.Path);
        }
        ctx.SaveDesign(Design, S.User, applySchema: true, approvedPlan: plan);
        S.Sys.Versions.Create(S.User, $"حفظ من الاستوديو {DateTime.Now:yyyy-MM-dd HH:mm}", plan.HasChanges ? plan.Summary : "تعديلات على الواجهة/المنطق", "auto");
        S.Sys.Audit.Write(S.User, "حفظ التصميم", newValues: new { Changes = plan.Steps.Count, plan.Summary }, source: "الاستوديو");
        Design = ctx.CloneDesign();
        _savedJson = Json.Serialize(Design, false);
        _status.Text = $"تم الحفظ والتطبيق ({DateTime.Now:HH:mm})";
        DesignReplaced?.Invoke();
        if (_nav.SelectedItem is ListBoxItem { Tag: Section sec }) sec.Value.Reload();
        UpdateState();
        ReloadRuntimeWindows();
    }

    /// <summary>Discards the in-memory design (and undo history) and reloads the saved design, e.g. after a version restore.</summary>
    public void ReloadFromDisk(string status)
    {
        Design = S.Sys.Context.CloneDesign();
        _savedJson = Json.Serialize(Design, false);
        _undo.Clear(); _redo.Clear();
        _status.Text = status;
        DesignReplaced?.Invoke();
        if (_nav.SelectedItem is ListBoxItem { Tag: Section sec }) sec.Value.Reload();
        UpdateState();
        ReloadRuntimeWindows();
    }

    public bool ConfirmPlan(MigrationPlan plan)
    {
        var w = new HhWindow("مراجعة تغييرات قاعدة البيانات", 760, 560, true);
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(Ui.Title("سيتم تطبيق التغييرات التالية على بنية قاعدة البيانات"));
        body.Children.Add(Ui.Text(plan.Summary, 13, wrap: true));
        if (plan.Warnings.Count > 0)
        {
            var warn = Ui.Text("⚠ " + string.Join("\n⚠ ", plan.Warnings), 13, wrap: true);
            warn.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
            body.Children.Add(warn);
        }
        if (plan.RequiresBackup) body.Children.Add(Ui.Text("بعض التغييرات تمس بيانات موجودة؛ ستُؤخذ نسخة احتياطية تلقائياً قبل التطبيق. لا يتم حذف أي عمود فعلياً، بل يُعاد تسميته ويُحتفظ ببياناته.", 12, muted: true, wrap: true));
        var sql = new TextBox { Text = plan.SqlPreview, IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FlowDirection = FlowDirection.LeftToRight, Height = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Children.Add(new Expander { Header = "عرض أوامر SQL المولدة (للمراجعة فقط)", Content = sql });
        var ok = false;
        body.Children.Add(Ui.Row(Ui.Btn("تطبيق", () => { ok = true; w.DialogResult = true; }, "Hh.PrimaryButton"), Ui.Btn("إلغاء", () => w.DialogResult = false)));
        w.Content = new ScrollViewer { Content = body };
        w.ShowDialog();
        return ok;
    }

    private void ReloadRuntimeWindows()
    {
        var open = Application.Current.Windows.OfType<Runtime.RuntimeWindow>().Where(w => w.SystemId == SystemId).ToList();
        if (open.Count == 0) return;
        if (!Ui.Confirm("بيئة التشغيل مفتوحة لهذا النظام. إعادة تحميلها لتظهر التغييرات؟", "تحديث بيئة التشغيل", yes: "إعادة التحميل", no: "لاحقاً")) return;
        foreach (var w in open)
        {
            var fresh = new Runtime.RuntimeWindow(S);
            fresh.Show();
            w.Close();
        }
    }

    private void OpenRuntime()
    {
        if (IsDirty && Ui.Confirm("يوجد تغييرات غير محفوظة. حفظها وتطبيقها قبل التشغيل؟", "تشغيل", yes: "حفظ ثم تشغيل", no: "تشغيل المحفوظ"))
        {
            Save();
            if (IsDirty) return;
        }
        var existing = Application.Current.Windows.OfType<Runtime.RuntimeWindow>().FirstOrDefault(w => w.SystemId == SystemId);
        if (existing is not null) { existing.Activate(); return; }
        new Runtime.RuntimeWindow(S).Show();
    }

    /// <summary>Ctrl+K Command Palette (studio flavour): every section + quick actions, keyboard-first.</summary>
    private void OpenCommandPalette()
    {
        var items = new List<CommandPalette.CommandPaletteItem>();
        foreach (var sec in _sections)
        {
            var section = sec;
            items.Add(new CommandPalette.CommandPaletteItem(
                $"studio:{section.Designer.Name}", section.Title, "قسم الاستوديو",
                CommandPalette.PaletteCategories.Studio, null, null, 50,
                _ =>
                {
                    var target = _nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, section));
                    if (target is not null) { _nav.SelectedItem = target; _nav.ScrollIntoView(target); }
                    return Task.CompletedTask;
                }));
        }
        items.Add(new CommandPalette.CommandPaletteItem("studio:appearance", "فتح تخصيص المظهر والواجهة", "الألوان والخطوط والكثافة والمعاينة الحية",
            CommandPalette.PaletteCategories.Actions, null, "palette", 50,
            _ => { Ui.Run(() => new Manager.AppearanceWindow(AppHost.Paths.Root) { Owner = this }.Show()); return Task.CompletedTask; }));
        items.Add(new CommandPalette.CommandPaletteItem("studio:ai", "فتح المساعد الذكي", "بناء الأنظمة بالوصف النصي",
            CommandPalette.PaletteCategories.Actions, null, "wand", 50,
            _ =>
            {
                var target = _nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is Section sec && sec.Designer == typeof(SmartBuilder));
                if (target is not null) { _nav.SelectedItem = target; _nav.ScrollIntoView(target); }
                return Task.CompletedTask;
            }));
        var palette = new CommandPalette.CommandPaletteWindow(
        [
            new CommandPalette.StaticPaletteProvider(CommandPalette.PaletteCategories.Studio, 0, items)
        ]) { Owner = this };
        if (palette.ShowDialog() == true && palette.Chosen is { } chosen)
        {
            CommandPalette.CommandPaletteRecent.Record(chosen.Id, chosen.Title, chosen.Category);
            Ui.Run(() => _ = chosen.ExecuteAsync(default), "لوحة الأوامر");
        }
    }

    /// <summary>Navigates to a section by type (e.g. "edit this form" from the data designer).</summary>
    public T Show<T>() where T : class, IStudioSection
    {
        var item = _nav.Items.OfType<ListBoxItem>().First(i => i.Tag is Section sec && sec.Designer == typeof(T));
        _filter.Clear();
        _nav.SelectedItem = item;
        _nav.ScrollIntoView(item);
        return (T)((Section)item.Tag).Value;
    }
}
