using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

/// <summary>Visual screen designer: multiple pages, toolbox with drag-and-drop, free-form canvas with move/resize,
/// grid snapping, multi-select, align/distribute, z-order, grouping, lock, copy/paste, layers tree, property inspector,
/// nested containers with Absolute/Grid/Stack/Dock/Wrap layouts, saved layouts and live preview.</summary>
public sealed partial class ScreenDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _screens = new() { MinHeight = 120, MaxHeight = 220 };
    private readonly TreeView _layers = new();
    private readonly StackPanel _inspector = new();
    private readonly Canvas _surface = new() { ClipToBounds = true, Focusable = true, FocusVisualStyle = null };
    private readonly Canvas _overlay = new() { IsHitTestVisible = true };
    private readonly Grid _stage = new();
    private readonly ScaleTransform _zoom = new(1, 1);
    private readonly TextBlock _info = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), FontSize = 12 };
    private ScrollViewer? _scroller;
    private readonly HashSet<string> _sel = [];
    private readonly Dictionary<string, FrameworkElement> _visuals = [];
    private string? _screenId;
    private bool _snap = true;
    private double _grid = 8;
    private bool _smart = true;
    private static string? _clipboard;
    private List<(double X, double Y, bool Horz)> _guides = [];
    public string Title => "الشاشات"; public string Icon => "layout-dashboard";
    public FrameworkElement View { get; }

    public ScreenDesigner(StudioWindow w)
    {
        _w = w;
        // ---- left: pages + toolbox + layers
        var (screensPanel, _) = (new DockPanel(), 0);
        var st = new WrapPanel();
        foreach (var (t, a, tip) in new (string, Action, string)[] {
            ("＋", AddScreen, "شاشة جديدة"), ("⧉", DuplicateScreen, "تكرار الشاشة"), ("🗑", DeleteScreen, "حذف الشاشة"), ("🏠", SetHome, "تعيين كشاشة رئيسية"),
            ("💾 تخطيط", SaveLayout, "حفظ الشاشة الحالية كتخطيط قابل لإعادة الاستخدام"), ("📐 تطبيق تخطيط", ApplyLayout, "إنشاء شاشة من تخطيط محفوظ") })
        { var b = Ui.Btn(t, a, tooltip: tip); b.Margin = new Thickness(0, 0, 3, 3); st.Children.Add(b); }
        var sHead = new StackPanel { Children = { Ui.Text("الشاشات", 14, bold: true), st, Kit.FindIn(_screens, "الشاشات") } };
        DockPanel.SetDock(sHead, Dock.Top);
        screensPanel.Children.Add(sHead); screensPanel.Children.Add(_screens);
        _screens.SelectionChanged += (_, _) => { if (_screens.SelectedItem is ListBoxItem { Tag: string id } && id != _screenId) { _screenId = id; _sel.Clear(); RenderAll(); } };

        var toolbox = BuildToolbox();
        var layerTools = new WrapPanel();
        foreach (var (t, a, tip) in new (string, Action, string)[] { ("▲", () => Reorder(1), "للأمام"), ("▼", () => Reorder(-1), "للخلف"), ("👁", ToggleVisible, "إظهار/إخفاء في التصميم"), ("🔒", ToggleLock, "قفل/فتح"), ("🗑", DeleteSelected, "حذف") })
        { var b = Ui.Btn(t, a, tooltip: tip); b.Margin = new Thickness(0, 0, 3, 3); layerTools.Children.Add(b); }
        layerTools.Children.Add(Ui.Btn("＋ طبقة",MakeLayer,tooltip:"إنشاء طبقة حرة فارغة أو احتواء العناصر المحددة"));
        layerTools.Children.Add(Ui.Btn("نقل إلى طبقة",()=>
        {
            if(Screen is not {} screen || Selected.Count==0){_info.Text="حدد عناصر أولاً";return;}
            var items=Selected.ToList();var layers=screen.Components.Where(x=>x.PropBool(PropKeys.Layer) && !x.Locked && !items.Contains(x)).ToList();
            if(layers.Count==0){_info.Text="أنشئ طبقة أخرى غير مقفلة";return;}
            var layer=Ui.Choose("نقل العناصر","طبقة الوجهة:",layers,x=>$"{x.Text} · {x.Name}");
            if(layer==null)return;
            _w.Change("نقل إلى طبقة",()=>StudioCanvas.MoveToLayer(screen,layer,items));_sel.Clear();_sel.Add(layer.Id);RenderAll();
        },tooltip:"نقل عناصر الجذر إلى طبقة موجودة مع حفظ الإحداثيات"));
        layerTools.Children.Add(Ui.Btn("تسمية",RenameLayer,tooltip:"تغيير عنوان الطبقة المحددة"));
        layerTools.Children.Add(Ui.Btn("فك طبقة",UnwrapLayer,tooltip:"إرجاع العناصر إلى الشاشة مع الحفاظ على مواضعها"));
        _layers.SelectedItemChanged += (_, _) => { if (_syncingLayers) return; if (_layers.SelectedItem is TreeViewItem { Tag: string id }) { if(!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) _sel.Clear(); _sel.Add(id); UpdateSelection(); } };
        var leftTabs = new TabControl();
        leftTabs.Items.Add(new TabItem { Header = "الأدوات", Content = toolbox });
        var layersDock = new DockPanel(); DockPanel.SetDock(layerTools, Dock.Top); layersDock.Children.Add(layerTools); layersDock.Children.Add(_layers);
        leftTabs.Items.Add(new TabItem { Header = "الطبقات", Content = layersDock });
        var left = new DockPanel();
        DockPanel.SetDock(screensPanel, Dock.Top);
        left.Children.Add(screensPanel); left.Children.Add(leftTabs);

        // ---- center: canvas toolbar + stage
        var tb = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var _row1 = new WrapPanel();
        var _row2 = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        tb.Children.Add(_row1); tb.Children.Add(_row2);
        void T(string text, Action a, string tip) { var b = Ui.Btn(text, a, tooltip: tip); b.Margin = new Thickness(0, 0, 3, 3); b.Padding = new Thickness(8, 2, 8, 2); _row2.Children.Add(b); }
        var snap = new CheckBox { Content = "محاذاة للشبكة", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
        snap.Click += (_, _) => { _snap = snap.IsChecked == true; RenderAll(); };
        var gridSize = new ComboBox { ItemsSource = new[] { 4, 8, 10, 16, 20 }, SelectedItem = 8, Width = 56, ToolTip = "حجم الشبكة" };
        gridSize.SelectionChanged += (_, _) => { _grid = (int)gridSize.SelectedItem; RenderAll(); };
        var smart = new CheckBox { Content = "محاذاة ذكية", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
        smart.Click += (_, _) => { _smart = smart.IsChecked == true; RenderAll(); };
        _row1.Children.Add(snap); _row1.Children.Add(gridSize); _row1.Children.Add(smart);
        T("⇤", () => Align("right"), "محاذاة لبداية السطر (يمين)"); T("⇥", () => Align("left"), "محاذاة لنهاية السطر (يسار)");
        T("⤒", () => Align("top"), "محاذاة للأعلى"); T("⤓", () => Align("bottom"), "محاذاة للأسفل");
        T("↔", () => Align("hcenter"), "توسيط أفقي"); T("↕", () => Align("vcenter"), "توسيط عمودي");
        T("═", () => Align("width"), "نفس العرض"); T("‖", () => Align("height"), "نفس الارتفاع");
        T("⋯", () => Distribute(true), "توزيع أفقي متساوٍ"); T("⋮", () => Distribute(false), "توزيع عمودي متساوٍ");
        T("⬆ للأمام", BringFront, "إحضار للأمام"); T("⬇ للخلف", SendBack, "إرسال للخلف");
        T("▣ تجميع", Group, "تجميع العناصر المحددة (Ctrl+G)"); T("▢ فك", Ungroup, "فك التجميع");
        T("⧉", Duplicate, "تكرار (Ctrl+D)"); T("✂ قص", Cut, "قص (Ctrl+X)"); T("📋", Copy, "نسخ (Ctrl+C)"); T("📥", Paste, "لصق (Ctrl+V)"); T("🗑", DeleteSelected, "حذف (Delete)");
        T("−", () => Zoom(-0.1), "تصغير"); T(HudHudFormatService.Zoom(1), () => Zoom(0), "الحجم الطبيعي"); T("＋", () => Zoom(0.1), "تكبير"); T("ملاءمة العرض", FitToView, "ملاءمة الشاشة كاملة داخل مساحة العرض");
        T("الأشكال",()=>{leftTabs.SelectedIndex=0;_showGroup("الأشكال");},"معرض الأشكال المتجهية");
        T("مكتبة البطاقات",InsertCard,"إنشاء بطاقة بعناصر قابلة للتحرير ومصدر بيانات فعلي");
        T("نسخ النمط",CopyStyle,"نسخ التنسيق دون القيم والارتباطات"); T("لصق النمط",PasteStyle,"تطبيق النمط على التحديد غير المقفل");
        T("✨ تصميم سريع من وصف", QuickDesignFromDescription, "المساعد المحلي يولّد مسودة شاشة من وصف نصي — معاينة وتأكيد قبل الإنشاء، والتراجع متاح");
        T("▶ معاينة", Preview, "معاينة الشاشة كما ستظهر في التشغيل");
        T("⌨ اختصارات", ShowShortcuts, "عرض اختصارات لوحة المفاتيح");
        _row2.Children.Add(_info);

        _stage.Children.Add(_surface);
        _stage.Children.Add(_overlay);
        _stage.LayoutTransform = _zoom;
        _stage.HorizontalAlignment = HorizontalAlignment.Center; _stage.VerticalAlignment = VerticalAlignment.Top;
        _stage.Margin = new Thickness(24);
        var stageBorder = new Border { Child = _stage, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 1, Opacity = 0.25 } };
        stageBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        var scroller = new ScrollViewer { Content = stageBorder, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _scroller = scroller;
        scroller.SetResourceReference(Control.BackgroundProperty, "Hh.Surface2");
        scroller.PreviewMouseWheel += (_, e) => { if (Keyboard.Modifiers == ModifierKeys.Control) { Zoom(e.Delta > 0 ? 0.1 : -0.1); e.Handled = true; } };
        var center = new DockPanel();
        DockPanel.SetDock(tb, Dock.Top);
        center.Children.Add(tb); center.Children.Add(scroller);

        _surface.AllowDrop = true;
        _surface.Drop += OnDrop;
        _surface.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == _surface) { _sel.Clear(); UpdateSelection(); _surface.Focus(); } };
        _surface.KeyDown += OnKey;
        _overlay.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == _overlay) { _sel.Clear(); UpdateSelection(); } };

        View = Kit.ThreePane("screens", "العناصر والشاشات", "الخصائص", Kit.Panel(left), Kit.Panel(center), Kit.Panel(Kit.Scroll(_inspector)), 250, 340);
    }

    private ScreenDef? Screen => _w.Design.Screen(_screenId);
    private ComponentDef? Single => _sel.Count == 1 && Screen?.FindComponent(_sel.First()) is { } c ? c : null;
    private List<ComponentDef> Selected => Screen is { } s ? s.AllComponents().Where(c => _sel.Contains(c.Id)).ToList() : [];

    public void Reload()
    {
        _screens.Items.Clear();
        foreach (var s in _w.Design.Screens)
            _screens.Items.Add(Kit.Item($"{(s.Id == _w.Design.HomeScreenId ? "🏠" : s.Icon ?? "▭")}  {s}" + (s.Kind == ScreenKind.Dialog ? "  (منبثقة)" : s.Kind == ScreenKind.Dashboard ? "  (لوحة)" : ""), s.Id));
        if (Screen is null) _screenId = _w.Design.Screens.FirstOrDefault()?.Id;
        Kit.Select(_screens, o => (string?)o == _screenId);
        _sel.RemoveWhere(id => Screen?.FindComponent(id) is null);
        RenderAll();
    }

    /// <summary>Opens a specific screen (used from other sections).</summary>
    public void Open(string screenId) { _screenId = screenId; _sel.Clear(); Reload(); }

    // ================================================================== screens
    /// <summary>Phase 3 local Copilot: «تصميم سريع من وصف» — heuristic draft screen from a short Arabic
    /// description, applied only after Preview &amp; Confirm and recorded as one undo step.</summary>
    private void QuickDesignFromDescription()
    {
        var desc = Ui.Prompt("تصميم سريع من وصف", "صف الشاشة المطلوبة (مثال: بحث مع جدول سجلات ورسم إحصائي وزر حفظ):", "بحث مع جدول سجلات");
        if (string.IsNullOrWhiteSpace(desc)) return;
        var name = Ui.Prompt("تصميم سريع من وصف", "الاسم البرمجي للشاشة (English identifier):", "NewScreen");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (_w.Design.Screens.Any(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            Ui.Error($"يوجد شاشة باسم «{name.Trim()}» بالفعل. اختر اسماً آخر.", "تصميم سريع من وصف");
            return;
        }
        var proposal = _w.Copilot.SuggestScreenFromDescription(desc, name.Trim());
        if (!_w.ApplyCopilotProposal(proposal)) return;
        var created = _w.Design.Screens.LastOrDefault(s => s.Name == name.Trim());
        if (created is not null)
        {
            _screenId = created.Id;
            _sel.Clear();
            Reload();
        }
    }

    private void AddScreen()
    {
        var kinds = new List<string> { "شاشة فارغة", "شاشة قائمة لجدول (بحث + جدول + أزرار)", "لوحة معلومات من الجداول", "نافذة منبثقة فارغة" };
        var k = Ui.Choose("شاشة جديدة", "نوع الشاشة:", kinds, x => x);
        if (k is null) return;
        ScreenDef? created = null;
        if (k == kinds[1])
        {
            var t = Ui.Choose("الجدول", "اختر الجدول:", _w.Design.Tables.Where(x => !x.IsJunction).ToList(), x => x.DisplayName);
            if (t is null) return;
            _w.Change("شاشة قائمة " + t.DisplayName, () =>
            {
                var form = _w.Design.Forms.FirstOrDefault(f => f.TableId == t.Id) ?? DesignOps.GenerateForm(_w.Design, t);
                created = DesignOps.GenerateListScreen(_w.Design, t, form);
            });
        }
        else if (k == kinds[2])
        {
            if (_w.Design.Tables.Count == 0) { Ui.Info("أضف جداول أولاً."); return; }
            _w.Change("لوحة معلومات", () => created = DesignOps.GenerateDashboard(_w.Design, _w.Design.Tables.Where(x => !x.IsJunction)));
        }
        else
        {
            var title = Kit.Ask("شاشة جديدة", "عنوان الشاشة:");
            if (string.IsNullOrWhiteSpace(title)) return;
            _w.Change("إضافة شاشة", () =>
            {
                created = new ScreenDef { Title = title.Trim(), Name = Identifiers.Suggest(title, _w.Design.Screens.Select(s => s.Name), "Screen"), Kind = k == kinds[3] ? ScreenKind.Dialog : ScreenKind.Page };
                if (created.Kind == ScreenKind.Dialog) { created.Width = 640; created.Height = 420; }
                _w.Design.Screens.Add(created);
            });
        }
        if (created is not null) Open(created.Id);
    }

    private void DuplicateScreen()
    {
        if (Screen is not { } s) return;
        ScreenDef? copy = null;
        _w.Change("تكرار شاشة", () =>
        {
            copy = Json.DeepClone(s);
            copy.Id = Domain.Ids.New();
            copy.Title = s.Title + " (نسخة)";
            copy.Name = Identifiers.Suggest(s.Name + "Copy", _w.Design.Screens.Select(x => x.Name), "Screen");
            foreach (var c in copy.AllComponents()) c.Id = Domain.Ids.New();
            _w.Design.Screens.Add(copy);
        });
        Open(copy!.Id);
    }

    private void DeleteScreen()
    {
        if (Screen is not { } s) return;
        var navRefs = _w.Design.Navigation.SelectMany(n => n.SelfAndDescendants()).Count(n => n.TargetId == s.Id);
        if (!Ui.Confirm($"حذف الشاشة «{s}»؟" + (navRefs > 0 ? $"\nستُزال من التنقل ({navRefs} عنصر)." : "") + "\nلا تتأثر البيانات.", "حذف شاشة", danger: true, yes: "حذف")) return;
        _w.Change("حذف شاشة", () =>
        {
            _w.Design.Screens.Remove(s);
            void Strip(List<NavItem> items) { items.RemoveAll(n => n.TargetType == NavTargetType.Screen && n.TargetId == s.Id); foreach (var n in items) Strip(n.Children); }
            Strip(_w.Design.Navigation);
            if (_w.Design.HomeScreenId == s.Id) _w.Design.HomeScreenId = null;
        });
        _screenId = null; _sel.Clear();
        Reload();
    }

    private void SetHome()
    {
        if (Screen is not { } s) return;
        _w.Change("الشاشة الرئيسية", () => _w.Design.HomeScreenId = s.Id);
        Reload();
    }

    private void SaveLayout()
    {
        if (Screen is not { } s) return;
        var name = Kit.Ask("حفظ التخطيط", "اسم التخطيط:", s.ToString());
        if (string.IsNullOrWhiteSpace(name)) return;
        _w.Change("حفظ تخطيط", () =>
        {
            var copy = Json.DeepClone(s);
            copy.Id = Domain.Ids.New(); copy.Title = name.Trim(); copy.Name = Identifiers.Suggest(name, _w.Design.SavedLayouts.Select(x => x.Name), "Layout");
            _w.Design.SavedLayouts.RemoveAll(x => x.Title == copy.Title);
            _w.Design.SavedLayouts.Add(copy);
        });
        Ui.Info("تم حفظ التخطيط. يمكنك إنشاء شاشات منه عبر «تطبيق تخطيط».");
    }

    private void ApplyLayout()
    {
        if (_w.Design.SavedLayouts.Count == 0) { Ui.Info("لا توجد تخطيطات محفوظة بعد. صمّم شاشة ثم اضغط «💾 تخطيط»."); return; }
        var l = Ui.Choose("تطبيق تخطيط", "اختر التخطيط:", _w.Design.SavedLayouts, x => $"{x.Title}  ({x.AllComponents().Count()} عنصر)");
        if (l is null) return;
        ScreenDef? created = null;
        _w.Change("شاشة من تخطيط", () =>
        {
            created = Json.DeepClone(l);
            created.Id = Domain.Ids.New();
            created.Name = Identifiers.Suggest(l.Name, _w.Design.Screens.Select(x => x.Name), "Screen");
            foreach (var c in created.AllComponents()) c.Id = Domain.Ids.New();
            _w.Design.Screens.Add(created);
        });
        Open(created!.Id);
    }

    // ================================================================== toolbox
    public static string IconOf(ComponentType t) => t switch
    {
        ComponentType.Label => "𝐓", ComponentType.Button => "▭", ComponentType.Image => "🖼", ComponentType.Card => "▢", ComponentType.Panel => "▤", ComponentType.Container => "⬚",
        ComponentType.TabControl => "🗂", ComponentType.Navigation => "☰", ComponentType.ProgressBar => "▰", ComponentType.Notification => "🔔", ComponentType.TextBox => "⌨",
        ComponentType.RichTextBox => "📝", ComponentType.NumberBox => "№", ComponentType.DatePicker => "📅", ComponentType.TimePicker => "⏰", ComponentType.ComboBox => "▾",
        ComponentType.MultiSelect => "☷", ComponentType.CheckBox => "☑", ComponentType.RadioButton => "◉", ComponentType.ToggleSwitch => "⏻", ComponentType.SearchBox => "🔍",
        ComponentType.FilePicker => "📎", ComponentType.Signature => "✍", ComponentType.DataGrid => "▦", ComponentType.ListView => "☰", ComponentType.TreeView => "🌳",
        ComponentType.Form => "🧾", ComponentType.RecordDetails => "📋", ComponentType.FilterPanel => "⏷", ComponentType.AttachmentGallery => "🗃", ComponentType.Kanban => "🗂",
        ComponentType.Calendar => "🗓", ComponentType.Timeline => "⏳", ComponentType.Gantt => "📊", ComponentType.Chart => "📈", ComponentType.Kpi => "🔢",
        ComponentType.QrCode => "⌗", ComponentType.Barcode => "║", _ => ScreenCatalog.All.FirstOrDefault(x=>x.Type==t)?.Icon??"◻"
    };

    private void OnDrop(object sender, DragEventArgs e)
    {
        if(e.Data.GetData("hh-component") is not string id || !ScreenCatalog.ById.TryGetValue(id,out var tool))return;
        var point=e.GetPosition(_surface);e.Handled=true;
        Ui.Run(()=>InsertTool(tool,point),"إضافة عنصر");
    }

    private string UniqueName(ComponentType t)
    {
        var prefix = t switch { ComponentType.Button => "btn", ComponentType.Label => "lbl", ComponentType.TextBox => "txt", ComponentType.DataGrid => "grid", ComponentType.ComboBox => "cmb", ComponentType.Chart => "chart", ComponentType.Kpi => "kpi", _ => t.ToString().ToLowerInvariant() };
        var names = Screen!.AllComponents().Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var i = 1; while (names.Contains(prefix + i)) i++;
        return prefix + i;
    }

    private bool AddComponent(ScreenTool tool,Point? at)
    {
        if(Screen is not {} s)return false;
        var t=tool.Type;
        var (w, h) = ComponentInfo.DefaultSize(t);
        var c = new ComponentDef { Type = t, Name = UniqueName(t), Width = w, Height = h };
        c.Text = t switch
        {
            ComponentType.Label => "نص", ComponentType.Button => "زر", ComponentType.CheckBox or ComponentType.ToggleSwitch => "خيار", ComponentType.Card or ComponentType.Panel => ComponentInfo.ArabicNames[t],
            ComponentType.Notification => "تنبيه", _ => null
        };
        var firstTable = _w.Design.Tables.FirstOrDefault(x => !x.IsJunction);
        if (t is ComponentType.DataGrid or ComponentType.ListView or ComponentType.TreeView or ComponentType.Form or ComponentType.RecordDetails or ComponentType.Chart or ComponentType.Kpi
            or ComponentType.Kanban or ComponentType.Calendar or ComponentType.Timeline or ComponentType.Gantt or ComponentType.AttachmentGallery && firstTable is not null)
            if (firstTable is not null) c.Props[PropKeys.TableId] = firstTable.Id;
        if (t == ComponentType.Kpi) c.Props[PropKeys.Aggregate] = "Count";
        if (t == ComponentType.TabControl) c.Props[PropKeys.Tabs] = "عام,تفاصيل";

        tool.Apply(c);
        if(!PrepareBindings(tool,c))return false;
        // target container: drop point inside an absolute container, or the selected container
        List<ComponentDef> target = s.Components; var layout = s.Layout; ComponentDef? parent = null;
        Point origin = new(0, 0);
        if (at is { } p && ContainerAt(p, null) is { } host) { parent = host; }
        else if (at is null && Single is { } sc && ComponentInfo.IsContainer(sc.Type)) parent = sc;
        if (parent is not null && IsLocked(parent)) { _info.Text="الطبقة مقفلة"; return false; }
        if (parent is not null) { target = parent.Children; layout = parent.Layout; origin = AbsOrigin(parent); }
        if (at is { } pt) { c.X = Snap(pt.X - origin.X - 10); c.Y = Snap(pt.Y - origin.Y - 10); }
        else
        {
            var maxY = target.Where(x => x.Visible).Select(x => x.Y + x.Height).DefaultIfEmpty(0).Max();
            c.X = Snap(16); c.Y = Snap(maxY + 12);
        }
        if (parent?.Type == ComponentType.TabControl) c.Props[PropKeys.Tab] = "0";
        c.ZIndex = target.Select(x => x.ZIndex).DefaultIfEmpty(0).Max() + 1;
        c.X=Math.Max(c.X,0);c.Y=Math.Max(c.Y,0);
        _w.Change("إضافة " + tool.Title, () => {
            target.Add(c);
            if(layout==LayoutMode.Absolute && parent==null){s.Height=Math.Max(s.Height,c.Y+c.Height+12);s.Width=Math.Max(s.Width,c.X+c.Width+12);}
            else if(layout==LayoutMode.Grid && parent!=null && parent.Prop(PropKeys.GridColumns)=="*,*" && target.Count==2)c.Props[PropKeys.GridColumn]="1";
        });
        _sel.Clear(); _sel.Add(c.Id);
        RenderAll();
        _surface.Focus();
        if(_visuals.TryGetValue(c.Id,out var element))element.BringIntoView();
        return true;
    }

    // ================================================================== selection commands
    private List<ComponentDef>? ParentListOf(ComponentDef c)
    {
        if (Screen is not { } s) return null;
        if (s.Components.Contains(c)) return s.Components;
        return s.AllComponents().FirstOrDefault(p => p.Children.Contains(c))?.Children;
    }

    private ComponentDef? ParentOf(ComponentDef c) => Screen?.AllComponents().FirstOrDefault(p => p.Children.Contains(c));

    private LayoutMode LayoutOf(ComponentDef c) => ParentOf(c)?.Layout ?? Screen?.Layout ?? LayoutMode.Absolute;

    private double Snap(double v) => _snap ? Math.Round(v / _grid) * _grid : Math.Round(v);

    private void SelectAll()
    {
        if (Screen is not { } s) return;
        _sel.Clear();
        foreach (var c in s.Components) _sel.Add(c.Id);
        UpdateSelection();
    }

    private void DeleteSelected()
    {
        var items = Selected;
        if (items.Count == 0) return;
        if (items.Any(IsLocked)) { _info.Text="افتح قفل العنصر أو الطبقة قبل الحذف";return; }
        var referenced = items.Where(c => Screen!.AllComponents().Any(o => o.Prop(PropKeys.SourceComponent) == c.Name || o.Prop(PropKeys.TargetComponent) == c.Name)).Select(c => c.Name).ToList();
        if (referenced.Count > 0 && !Ui.Confirm($"العناصر التالية مرتبطة بعناصر أخرى: {string.Join("، ", referenced)}\nحذفها؟")) return;
        _w.Change($"حذف {items.Count} عنصر", () => { foreach (var c in items) DesignOps.RemoveComponent(Screen!, c.Id); });
        _sel.Clear();
        RenderAll();
    }

    private void Copy()
    {
        var items = Selected.Where(c => !Selected.Any(p => p != c && p.SelfAndDescendants().Contains(c))).ToList();
        if (items.Count == 0) return;
        _clipboard = Json.Serialize(items, false);
        _info.Text = $"تم نسخ {items.Count} عنصر";
    }

    private void Paste()
    {
        if (_clipboard is null || Screen is not { } s) return;
        var items = Json.Deserialize<List<ComponentDef>>(_clipboard);
        var target = Single is { } sc && ComponentInfo.IsContainer(sc.Type) && !IsLocked(sc) && !items.Any(i => i.Id == sc.Id) ? sc.Children : s.Components;
        _w.Change("لصق", () =>
        {
            StudioCanvas.Reidentify(s,items);
            foreach (var c in items)
            {
                c.X += 16; c.Y += 16; c.Locked = false;
                target.Add(c);
            }
        });
        _sel.Clear(); foreach (var c in items) _sel.Add(c.Id);
        _clipboard = Json.Serialize(items, false);
        RenderAll();
    }

    private void Align(string mode)
    {
        var items = Selected.Where(c => !IsLocked(c) && LayoutOf(c) == LayoutMode.Absolute).ToList();
        if (items.Count < 2 && mode is not ("hcenter" or "vcenter")) { _info.Text = "حدد عنصرين أو أكثر للمحاذاة"; return; }
        if (items.Count == 0) return;
        _w.Change("محاذاة", () =>
        {
            var key = items[0];
            if (items.Count == 1)
            {
                var parent = ParentOf(key);
                double pw = parent?.Width ?? Screen!.Width, ph = parent?.Height ?? Screen!.Height;
                if (mode == "hcenter") key.X = Snap((pw - key.Width) / 2); else key.Y = Snap((ph - key.Height) / 2);
                return;
            }
            double minX = items.Min(c => c.X), maxR = items.Max(c => c.X + c.Width), minY = items.Min(c => c.Y), maxB = items.Max(c => c.Y + c.Height);
            foreach (var c in items)
                switch (mode)
                {
                    case "right": c.X = minX; break;
                    case "left": c.X = maxR - c.Width; break;
                    case "top": c.Y = minY; break;
                    case "bottom": c.Y = maxB - c.Height; break;
                    case "hcenter": c.X = Math.Round((minX + maxR) / 2 - c.Width / 2); break;
                    case "vcenter": c.Y = Math.Round((minY + maxB) / 2 - c.Height / 2); break;
                    case "width": c.Width = key.Width; break;
                    case "height": c.Height = key.Height; break;
                }
        });
        RenderAll();
    }

    private void Distribute(bool horizontal)
    {
        var items = Selected.Where(c => !IsLocked(c) && LayoutOf(c) == LayoutMode.Absolute).OrderBy(c => horizontal ? c.X : c.Y).ToList();
        if (items.Count < 3) { _info.Text = "حدد ثلاثة عناصر أو أكثر للتوزيع"; return; }
        _w.Change("توزيع", () =>
        {
            var total = horizontal ? items.Sum(c => c.Width) : items.Sum(c => c.Height);
            var start = horizontal ? items[0].X : items[0].Y;
            var end = horizontal ? items[^1].X + items[^1].Width : items[^1].Y + items[^1].Height;
            var gap = (end - start - total) / (items.Count - 1);
            var pos = start;
            foreach (var c in items) { if (horizontal) { c.X = Math.Round(pos); pos += c.Width + gap; } else { c.Y = Math.Round(pos); pos += c.Height + gap; } }
        });
        RenderAll();
    }

    private void Duplicate() { Copy(); Paste(); }

    /// <summary>Cut: copy the selection to the clipboard then remove it (one undoable step).</summary>
    private void Cut()
    {
        var items = Selected;
        if (items.Count == 0) return;
        Copy();
        DeleteSelected();
    }

    /// <summary>Snaps a moving/resizing rectangle's edges to nearby element edges, canvas edges and centres (smart guides).
    /// Mutates <paramref name="x"/>/<paramref name="y"/> (top-left logical) and the size, and records guide lines to draw.</summary>
    private void SmartSnap(ref double x, ref double y, ref double w, ref double h, HashSet<string> movingIds)
    {
        _guides.Clear();
        if (!_smart || Screen is not { } s) return;
        var others = s.AllComponents()
            .Where(c => movingIds.Contains(c.Id) || !c.Visible || LayoutOf(c) != LayoutMode.Absolute)
            .Select(c => (c.X, c.Y, c.Width, c.Height)).ToList();
        _guides = SmartAlign.Snap(x, y, w, h, others, s.Width, s.Height).ToList();
    }

    private void BringFront()
    {
        var items = Selected; if (items.Count == 0 || items.Any(IsLocked)) return;
        _w.Change("إحضار للأمام", () => { foreach (var c in items) { var list = ParentListOf(c)!; c.ZIndex = list.Max(x => x.ZIndex) + 1; list.Remove(c); list.Add(c); } });
        RenderAll();
    }

    private void SendBack()
    {
        var items = Selected; if (items.Count == 0 || items.Any(IsLocked)) return;
        _w.Change("إرسال للخلف", () => { foreach (var c in items) { var list = ParentListOf(c)!; c.ZIndex = list.Min(x => x.ZIndex) - 1; list.Remove(c); list.Insert(0, c); } });
        RenderAll();
    }

    private void Reorder(int delta)
    {
        if (Single is not { } c || IsLocked(c)) return;
        _w.Change("ترتيب الطبقات", () =>
        {
            var list = ParentListOf(c)!;
            Kit.Move(list, c, delta);
            for (var i = 0; i < list.Count; i++) list[i].ZIndex = i;
        });
        RenderAll();
    }

    private void Group()
    {
        var items = Selected; if (items.Any(IsLocked)) return; if (items.Count < 2) { _info.Text = "حدد عنصرين أو أكثر للتجميع"; return; }
        var gid = Domain.Ids.New();
        _w.Change("تجميع", () => { foreach (var c in items) c.GroupId = gid; });
        RenderAll();
    }

    private void Ungroup()
    {
        var items = Selected; if (items.Any(IsLocked) || items.All(c => c.GroupId is null)) return;
        _w.Change("فك التجميع", () => { foreach (var c in items) c.GroupId = null; });
        RenderAll();
    }

    private void ToggleVisible()
    {
        var items = Selected; if (items.Count == 0) return;
        var v = !items[0].Visible;
        _w.Change(v ? "إظهار" : "إخفاء", () => { foreach (var c in items) c.Visible = v; });
        RenderAll();
    }

    private void ToggleLock()
    {
        var items = Selected; if (items.Count == 0) return;
        var v = !items[0].Locked;
        _w.Change(v ? "قفل" : "فتح القفل", () => { foreach (var c in items) c.Locked = v; });
        RenderAll();
    }

    private void Zoom(double delta)
    {
        var z = delta == 0 ? 1 : Math.Clamp(_zoom.ScaleX + delta, 0.3, 2.5);
        _zoom.ScaleX = _zoom.ScaleY = z;
        _info.Text = $"تكبير {HudHudFormatService.Zoom(z)}";
    }

    /// <summary>Fits the whole screen design into the visible canvas area (Fit-to-View).</summary>
    private void FitToView()
    {
        if (Screen is not { } sc) return;
        var viewport = _scroller?.ViewportWidth ?? 0;
        var vheight = _scroller?.ViewportHeight ?? 0;
        if (viewport <= 0 || vheight <= 0) { _zoom.ScaleX = _zoom.ScaleY = 1; return; }
        var fit = Math.Min((viewport - 48) / Math.Max(sc.Width, 1), (vheight - 48) / Math.Max(sc.Height, 1));
        _zoom.ScaleX = _zoom.ScaleY = Math.Clamp(fit, 0.1, 2.5);
        _info.Text = $"ملاءمة العرض {HudHudFormatService.Zoom(_zoom.ScaleX)}";
    }

    private void Preview()
    {
        if (Screen is not { } s) return;
        var unsaved = _w.IsDirty;
        var win = new HhWindow("معاينة: " + s, Math.Clamp(s.Width + 40, 500, 1600), Math.Clamp(s.Height + 80, 360, 1000), true) { Owner = _w };
        var host = new PreviewHost();
        var view = new Runtime.ScreenView(_w.S, Json.DeepClone(s), host) { PreviewMode = true };
        var note = Ui.Text(unsaved ? "معاينة من التصميم الحالي. البيانات تُعرض من قاعدة البيانات المحفوظة؛ الجداول/الحقول غير المحفوظة لن تظهر حتى الحفظ. الإجراءات معطلة في المعاينة." : "معاينة حية بالبيانات الحقيقية. الإجراءات معطلة في المعاينة.", 11, muted: true, wrap: true);
        note.Margin = new Thickness(8, 4, 8, 4);
        var dp = new DockPanel(); DockPanel.SetDock(note, Dock.Top); dp.Children.Add(note); dp.Children.Add(view);
        win.Content = dp;
        win.ShowDialog();
    }

    private void ShowShortcuts()
    {
        var lines = new[]
        {
            "اختصارات لوحة المفاتيح",
            "",
            "Ctrl+S  •  حفظ وتطبيق التصميم",
            "Ctrl+Z  •  تراجع (Undo)",
            "Ctrl+Y  •  إعادة (Redo)",
            "Ctrl+C  •  نسخ (Copy)",
            "Ctrl+X  •  قص (Cut)",
            "Ctrl+V  •  لصق (Paste)",
            "Ctrl+D  •  تكرار (Duplicate)",
            "Ctrl+A  •  تحديد الكل (Select All)",
            "Ctrl+G  •  تجميع (Group)  •  Shift+Ctrl+G  •  فك التجميع",
            "Delete  •  حذف العناصر المحددة",
            "الأسهم  •  تحريك بخطوة  •  Shift+أسهم  •  تحريك بحجم الشبكة",
            "Ctrl+Scroll  •  تكبير/تصغير مساحة التصميم",
            "Esc  •  إلغاء التحديد",
        };
        Ui.Info(string.Join("\n", lines), "اختصارات");
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Delete: Ui.Run(DeleteSelected); break;
            case Key.C when ctrl: Copy(); break;
            case Key.X when ctrl: Ui.Run(Cut); break;
            case Key.V when ctrl: Ui.Run(Paste); break;
            case Key.D when ctrl: Ui.Run(Duplicate); break;
            case Key.G when ctrl: if (shift) Ungroup(); else Group(); break;
            case Key.A when ctrl: if (Screen is { } s) { _sel.Clear(); foreach (var c in s.Components) _sel.Add(c.Id); UpdateSelection(); } break;
            case Key.Escape: _sel.Clear(); UpdateSelection(); break;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                var items = Selected.Where(c => !IsLocked(c) && LayoutOf(c) == LayoutMode.Absolute).ToList();
                if (items.Count == 0) return;
                var step = shift ? _grid : 1;
                // visual Left/Right in an RTL canvas: logical X grows to the left
                double dx = e.Key == Key.Left ? step : e.Key == Key.Right ? -step : 0, dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
                _w.Change("تحريك", () => { foreach (var c in items) { if (ctrl) { c.Width = Math.Max(8, c.Width - dx); c.Height = Math.Max(8, c.Height + dy); } else { c.X = Math.Max(0, c.X + dx); c.Y = Math.Max(0, c.Y + dy); } } });
                RenderAll();
                break;
            default: return;
        }
        e.Handled = true;
    }
}

/// <summary>Action host used by the designer preview: actions are not executed against data.</summary>
internal sealed class PreviewHost : Engines.Actions.IActionHost
{
    private static Task Note() { Ui.Info("الإجراءات لا تُنفذ في المعاينة. شغّل النظام لتجربتها.", "معاينة"); return Task.CompletedTask; }
    public Task ShowMessageAsync(string title, string message, bool isError = false) { Ui.Info(message, title); return Task.CompletedTask; }
    public Task<bool> ConfirmAsync(string message) => Task.FromResult(false);
    public Task OpenScreenAsync(string screenId, bool asDialog, bool newTab, Engines.Actions.ActionContext ctx) => Note();
    public Task<long?> OpenFormAsync(string formId, long? recordId, Engines.Actions.ActionContext ctx) { _ = Note(); return Task.FromResult<long?>(null); }
    public Task CloseScreenAsync() => Note();
    public Task NavigateBackAsync() => Note();
    public Task RefreshAsync(string? componentName) => Task.CompletedTask;
    public Task ApplyFilterAsync(string? componentName, Domain.Logic.ConditionNode? filter, string? searchText) => Task.CompletedTask;
    public Task<bool> SaveCurrentFormAsync() { _ = Note(); return Task.FromResult(false); }
    public Task<string?> PickOpenFileAsync(string title, string filter) => Task.FromResult<string?>(null);
    public Task<string?> PickSaveFileAsync(string title, string defaultName, string filter) => Task.FromResult<string?>(null);
    public Task OpenFileAsync(string path) => Note();
    public Task PrintReportAsync(string reportId, Domain.Logic.ConditionNode? filter) => Note();
    public Task OpenImportAsync(TableDef table) => Note();
    public Task<string?> RunBackupAsync() { _ = Note(); return Task.FromResult<string?>(null); }
    public Task RunRestoreAsync() => Note();
}
