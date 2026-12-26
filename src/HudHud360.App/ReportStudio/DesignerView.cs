using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Layouts;
using HudHud360.Reporting.Layout;

namespace HudHud360.App.ReportStudio;

/// <summary>
/// Visual report designer (spec §2): real page with margins and rulers, free placement in bands, drag/drop from the toolbox,
/// multi-select, move/resize with grid and smart guides, align/distribute, group, z-order, lock/hide, copy/paste/duplicate,
/// format painter, undo/redo, layers tree and a full property inspector. The page itself is rendered by the report engine.
/// </summary>
public sealed class DesignerView : DockPanel
{
    private readonly ReportServices _rs;
    private readonly DesignSession _ds;
    private readonly DesignSurface _surface;
    private readonly LayoutInspector _inspector;
    private readonly TreeView _layers = new() { MinHeight = 200 };
    private readonly ScrollViewer _canvasScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _status = Ui.Text("", 12, muted: true);
    private readonly TextBlock _pointer = Ui.Text("", 12, muted: true);
    private readonly TextBlock _title = Ui.Text("", 15, bold: true);
    private readonly Button _undo, _redo, _save;
    private readonly DispatcherTimer _renderTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly Action<ReportDesignDoc>? _openPreview;
    private int _renderVersion;
    private LayoutResult? _last;
    private string? _clipboard;
    private bool _syncingTree;

    public ReportDesignDoc Doc => _ds.Doc;
    public bool Dirty => _ds.Dirty;

    public DesignerView(ReportServices rs, ReportDesignDoc doc, Action<ReportDesignDoc>? openPreview = null)
    {
        _rs = rs; _openPreview = openPreview;
        _ds = new DesignSession(doc);
        _surface = new DesignSurface(_ds);
        _inspector = new LayoutInspector(rs, _ds, _surface);
        _undo = Ui.Btn("↶", () => { _ds.Undo(); }, tooltip: "تراجع (Ctrl+Z)");
        _redo = Ui.Btn("↷", () => { _ds.Redo(); }, tooltip: "إعادة (Ctrl+Y)");
        _save = Ui.Btn("💾 حفظ", Save, "Hh.PrimaryButton", "حفظ (Ctrl+S) — كل حفظ ينشئ إصداراً يمكن استعادته");

        // ---------------- toolbar
        var zoom = ReportUi.Combo([0.5, 0.75, 1.0, 1.25, 1.5, 2.0], 1.0, z => $"{z * 100:0}%", z => { _surface.Zoom = z; ScheduleRender(); });
        var bands = new ComboBox { MinWidth = 120 };
        bands.Items.Add(new ComboBoxItem { Content = "＋ شريط…", IsEnabled = false });
        foreach (var k in Enum.GetValues<BandKind>()) bands.Items.Add(new ComboBoxItem { Content = ReportUi.Label(k), Tag = k });
        bands.SelectedIndex = 0;
        bands.SelectionChanged += (_, _) => { if (bands.SelectedItem is ComboBoxItem { Tag: BandKind k }) { var b = _ds.AddBand(k); _surface.SelectBand(b.Id); bands.SelectedIndex = 0; } };
        IEnumerable<string> Sel() => _surface.Selection.ToList();
        var bar = new WrapPanel { Margin = new Thickness(8, 6, 8, 4) };
        foreach (var x in new UIElement[]
        {
            _save, Ui.Btn("حفظ باسم…", SaveAs), Ui.Btn("الإصدارات…", Versions), Ui.Btn("⭐ افتراضي", SetDefault, tooltip: "اجعل هذا التصميم الافتراضي لهذا الجدول/التقرير"),
            Ui.Btn("تصدير…", ExportDesign, tooltip: "ملف .hhreport (التصميم والصور، بلا بيانات)"), Sep(),
            _undo, _redo, Sep(),
            Ui.Btn("✂", () => { _clipboard = _ds.Copy(Sel()); _ds.Delete(Sel()); }, tooltip: "قص (Ctrl+X)"),
            Ui.Btn("⧉", () => _clipboard = _ds.Copy(Sel()), tooltip: "نسخ (Ctrl+C)"),
            Ui.Btn("📋", Paste, tooltip: "لصق (Ctrl+V)"),
            Ui.Btn("⎘", () => _surface.Select(_ds.Duplicate(Sel()).Select(e => e.Id)), tooltip: "تكرار (Ctrl+D)"),
            Ui.Btn("🗑", () => _ds.Delete(Sel()), tooltip: "حذف (Delete)"), Sep(),
            Ui.Btn("⤒", () => _ds.Align(Sel(), AlignKind.Top), tooltip: "محاذاة للأعلى"), Ui.Btn("⇤", () => _ds.Align(Sel(), AlignKind.Left), tooltip: "محاذاة لليسار"),
            Ui.Btn("⇥", () => _ds.Align(Sel(), AlignKind.Right), tooltip: "محاذاة لليمين"), Ui.Btn("↔", () => _ds.Align(Sel(), AlignKind.CenterH), tooltip: "توسيط أفقي"),
            Ui.Btn("⇹", () => _ds.Distribute(Sel(), true), tooltip: "توزيع أفقي"), Ui.Btn("⇳", () => _ds.Distribute(Sel(), false), tooltip: "توزيع رأسي"), Sep(),
            Ui.Btn("▣", () => _ds.Group(Sel()), tooltip: "تجميع (Ctrl+G)"), Ui.Btn("▢", () => _ds.Ungroup(Sel()), tooltip: "فك التجميع (Ctrl+Shift+G)"),
            Ui.Btn("⬆", () => _ds.Order(Sel(), ZOrder.Front), tooltip: "إلى الأمام"), Ui.Btn("⬇", () => _ds.Order(Sel(), ZOrder.Back), tooltip: "إلى الخلف"),
            Ui.Btn("🔒", () => _ds.SetLocked(Sel(), !Sel().Select(id => _ds.Find(id)?.Element.Locked ?? false).FirstOrDefault()), tooltip: "قفل/فك القفل"),
            Ui.Btn("🖌", ArmPainter, tooltip: "نسخ التنسيق: حدد عنصراً ثم اضغط هنا ثم انقر العنصر الهدف"), Sep(),
            bands, zoom,
            ReportUi.Check("الشبكة", true, v => { _surface.ShowGrid = v; _surface.InvalidateVisual(); }),
            ReportUi.Check("الالتقاط", true, v => _ds.SnapToGrid = v), Sep(),
            Ui.Btn("✔ تحقق", Validate, tooltip: "فحص التداخل والخروج عن الحدود والحقول والصيغ"),
            Ui.Btn("👁 معاينة", Preview, "Hh.PrimaryButton", "معاينة ببيانات حقيقية (F5)"),
        }) bar.Children.Add(x);
        var head = new StackPanel { Children = { new DockPanel { Margin = new Thickness(10, 6, 10, 0), Children = { _title } }, bar } };
        DockPanel.SetDock(head, Dock.Top);
        Children.Add(head);

        var statusBar = new DockPanel { Margin = new Thickness(10, 2, 10, 4) };
        DockPanel.SetDock(_pointer, Dock.Right);
        statusBar.Children.Add(_pointer); statusBar.Children.Add(_status);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        Children.Add(statusBar);

        // ---------------- left: toolbox + layers
        var toolbox = new WrapPanel { Margin = new Thickness(6) };
        foreach (var k in Enum.GetValues<ElementKind>())
        {
            var b = new Button { Content = new TextBlock { Text = ReportUi.Glyph(k) + "  " + ReportUi.Label(k), FontSize = 12 }, Margin = new Thickness(2), Padding = new Thickness(6, 3, 6, 3), Tag = k, ToolTip = "انقر للإضافة أو اسحب إلى الصفحة" };
            Point? down = null;
            b.PreviewMouseLeftButtonDown += (_, e) => down = e.GetPosition(b);
            b.PreviewMouseMove += (_, e) =>
            {
                if (down is { } d && e.LeftButton == MouseButtonState.Pressed && (Math.Abs(e.GetPosition(b).X - d.X) > 4 || Math.Abs(e.GetPosition(b).Y - d.Y) > 4))
                {
                    down = null;
                    DragDrop.DoDragDrop(b, new DataObject("hh-element", k), DragDropEffects.Copy);
                }
            };
            b.Click += (_, _) => AddElement(k);
            toolbox.Children.Add(b);
        }
        var left = new DockPanel { Width = 250 };
        var tbHeader = ReportUi.Section("العناصر");
        tbHeader.Margin = new Thickness(8, 6, 8, 0);
        var lyHeader = ReportUi.Section("الأشرطة والطبقات");
        lyHeader.Margin = new Thickness(8, 6, 8, 0);
        var find = new TextBox { Margin = new Thickness(8, 6, 8, 0) };
        Hint.SetText(find, "🔍 بحث في العناصر");
        var noMatch = Ui.Text("لا توجد عناصر مطابقة", muted: true);
        noMatch.Visibility = Visibility.Collapsed;
        find.TextChanged += (_, _) =>
        {
            var term = Core.Localization.CaptionSearch.Key(find.Text);
            var count = 0;
            foreach (Button btn in toolbox.Children)
            {
                var kind = (ElementKind)btn.Tag;
                var match = Core.Localization.CaptionSearch.Matches($"{ReportUi.Label(kind)} {kind}", term);
                btn.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                if (match) count++;
            }
            noMatch.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        var toolboxScroll = new ScrollViewer { MaxHeight = 230, Content = toolbox, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var leftTop = new StackPanel { Children = { tbHeader, find, toolboxScroll, noMatch, lyHeader } };
        DockPanel.SetDock(leftTop, Dock.Top);
        left.Children.Add(leftTop);
        left.Children.Add(_layers);
        _layers.SelectedItemChanged += (_, _) =>
        {
            if (_syncingTree) return;
            switch ((_layers.SelectedItem as TreeViewItem)?.Tag)
            {
                case LayoutElement e: _surface.Select([e.Id]); var r = _surface.Bounds(e.Id); if (!r.IsEmpty) _surface.BringIntoView(r); break;
                case LayoutBand b: _surface.SelectBand(b.Id); break;
                case "report": _surface.SelectBand(null); break;
            }
        };
        DockPanel.SetDock(left, Dock.Left);
        Children.Add(left);

        // ---------------- right: inspector
        var right = new ScrollViewer { Width = 330, Content = _inspector, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(right, Dock.Right);
        Children.Add(right);

        // ---------------- centre: page
        _canvasScroll.Content = _surface;
        Children.Add(_canvasScroll);

        _ds.Changed += () => { RefreshChrome(); ScheduleRender(); };
        _surface.SelectionChanged += () => { _inspector.Refresh(); SyncTree(); };
        _surface.EditTextRequested += EditText;
        _surface.PointerMm += (x, y) => _pointer.Text = $"X {x:0.0}  Y {y:0.0} مم";
        _renderTimer.Tick += (_, _) => { _renderTimer.Stop(); _ = Render(); };
        PreviewKeyDown += OnKey;
        Loaded += (_, _) => { RefreshChrome(); _ = Render(); _surface.Focus(); };
        Unloaded += (_, _) => _renderTimer.Stop();
    }

    private static FrameworkElement Sep() => new Border { Width = 1, Margin = new Thickness(6, 4, 6, 4), Background = System.Windows.Media.Brushes.Gray, Opacity = 0.4 };

    private void RefreshChrome()
    {
        _title.Text = $"✎ {_ds.Doc.Name}{(_ds.Dirty ? " •" : "")}   —   {ReportUi.Label(_ds.Doc.Scope)}{(_ds.Doc.Version > 0 ? $"   الإصدار {_ds.Doc.Version}" : "")}";
        _undo.IsEnabled = _ds.CanUndo; _redo.IsEnabled = _ds.CanRedo;
        _save.IsEnabled = _ds.Doc.Scope != DesignScope.Global || ReportLibrary.CanManageGlobal(_rs.User) || ReportLibrary.CanDesignPersonal(_rs.User);
        _inspector.Refresh();
        BuildTree();
    }

    private void ScheduleRender() { _renderTimer.Stop(); _renderTimer.Start(); }

    /// <summary>Lays out and rasterizes the design page in the background (same engine and renderer as preview/PDF/print).</summary>
    private async Task Render()
    {
        var version = ++_renderVersion;
        var doc = Json.DeepClone(_ds.Doc);
        var zoom = _surface.Zoom;
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        var dpi = (int)Math.Clamp(96 * zoom * scale, 48, 300);
        try
        {
            var (design, png) = await Task.Run(() =>
            {
                var r = _rs.Generator.DesignView(_rs.User, doc);
                return (r, PageRenderer.Images(r, [0], dpi).First());
            });
            if (version != _renderVersion) return;
            _last = design;
            _surface.SetDesign(design, ReportUi.Png(png));
            var warnings = design.Warnings.Count(w => w.Kind is WarningKind.OutOfArea or WarningKind.Overlap or WarningKind.Overflow or WarningKind.OutsideSafeArea);
            _status.Text = warnings == 0 ? "✔ لا تنبيهات تخطيط." : $"⚠ {warnings} تنبيه تخطيط — اضغط «تحقق» للتفاصيل.";
        }
        catch (Exception ex) when (ex is HudHudException or InvalidOperationException or ArgumentException)
        {
            if (version == _renderVersion) _status.Text = "تعذر رسم التصميم: " + ex.Message;
        }
    }

    private void BuildTree()
    {
        _syncingTree = true;
        _layers.Items.Clear();
        var root = new TreeViewItem { Header = "📄 " + (string.IsNullOrWhiteSpace(_ds.Layout.Title) ? _ds.Doc.Name : _ds.Layout.Title), Tag = "report", IsExpanded = true };
        foreach (var b in _ds.Layout.Bands)
        {
            var bi = new TreeViewItem { Header = $"{(b.Visible ? "▤" : "⊘")} {(string.IsNullOrWhiteSpace(b.Name) ? ReportUi.Label(b.Kind) : b.Name)}  ({b.HeightMm:0} مم)", Tag = b, IsExpanded = true };
            foreach (var e in b.Elements.OrderByDescending(x => x.Z))
                bi.Items.Add(new TreeViewItem { Header = $"{ReportUi.Glyph(e.Kind)} {(string.IsNullOrWhiteSpace(e.Name) ? ReportUi.Label(e.Kind) : e.Name)}{(e.Hidden ? "  ⊘" : "")}{(e.Locked ? "  🔒" : "")}{(e.GroupId is not null ? "  ▣" : "")}", Tag = e });
            root.Items.Add(bi);
        }
        _layers.Items.Add(root);
        _syncingTree = false;
        SyncTree();
    }

    private void SyncTree()
    {
        _syncingTree = true;
        var id = _surface.Selection.FirstOrDefault();
        foreach (TreeViewItem root in _layers.Items)
            foreach (TreeViewItem band in root.Items)
            {
                if (id is null && band.Tag is LayoutBand b && b.Id == _surface.SelectedBand) band.IsSelected = true;
                foreach (TreeViewItem el in band.Items) if (el.Tag is LayoutElement e && e.Id == id) el.IsSelected = true;
            }
        _syncingTree = false;
    }

    // ------------------------------------------------------------------ editing commands
    private string TargetBand() =>
        _surface.SelectedBand ?? _ds.Layout.Bands.FirstOrDefault(b => b.Kind is BandKind.ReportHeader)?.Id ?? _ds.Layout.Bands.FirstOrDefault(b => b.Kind == BandKind.Detail)?.Id
        ?? _ds.AddBand(BandKind.ReportHeader).Id;

    private void AddElement(ElementKind k)
    {
        var e = _ds.Add(TargetBand(), k, 4, 2);
        _surface.Select([e.Id]);
    }

    private void Paste()
    {
        if (_clipboard is null) return;
        var pasted = _ds.Paste(_clipboard, TargetBand());
        _surface.Select(pasted.Select(p => p.Id));
    }

    private void ArmPainter()
    {
        if (_surface.Selection.Count != 1) { _status.Text = "حدد عنصراً واحداً مصدراً للتنسيق أولاً."; return; }
        _surface.PainterSource = _surface.Selection.First();
        _status.Text = "🖌 انقر العنصر الذي تريد نسخ التنسيق إليه.";
    }

    private void EditText(string id)
    {
        if (_ds.Find(id) is not { } f) return;
        if (f.Element.Kind is not (ElementKind.Text or ElementKind.Stamp or ElementKind.Checkbox or ElementKind.Icon or ElementKind.Field or ElementKind.PageNumber)) return;
        var t = Ui.Prompt("تحرير النص", "النص (يمكن استخدام الرموز مثل {print.date} و{page}):", f.Element.Text, multiline: true);
        if (t is not null) _ds.Update(id, "تحرير النص", e => e.Text = t);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox or ComboBox) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var sel = _surface.Selection.ToList();
        var step = shift ? 5 : (Keyboard.Modifiers & ModifierKeys.Alt) != 0 ? 0.1 : Math.Max(_ds.GridMm, 0.5);
        var snap = _ds.SnapToGrid;
        void Nudge(double dx, double dy) { _ds.SnapToGrid = step >= _ds.GridMm && snap; _ds.Move(sel, dx, dy); _ds.SnapToGrid = snap; }
        switch (e.Key)
        {
            case Key.Z when ctrl: _ds.Undo(); break;
            case Key.Y when ctrl: _ds.Redo(); break;
            case Key.S when ctrl: Save(); break;
            case Key.C when ctrl: _clipboard = _ds.Copy(sel); break;
            case Key.X when ctrl: _clipboard = _ds.Copy(sel); _ds.Delete(sel); break;
            case Key.V when ctrl: Paste(); break;
            case Key.D when ctrl: _surface.Select(_ds.Duplicate(sel).Select(x => x.Id)); break;
            case Key.G when ctrl && shift: _ds.Ungroup(sel); break;
            case Key.G when ctrl: _ds.Group(sel); break;
            case Key.A when ctrl: _surface.Select(_ds.Layout.Bands.Where(b => _surface.SelectedBand is null || b.Id == _surface.SelectedBand).SelectMany(b => b.Elements).Where(x => !x.Locked && !x.Hidden).Select(x => x.Id)); break;
            case Key.Delete: _ds.Delete(sel); break;
            case Key.Escape: _surface.PainterSource = null; _surface.Select([]); break;
            case Key.F5: Preview(); break;
            case Key.Left when sel.Count > 0: Nudge(-step, 0); break;
            case Key.Right when sel.Count > 0: Nudge(step, 0); break;
            case Key.Up when sel.Count > 0: Nudge(0, -step); break;
            case Key.Down when sel.Count > 0: Nudge(0, step); break;
            default: return;
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------ persistence
    private void Save() => Ui.Run(() =>
    {
        var before = _ds.Doc.Id;
        var saved = _rs.Library.Save(_rs.User, Json.DeepClone(_ds.Doc));
        _ds.MarkSaved(saved);
        RefreshChrome();
        _status.Text = saved.Id != before
            ? $"لا تملك تعديل التصميم الأصلي؛ حُفظت نسخة شخصية «{saved.Name}». الأصل لم يتغير."
            : $"✔ حُفظ الإصدار {saved.Version}.";
    }, "حفظ التصميم");

    private void SaveAs()
    {
        var name = Ui.Prompt("حفظ باسم", "اسم التصميم الجديد:", _ds.Doc.Name + " (نسخة)");
        if (string.IsNullOrWhiteSpace(name)) return;
        var scopes = new List<DesignScope> { DesignScope.Personal };
        if (ReportLibrary.CanManageSystem(_rs.User)) scopes.Add(DesignScope.System);
        if (ReportLibrary.CanManageGlobal(_rs.User)) scopes.Add(DesignScope.Global);
        var scope = scopes.Count == 1 ? DesignScope.Personal : Ui.Choose("المستوى", "حفظ على مستوى:", scopes.Cast<object>().ToList(), o => ReportUi.Label((DesignScope)o)) is DesignScope s ? s : (DesignScope?)null;
        if (scope is null) return;
        Ui.Run(() => { var saved = _rs.Library.SaveAs(_rs.User, _ds.Doc, name.Trim(), scope.Value); _ds.MarkSaved(saved); RefreshChrome(); _status.Text = $"✔ حُفظ «{saved.Name}»."; }, "حفظ باسم");
    }

    private void Versions() => Ui.Run(() =>
    {
        if (_ds.Doc.Scope == DesignScope.Global) { Ui.Info("إصدارات القوالب العامة تُدار من مكتبة القوالب العامة."); return; }
        var list = _rs.Library.Versions(_rs.User, _ds.Doc.Id);
        if (list.Count == 0) { Ui.Info("احفظ التصميم أولاً."); return; }
        var pick = Ui.Choose("إصدارات التصميم", "اختر إصداراً لاستعادته (تُحفظ الاستعادة كإصدار جديد):", list.Select(v => (object)v).ToList(),
            o => { var v = ((int Version, DateTime At, string? By, string? Note))o; return $"الإصدار {v.Version} — {v.At.ToLocalTime():yyyy/MM/dd HH:mm} — {v.By} {v.Note}"; });
        if (pick is null) return;
        var ver = (((int Version, DateTime At, string? By, string? Note))pick).Version;
        if (_ds.Dirty && !Ui.Confirm("لديك تعديلات غير محفوظة ستُفقد. متابعة؟", danger: true)) return;
        var restored = _rs.Library.Restore(_rs.User, _ds.Doc.Id, ver);
        Replace(restored);
        _status.Text = $"✔ استُعيد الإصدار {ver} كإصدار جديد ({restored.Version}).";
    }, "الإصدارات");

    private void Replace(ReportDesignDoc d)
    {
        _surface.Select([]);
        _ds.Reset(d);
    }

    private void SetDefault() => Ui.Run(() =>
    {
        if (_ds.Dirty) Save();
        _rs.Library.SetDefault(_rs.User, _ds.Doc.Id);
        _status.Text = _ds.Doc.Scope == DesignScope.Personal ? "✔ أصبح افتراضياً لك." : "✔ أصبح التصميم الافتراضي للنظام.";
    }, "التصميم الافتراضي");

    private void ExportDesign()
    {
        if (_ds.Dirty && Ui.Confirm("حفظ التعديلات قبل التصدير؟")) Save();
        var path = Ui.SaveFile("تصميم تقرير|*.hhreport", _ds.Doc.Name + ".hhreport", "تصدير التصميم");
        if (path is null) return;
        Ui.Run(() => { _rs.Library.Export(_rs.User, _ds.Doc.Id, path); _status.Text = "✔ صُدّر التصميم إلى: " + path; }, "تصدير التصميم");
    }

    private void Validate()
    {
        var errors = LayoutValidator.Errors(_ds.Layout).ToList();
        var warnings = _last?.Warnings.ToList() ?? [];
        if (errors.Count == 0 && warnings.Count == 0) { Ui.Info("✔ التصميم سليم: لا أخطاء ولا تنبيهات تخطيط في صفحة التصميم.\nتنبيهات البيانات (نصوص طويلة، صفحات كثيرة) تظهر في المعاينة."); return; }
        var msg = (errors.Count > 0 ? "أخطاء تمنع الحفظ:\n• " + string.Join("\n• ", errors) + "\n\n" : "")
                  + (warnings.Count > 0 ? "تنبيهات:\n• " + string.Join("\n• ", warnings.Take(40).Select(w => $"[{ReportUi.Label(w.Kind)}] {w.Message}")) : "");
        Ui.Info(msg, "فحص التصميم");
        var first = warnings.FirstOrDefault(w => w.ElementId is not null);
        if (first?.ElementId is { } eid && _ds.Find(eid) is not null) _surface.Select([eid]);
    }

    private void Preview()
    {
        if (_ds.Layout.Data.TableId is null && !Ui.Confirm("التصميم بلا مصدر بيانات. معاينة الصفحات الثابتة فقط؟")) return;
        if (LayoutValidator.Errors(_ds.Layout).FirstOrDefault() is { } err) { Ui.Error("صحح أخطاء التصميم أولاً:\n" + err); return; }
        _openPreview?.Invoke(Json.DeepClone(_ds.Doc));
    }
}
