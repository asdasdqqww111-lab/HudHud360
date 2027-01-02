using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Operations;
using K = HudHud360.Domain.Logic.OperationKind;

namespace HudHud360.App.Studio;

/// <summary>System-scoped operation designer. Only IDs and presentation state survive a design replacement.</summary>
public sealed partial class ComplexOperationsStudio : IStudioSection
{
    public const string Id = "ComplexOperationsStudio";
    public const string Caption = "استوديو العمليات المعقدة";
    public const string Glyph = "external-link";
    public string Title => Caption;
    public string Icon => Glyph;
    public FrameworkElement View { get; private set; } = null!;

    private readonly StudioWindow _w;
    private readonly TextBlock _heading = Ui.Text("", 15, true, wrap: true);
    private readonly TextBlock _status = Ui.Text("", 12, muted: true, wrap: true);
    private readonly ListBox _library = new();
    private readonly TextBox _search = new();
    private readonly ComboBox _filter = new() { ItemsSource = new[] { "جميع العمليات", "المحفوظة", "المفضلة", "الأخيرة في الجلسة", "المنشورة", "مسودات / غير مكتملة", "فشلت في الجلسة", "المشتركة", "المؤرشفة", "مجموعات العمليات" }, SelectedIndex = 0 };
    private readonly ComboBox _sort = new() { ItemsSource = new[] { "الاسم", "آخر تعديل", "الحالة", "الفئة", "تاريخ الإنشاء" }, SelectedIndex = 1 };
    private readonly ComboBox _kind = new();
    private readonly Dictionary<string,DateTime> _recent = [];
    private readonly HashSet<string> _failed = [];
    private readonly HashSet<string> _selected = [];
    private readonly StackPanel _inspector = new();
    private readonly ScrollViewer _properties;
    private readonly Button _run, _test, _debug, _copyAs, _versions, _export, _validate, _state, _archive, _favorite;
    private string? _id;
    private bool _listing;
    private ComplexOperation? Current => _w.Design.ComplexOperations.FirstOrDefault(x => x.OperationId == _id);
    private ComplexOperation? Saved => _w.S.Sys.Context.Design.ComplexOperations.FirstOrDefault(x => x.OperationId == _id);
    private OperationNode? Single => _selected.Count == 1 ? Current?.Nodes.FirstOrDefault(n => _selected.Contains(n.Id)) : null;
    private bool Editable => Current?.Status == OperationStatus.Draft;

    public ComplexOperationsStudio(StudioWindow window)
    {
        _w = window;
        _w.S.User.Demand(SystemPermission.Design);
        _properties = Kit.Scroll(_inspector);
        _heading.ToolTip = "تصميم العمليات الحسابية والمنطقية ومعالجة البيانات واختبارها وتصحيحها ونشرها محلياً";
        Kit.LiveStatus(_status);
        _run = Ui.Btn("▶ تشغيل", () => Debug(DebugMode.Execute), "Hh.PrimaryButton", "معاينة ثم تأكيد التنفيذ المنشور المحفوظ");
        _test = Ui.Btn("اختبار", () => Debug(DebugMode.Test), tooltip: "معاينة مع التراجع عن الكتابات");
        _debug = Ui.Btn("تصحيح", () => Debug(DebugMode.Step));
        _copyAs = Ui.Btn("حفظ باسم", SaveAs, tooltip: "نسخة مستقلة كمسودة ثم حفظ التصميم");
        _versions = Ui.Btn("🕘 الإصدارات", Versions);
        _export = Ui.Btn("تصدير", Export);
        _validate = Ui.Btn("✓ تحقق", Validate);
        _state = Ui.Btn("نشر", ChangeStatus);
        _archive = Ui.Btn("أرشفة", Archive);
        _favorite = Ui.Btn("☆", Favorite, tooltip: "تبديل المفضلة");
        var actions = Kit.Tools(Ui.Btn("＋ جديدة", New), Ui.Btn("حفظ وتطبيق", _w.Save, tooltip: "حفظ تصميم النظام بالكامل وتطبيقه على قاعدة البيانات"), _copyAs,
            _validate, _state, _run, _test, _debug, Ui.Btn("↶", _w.Undo, tooltip: "تراجع عن تعديل التصميم"),
            Ui.Btn("↷", _w.Redo, tooltip: "إعادة تعديل التصميم"), _versions, Ui.Btn("؟", Help, tooltip: "مساعدة استوديو العمليات"));
        var panels = Kit.ThreePane(Id, "مكتبة العمليات", "الخصائص", Kit.Panel(Library()), Graph(), Kit.Panel(_properties), 220, 295);
        var root = new DockPanel { FlowDirection = FlowDirection.RightToLeft, Margin = new Thickness(5) };
        var top = Ui.Col(_heading, actions);
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(top); root.Children.Add(_status); root.Children.Add(panels);
        AutomationProperties.SetAutomationId(root, Id);
        AutomationProperties.SetHelpText(root, "تصميم العمليات الحسابية والمنطقية ومعالجة البيانات واختبارها وتصحيحها ونشرها محلياً");
        _editorRoot = root;
        InitShell();
    }

    private FrameworkElement Library()
    {
        Hint.SetText(_search, "بحث بالاسم أو الوصف أو الفئة…");
        AutomationProperties.SetName(_library, "العمليات");
        AutomationProperties.SetName(_search, "بحث في مكتبة العمليات");
        AutomationProperties.SetName(_filter, "عرض العمليات");
        AutomationProperties.SetName(_kind, "نوع العقدة");
        AutomationProperties.SetName(_sort, "ترتيب العمليات");
        _kind.Items.Add("كل أنواع العقد");
        foreach (var kind in Enum.GetValues<K>()) _kind.Items.Add(new ComboBoxItem { Content = Label(kind), Tag = kind });
        _kind.SelectedIndex = 0;
        Ui.Debounce(_search, ListOperations);
        foreach (var cb in new[] { _filter, _kind, _sort }) cb.SelectionChanged += (_, _) => ListOperations();
        _library.SelectionChanged += (_, _) =>
        {
            if (!_listing && _library.SelectedItem is ListBoxItem { Tag: string id } && id != _id) Ui.Run(() => Open(id));
        };
        var filters = Ui.Col(_search, _filter, _kind, _sort);
        var tools = Kit.Tools(_favorite, _archive, Ui.Btn("استيراد", Import), _export, Ui.Btn("القوالب", Templates),
            Ui.Btn("الدوال", Functions), Ui.Btn("المتغيرات", Variables), Ui.Btn("قواعد الأعمال", () => _w.Show<RulesDesigner>()),
            Ui.Btn("الاستعلامات والعلاقات", () => _w.Show<QueriesDesigner>()));
        var bottom = Kit.Scroll(tools); bottom.MaxHeight = 192;
        DockPanel.SetDock(filters, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        return new DockPanel { Children = { filters, bottom, _library } };
    }

    private static string Status(OperationStatus status) => status switch
    {
        OperationStatus.Draft => "مسودة", OperationStatus.Published => "منشورة", _ => "مؤرشفة"
    };

    private void ListOperations()
    {
        if (_listing) return;
        _listing = true;
        try
        {
            _library.Items.Clear();
            var term = Kit.SearchKey(_search.Text);
            var savedIds = _w.S.Sys.Context.Design.ComplexOperations.Select(o => o.OperationId).ToHashSet();
            var matches = _w.Design.ComplexOperations.Where(o =>
                (_kind.SelectedItem is not ComboBoxItem { Tag: K k } || o.Nodes.Any(n => n.Kind == k)) &&
                Kit.SearchKey($"{o.Name} {o.EnglishName} {o.Category} {o.Description}").Contains(term, StringComparison.OrdinalIgnoreCase) &&
                _filter.SelectedIndex switch
                {
                    1 => savedIds.Contains(o.OperationId), 2 => o.Favorite, 3 => _recent.ContainsKey(o.OperationId),
                    4 => o.Status == OperationStatus.Published, 5 => o.Status == OperationStatus.Draft,
                    6 => _failed.Contains(o.OperationId), 7 => o.Shared, 8 => o.Status == OperationStatus.Archived, _ => true
                });
            var sorted = _filter.SelectedIndex switch
            {
                3 => matches.OrderByDescending(o => _recent[o.OperationId]),
                9 => matches.OrderBy(o => o.Category).ThenBy(o => o.Name),
                _ => _sort.SelectedIndex switch
                {
                    0 => matches.OrderBy(o => o.Name), 2 => matches.OrderBy(o => o.Status),
                    3 => matches.OrderBy(o => o.Category), 4 => matches.OrderByDescending(o => o.CreatedAt), _ => matches.OrderByDescending(o => o.UpdatedAt)
                }
            };
            string? category = null;
            foreach (var op in sorted)
            {
                if (_filter.SelectedIndex == 9 && category != op.Category)
                {
                    category = op.Category;
                    _library.Items.Add(new ListBoxItem { Content = category, FontWeight = FontWeights.Bold, IsEnabled = false });
                }
                var item = Kit.Item($"{(op.Favorite ? "★ " : "")}{op.Name}\n{Status(op.Status)} • {op.Category} • v{op.Version}", op.OperationId,
                    $"{op.EnglishName}\n{op.Description}\n{op.UpdatedAt.ToLocalTime():g}");
                _library.Items.Add(item);
                if (op.OperationId == _id) _library.SelectedItem = item;
            }
            if (_library.Items.Count == 0) _library.Items.Add(new ListBoxItem { Content = "لا توجد عمليات مطابقة", IsEnabled = false });
        }
        finally { _listing = false; }
    }

    private void Open(string id)
    {
        _id = id; _recent[id] = DateTime.UtcNow;
        _selected.Clear(); _link = null; _properties.ScrollToTop();
        Reload();
        _viewport.ScrollToHome();
        if (_library.SelectedItem != null) _library.ScrollIntoView(_library.SelectedItem);
    }

    public void Reload()
    {
        _canvas.ReleaseMouseCapture();
        _link = null;
        if (Current == null) { _id = _w.Design.ComplexOperations.FirstOrDefault()?.OperationId; _selected.Clear(); }
        _selected.IntersectWith(Current?.Nodes.Select(n => n.Id) ?? []);
        _status.Text = "";
        Refresh(); Inspect();
        RefreshHomeSafe();
    }

    private void Refresh()
    {
        var op = Current;
        _heading.Text = op == null ? "أنشئ عملية أو اختر قالباً لبدء التصميم." :
            $"{op.Name}  •  {Status(op.Status)}  •  v{op.Version}  •  {op.Nodes.Count} عقدة  •  {op.Variables.Count} متغير";
        foreach (var button in new[] { _copyAs, _validate, _export, _state, _favorite, _versions }) button.IsEnabled = op != null;
        _debug.IsEnabled = _test.IsEnabled = _archive.IsEnabled = op is { Status: not OperationStatus.Archived };
        _run.IsEnabled = op?.Status == OperationStatus.Published && _w.S.User.Has(SystemPermission.Run);
        _state.Content = Editable ? "نشر" : "تحويل لمسودة";
        _favorite.Content = op?.Favorite == true ? "★" : "☆";
        _editTools.IsEnabled = Editable;
        ListOperations(); Draw();
    }

    private void Touch(ComplexOperation op)
    {
        if (Saved is { } saved && op.Version <= saved.Version && saved.Version < int.MaxValue) op.Version = saved.Version + 1;
        op.UpdatedAt = DateTime.UtcNow;
        _status.Text = "تعديلات في تصميم النظام • احفظ لتطبيقها وإنشاء إصدار";
    }

    private void Edit(string title, Action<ComplexOperation> change)
    {
        if (Current is not { Status: OperationStatus.Draft } op) return;
        _w.Change(title, () => { change(op); Touch(op); });
        Refresh(); Inspect();
    }

    private void New()
    {
        var name = Kit.Ask("عملية جديدة", "اسم العملية");
        if (string.IsNullOrWhiteSpace(name)) return;
        var end = new OperationNode { Kind = K.End, Name = Label(K.End), Y = 210 };
        var start = new OperationNode { Kind = K.Start, Name = Label(K.Start), Next = end.Id };
        AddDraft(new ComplexOperation { Name = name.Trim(), Nodes = [start, end] });
        SelectNodes([start.Id]);
        _status.Text = "اختر نوع العقدة واضغط ＋ لإدراجها بين البداية والنهاية.";
    }

    private void AddDraft(ComplexOperation op)
    {
        op.OperationId = Domain.Ids.New(); op.SystemId = _w.SystemId; op.CreatedBy = _w.S.User.UserName;
        op.CreatedAt = op.UpdatedAt = DateTime.UtcNow; op.Version = 1; op.Status = OperationStatus.Draft;
        _w.Change("إضافة مسودة عملية", () => _w.Design.ComplexOperations.Add(op));
        _filter.SelectedIndex = _kind.SelectedIndex = 0; _search.Clear(); Open(op.OperationId);
    }

    private void SaveAs()
    {
        if (Current is not { } op) return;
        var name = Kit.Ask("حفظ باسم", "اسم المسودة الجديدة", op.Name + " (نسخة)");
        if (string.IsNullOrWhiteSpace(name)) return;
        var copy = Json.DeepClone(op); copy.Name = name.Trim(); copy.Nodes = CloneNodes(op.Nodes);
        AddDraft(copy); _w.Save();
    }

    private void Favorite()
    {
        if (Current is not { } op) return;
        _w.Change("تبديل المفضلة", () => op.Favorite = !op.Favorite);
        Refresh();
    }

    private void Validate()
    {
        if (Current is not { } op) return;
        _status.Text = "";
        _w.S.Sys.Operations.Validate(op);
        _status.Text = $"✓ تعريف «{op.Name}» صالح على المخطط والعمليات الفرعية المحفوظة. اختبر القيم قبل النشر.";
    }

    private void ChangeStatus()
    {
        if (Current is not { } op) return;
        var target = Editable ? OperationStatus.Published : OperationStatus.Draft;
        if (target == OperationStatus.Published)
        {
            Validate();
            if (!Ui.Confirm("نشر العملية وحفظ تصميم النظام بالكامل؟ ستكون متاحة للتنفيذ حسب الصلاحيات.", "نشر العملية", yes: "نشر وحفظ")) return;
        }
        else if (!Ui.Confirm("تحويل إلى مسودة؟ بعد الحفظ لن تعمل الاستدعاءات حتى إعادة النشر. استخدم «حفظ باسم» للاحتفاظ بالأصل.")) return;
        _w.Change("حالة العملية", () => { op.Status = target; Touch(op); });
        Refresh(); Inspect();
        if (target == OperationStatus.Published)
        {
            _w.Save();
            if (_w.IsDirty) _status.Text = "لم يُحفظ النشر بعد. احفظ التصميم لتطبيقه.";
        }
    }

    private void Archive()
    {
        if (Current is not { } op || !Ui.Confirm($"أرشفة «{op.Name}»؟ لن تقبل التنفيذ بعد الحفظ.", danger: true, yes: "أرشفة")) return;
        _w.Change("أرشفة عملية", () => { op.Status = OperationStatus.Archived; Touch(op); });
        Refresh(); Inspect();
    }

    private void Templates()
    {
        var template = Ui.Choose("قوالب العمليات", "اختر قالباً لإنشاء مسودة قابلة للتعديل", OperationTemplates.Create(), o => $"{o.Category} • {o.Name}");
        if (template == null) return;
        AddDraft(template);
        _status.Text = "راجع المتغيرات واربط مصادر البيانات بنظامك قبل التحقق والنشر.";
    }

    private static void Help() => Ui.Info("ابدأ بمسودة أو قالب. اختر عقدة وأضف خطوة بعدها، أو اسحب النوع من شريط الرسم لإسقاط عقدة مستقلة. اختر منفذ المسار ثم العقدة الهدف. اضغط Esc للإلغاء.\n\nCtrl مع النقر للتحديد المتعدد؛ اسحب الخلفية للتحريك، وCtrl مع العجلة للتكبير. استخدم / لمجموعات متداخلة. أعد مسار جسم الحلقة إلى عقدتها أو استخدم متابعة.\n\nأعلن المدخلات والمخرجات من المتغيرات. صمّم الربط والتجميع في الاستعلامات واحفظ الجداول والاستعلامات والعمليات الفرعية قبل التحقق. لا تضع أسراراً في التعريف.\n\nيحفظ Ctrl+S تصميم النظام كاملاً. الاختبار والتصحيح يعيدان التغييرات دائماً. التنفيذ الفعلي للنسخة المنشورة فقط بعد المعاينة والتأكيد.", Caption);
}
