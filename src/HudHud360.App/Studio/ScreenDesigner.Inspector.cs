using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

/// <summary>Property inspector of the screen designer (screen, multi-selection, single component).</summary>
public sealed partial class ScreenDesigner
{
    private void BuildInspector()
    {
        _inspector.Children.Clear();
        if (Screen is not { } s) { _inspector.Children.Add(Ui.Text("لا توجد شاشة.", 13, muted: true)); return; }
        if (_sel.Count == 0) { ScreenInspector(s); return; }
        if (_sel.Count > 1) { MultiInspector(); return; }
        if (Single is { } c) ComponentInspector(s, c);
    }

    // ------------------------------------------------------------------ helpers bound to Props
    private TextBox PText(ComponentDef c, string key, bool multiline = false, bool ltr = false, bool rerender = true) =>
        Kit.Text(_w, key, () => c.Prop(key), v => { if (v is null) c.Props.Remove(key); else c.Props[key] = v; }, multiline, ltr, rerender ? RenderAll : null);

    private TextBox PNum(ComponentDef c, string key) =>
        Kit.Number(_w, key, () => c.Prop(key) is { } v && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null,
            v => { if (v is null) c.Props.Remove(key); else c.Props[key] = v.Value.ToString(System.Globalization.CultureInfo.InvariantCulture); }, RenderAll);

    private CheckBox PBool(ComponentDef c, string key, string label, bool fallback = false) =>
        Kit.Check(_w, label, () => c.PropBool(key, fallback), v => c.Props[key] = v ? "true" : "false", RenderAll);

    private ComboBox PCombo(ComponentDef c, string key, IEnumerable<(string?, string)> items, Action? after = null) =>
        Kit.Combo(_w, key, items, () => c.Prop(key), v => { if (v is null) c.Props.Remove(key); else c.Props[key] = v; }, after ?? RenderAll);

    private FrameworkElement PColor(ComponentDef c, string key)
    {
        var tb = PText(c, key, ltr: true);
        tb.Width = 120;
        var swatch = new Border { Width = 22, Height = 22, Margin = new Thickness(4, 0, 4, 0), BorderThickness = new Thickness(1), Background = ThemeService.TryBrush(c.Prop(key)) };
        swatch.SetResourceReference(Border.BorderBrushProperty, "Hh.InputBorder");
        var pick = Ui.Btn("…", () =>
        {
            var chosen = Manager.ColorPicker.Pick(c.Prop(key) ?? "#F5A623");
            if (chosen is null) return;
            _w.Change(key, () => c.Props[key] = chosen);
            RenderAll();
        }, tooltip: "اختيار لون");
        var clear = Ui.Btn("✕", () => { _w.Change(key, () => c.Props.Remove(key)); RenderAll(); }, tooltip: "افتراضي (من الثيم)");
        return Ui.Row(tb, swatch, pick, clear);
    }

    private TableDef? TableOf(ComponentDef c) => _w.Design.Table(c.Prop(PropKeys.TableId));

    private IEnumerable<(string?, string)> ComponentNames(Func<ComponentDef, bool>? where = null)
    {
        yield return (null, "— بدون —");
        foreach (var x in Screen!.AllComponents().Where(where ?? (_ => true))) yield return (x.Name, $"{IconOf(x.Type)} {x.Name}");
    }

    private void Section(string title, params FrameworkElement[] items)
    {
        var sp = new StackPanel();
        foreach (var i in items) sp.Children.Add(i);
        _inspector.Children.Add(new Expander { Header = title, IsExpanded = true, Content = sp, Margin = new Thickness(0, 6, 0, 0) });
    }

    // ------------------------------------------------------------------ screen
    private void ScreenInspector(ScreenDef s)
    {
        _inspector.Children.Add(Ui.Text("خصائص الشاشة", 15, bold: true));
        Section("عام",
            Kit.Row("العنوان", Kit.Text(_w, "عنوان الشاشة", () => s.Title, v => s.Title = v ?? "", after: Reload)),
            Kit.Row("الاسم الداخلي", Kit.Text(_w, "اسم الشاشة", () => s.Name, v =>
            {
                if (string.IsNullOrWhiteSpace(v) || !Identifiers.IsValid(v)) throw new HudHudException(ErrorCategory.Validation, "اسم داخلي غير صالح (حروف إنجليزية وأرقام و _).");
                if (_w.Design.Screens.Any(x => x != s && string.Equals(x.Name, v, StringComparison.OrdinalIgnoreCase))) throw new HudHudException(ErrorCategory.Validation, "الاسم مستخدم.");
                s.Name = v;
            }, ltr: true)),
            Kit.Row("النوع", Kit.Combo(_w, "نوع الشاشة", [(ScreenKind.Page, "صفحة"), (ScreenKind.Dialog, "نافذة منبثقة"), (ScreenKind.Dashboard, "لوحة معلومات")], () => s.Kind, v => s.Kind = v, Reload)),
            Kit.Row("الأيقونة", Kit.Text(_w, "أيقونة الشاشة", () => s.Icon, v => s.Icon = v, after: Reload)));
        Section("الحجم والتخطيط",
            Kit.Row("العرض", Kit.Number(_w, "عرض الشاشة", () => s.Width, v => s.Width = Math.Clamp(v ?? 1200, 200, 6000), RenderAll)),
            Kit.Row("الارتفاع", Kit.Number(_w, "ارتفاع الشاشة", () => s.Height, v => s.Height = Math.Clamp(v ?? 760, 150, 8000), RenderAll), "في وضع التشغيل يتمدد التخطيط الحر مع حجم النافذة مع الحفاظ على المحاذاة."),
            Kit.Row("تخطيط العناصر", Kit.Combo(_w, "تخطيط الشاشة", Kit.EnumItems<LayoutMode>(LayoutName), () => s.Layout, v => s.Layout = v, () => { RenderAll(); BuildInspector(); })),
            s.Layout == LayoutMode.Grid ? Kit.Row("صفوف الشبكة", Kit.Text(_w, "صفوف الشبكة", () => s.GridRows, v => s.GridRows = v, ltr: true, after: RenderAll), "مثال: auto,*,2*,200") : new Border(),
            s.Layout == LayoutMode.Grid ? Kit.Row("أعمدة الشبكة", Kit.Text(_w, "أعمدة الشبكة", () => s.GridColumns, v => s.GridColumns = v, ltr: true, after: RenderAll)) : new Border(),
            Kit.Row("لون الخلفية", Kit.Text(_w, "خلفية الشاشة", () => s.Background, v => s.Background = v, ltr: true, after: RenderAll), "فارغ = لون الثيم. مثال: #F5F5F5"));
        var onLoad = Ui.Btn($"⚡ عند فتح الشاشة: {ActionEditor.Summary(s.OnLoad)}", () =>
        {
            var r = ActionEditor.Edit(_w, "إجراءات فتح الشاشة", s.OnLoad, null, s.AllComponents().Select(x => x.Name));
            if (r is null) return;
            _w.Change("إجراءات فتح الشاشة", () => s.OnLoad = r);
            BuildInspector();
        });
        Section("الأحداث", onLoad);
        _inspector.Children.Add(Ui.Text("تلميح: اختر عنصراً لعرض خصائصه. Ctrl+A لتحديد الكل، الأسهم للتحريك (Shift = خطوة الشبكة، Ctrl = تغيير الحجم).", 11, muted: true, wrap: true));
    }

    private void MultiInspector()
    {
        var items = Selected;
        _inspector.Children.Add(Ui.Text($"{items.Count} عناصر محددة", 15, bold: true));
        _inspector.Children.Add(Ui.Text(string.Join("، ", items.Select(c => c.Name)), 11, muted: true, wrap: true));
        void Apply(string what, Action<ComponentDef> a) { _w.Change(what, () => { foreach (var c in items) a(c); }); RenderAll(); }
        var w = new TextBox { Width = 90, FlowDirection = FlowDirection.LeftToRight };
        var h = new TextBox { Width = 90, FlowDirection = FlowDirection.LeftToRight };
        Section("تعديل جماعي",
            Kit.Row("العرض / الارتفاع", Ui.Row(w, h, Ui.Btn("تطبيق", () =>
            {
                double.TryParse(w.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ww);
                double.TryParse(h.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var hh);
                Apply("تغيير الحجم", c => { if (ww > 0) c.Width = ww; if (hh > 0) c.Height = hh; });
            }))),
            Ui.Row(Ui.Btn("إظهار", () => Apply("إظهار", c => c.Visible = true)), Ui.Btn("إخفاء", () => Apply("إخفاء", c => c.Visible = false)),
                   Ui.Btn("قفل", () => Apply("قفل", c => c.Locked = true)), Ui.Btn("فتح", () => Apply("فتح", c => c.Locked = false))),
            Ui.Row(Ui.Btn("▣ تجميع", Group), Ui.Btn("▢ فك التجميع", Ungroup), Ui.Btn("🗑 حذف", DeleteSelected, "Hh.DangerButton")));
    }

    // ------------------------------------------------------------------ component
    private void ComponentInspector(ScreenDef s, ComponentDef c)
    {
        var typeName = ComponentInfo.ArabicNames.GetValueOrDefault(c.Type, c.Type.ToString());
        _inspector.Children.Add(Ui.Text($"{IconOf(c.Type)} {typeName}", 15, bold: true));
        var parentLayout = LayoutOf(c);
        var hasText = c.Type is ComponentType.Label or ComponentType.Button or ComponentType.CheckBox or ComponentType.ToggleSwitch or ComponentType.RadioButton or ComponentType.Card or ComponentType.Panel
            or ComponentType.Shape or ComponentType.Gauge or ComponentType.Notification or ComponentType.Chart or ComponentType.Kpi or ComponentType.TextBox or ComponentType.NumberBox or ComponentType.DatePicker or ComponentType.ComboBox or ComponentType.DataGrid or ComponentType.ListView;
        Section("عام",
            Kit.Row("الاسم (للربط والتعبيرات)", Kit.Text(_w, "اسم العنصر", () => c.Name, v =>
            {
                if (string.IsNullOrWhiteSpace(v) || !Identifiers.IsValid(v)) throw new HudHudException(ErrorCategory.Validation, "اسم غير صالح: يبدأ بحرف إنجليزي ثم حروف وأرقام و _ .");
                if (s.AllComponents().Any(x => x != c && string.Equals(x.Name, v, StringComparison.OrdinalIgnoreCase))) throw new HudHudException(ErrorCategory.Validation, "الاسم مستخدم في هذه الشاشة.");
                var old = c.Name;
                c.Name = v;
                foreach (var o in s.AllComponents())
                    foreach (var k in new[] { PropKeys.SourceComponent, PropKeys.TargetComponent })
                        if (o.Prop(k) == old) o.Props[k] = v;
            }, ltr: true, after: RenderAll)),
            hasText ? Kit.Row(c.Type is ComponentType.TextBox or ComponentType.NumberBox or ComponentType.DatePicker or ComponentType.ComboBox ? "التسمية" : "النص",
                Kit.Text(_w, "النص", () => c.Text, v => c.Text = v, multiline: c.Type == ComponentType.Label, after: RenderAll), "يمكن استخدام تعبير يبدأ بـ = مثل =\"مرحباً \" & UserName()") : new Border());

        // position / size
        if (parentLayout == LayoutMode.Absolute)
        {
            var grid = new Grid();
            for (var i = 0; i < 2; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var i = 0; i < 2; i++) grid.RowDefinitions.Add(new RowDefinition());
            void Cell(string label, Func<double?> g, Action<double?> st, int r, int col) { var e = Kit.Row(label, Kit.Number(_w, label, g, st, RenderAll)); Grid.SetRow(e, r); Grid.SetColumn(e, col); grid.Children.Add(e); }
            Cell("س (من اليمين)", () => c.X, v => c.X = Math.Max(0, v ?? 0), 0, 0); Cell("ص (من الأعلى)", () => c.Y, v => c.Y = Math.Max(0, v ?? 0), 0, 1);
            Cell("العرض", () => c.Width, v => c.Width = Math.Max(4, v ?? 100), 1, 0); Cell("الارتفاع", () => c.Height, v => c.Height = Math.Max(4, v ?? 30), 1, 1);
            Section("الموضع والحجم", grid, Kit.Check(_w, "مقفل (لا يتحرك بالسحب)", () => c.Locked, v => c.Locked = v, RenderAll),
                Kit.Row("التمدد مع النافذة", PCombo(c, "Anchor", [(null, "تلقائي (حسب الموضع)"), ("None", "ثابت"), ("Horizontal", "تمدد أفقي"), ("Vertical", "تمدد عمودي"), ("Both", "تمدد كامل")]),
                    "التلقائي: العناصر الملاصقة لحواف الشاشة تتمدد معها."));
        }
        else if (parentLayout == LayoutMode.Grid)
            Section("الموضع في الشبكة",
                Kit.Row("الصف", PNum(c, PropKeys.GridRow)), Kit.Row("العمود", PNum(c, PropKeys.GridColumn)),
                Kit.Row("امتداد الصفوف", PNum(c, PropKeys.RowSpan)), Kit.Row("امتداد الأعمدة", PNum(c, PropKeys.ColumnSpan)),
                PBool(c, "FixedSize", "حجم ثابت بدلاً من ملء الخلية"));
        else if (parentLayout == LayoutMode.Dock)
            Section("الإرساء",
                Kit.Row("الإرساء", PCombo(c, PropKeys.Dock, [(null, "أعلى"), ("Top", "أعلى"), ("Bottom", "أسفل"), ("Left", "يسار"), ("Right", "يمين")])),
                Kit.Row("العرض", Kit.Number(_w, "العرض", () => c.Width, v => c.Width = Math.Max(4, v ?? 100), RenderAll)),
                Kit.Row("الارتفاع", Kit.Number(_w, "الارتفاع", () => c.Height, v => c.Height = Math.Max(4, v ?? 30), RenderAll)), Ui.Text("آخر عنصر يملأ المساحة المتبقية.", 11, muted: true));
        else
            Section("الحجم",
                Kit.Row("العرض", Kit.Number(_w, "العرض", () => c.Width, v => c.Width = Math.Max(4, v ?? 100), RenderAll)),
                Kit.Row("الارتفاع", Kit.Number(_w, "الارتفاع", () => c.Height, v => c.Height = Math.Max(4, v ?? 30), RenderAll)));

        if (ComponentInfo.IsContainer(c.Type))
        {
            var items = new List<FrameworkElement>
            {
                Kit.Row("تخطيط العناصر الداخلية", Kit.Combo(_w, "تخطيط الحاوية", Kit.EnumItems<LayoutMode>(LayoutName), () => c.Layout, v => c.Layout = v, () => { RenderAll(); BuildInspector(); }))
            };
            if (c.Layout == LayoutMode.Grid)
            {
                items.Add(Kit.Row("صفوف", PText(c, PropKeys.GridRows, ltr: true), "مثال: auto,*,2*"));
                items.Add(Kit.Row("أعمدة", PText(c, PropKeys.GridColumns, ltr: true)));
                items.Add(PBool(c, "Resizable", "أعمدة قابلة لتغيير الحجم بالسحب في التشغيل"));
            }
            if (c.Layout == LayoutMode.Stack) items.Add(Kit.Row("الاتجاه", PCombo(c, PropKeys.Orientation, [(null, "عمودي"), ("Horizontal", "أفقي")])));
            if(c.Type==ComponentType.Card){items.Add(PBool(c,"Collapsible","إظهار زر طي وتوسيع"));if(c.PropBool("Collapsible"))items.Add(PBool(c,"Collapsed","البدء مطوية"));}
            if (c.Type == ComponentType.TabControl) items.Add(Kit.Row("التبويبات (مفصولة بفواصل)", PText(c, PropKeys.Tabs), "العنصر الداخلي يحدد تبويبه بالخاصية «التبويب» (0، 1، ...)."));
            items.Add(Ui.Text($"{c.Children.Count} عنصر داخلي. اسحب عنصراً إلى داخل الحاوية لنقله إليها.", 11, muted: true, wrap: true));
            Section("الحاوية", [.. items]);
        }
        if (ParentOf(c)?.Type == ComponentType.TabControl)
            Section("التبويب", Kit.Row("رقم التبويب (يبدأ من 0)", PNum(c, PropKeys.Tab)));

        DataSection(s, c);
        AppearanceSection(c);

        Section("السلوك والصلاحيات",
            Kit.Check(_w, "ظاهر", () => c.Visible, v => c.Visible = v, RenderAll),
            Kit.Check(_w, "مفعّل", () => c.Enabled, v => c.Enabled = v, RenderAll),
            Kit.Row("يظهر فقط إذا (تعبير)", ExprBox("شرط الظهور", () => c.VisibleWhen, v => c.VisibleWhen = v), "مثال: IsInRole(\"مدير\") أو [txtStatus] = \"مفتوح\""),
            Kit.Row("يُفعّل فقط إذا (تعبير)", ExprBox("شرط التفعيل", () => c.EnabledWhen, v => c.EnabledWhen = v)),
            Kit.Row("يتطلب دوراً", Kit.Combo(_w, "الدور المطلوب", RoleItems(), () => c.RequiredRole, v => c.RequiredRole = v, RenderAll), "الإخفاء في الواجهة فقط؛ الحماية الفعلية للبيانات تتم في طبقة الخدمات حسب صلاحيات الجداول."),
            Kit.Row("تلميح", PText(c, PropKeys.Tooltip, rerender: false)));

        EventsSection(s, c);
    }

    private IEnumerable<(string?, string)> RoleItems()
    {
        yield return (null, "— الجميع —");
        foreach (var r in _w.S.Sys.Users.Roles()) yield return (r.Name, r.Name);
    }

    private TextBox ExprBox(string what, Func<string?> get, Action<string?> set) =>
        Kit.Text(_w, what, get, v =>
        {
            if (v is not null && !Core.Expressions.ExpressionParser.TryParse(v.TrimStart('='), out _, out var err)) throw new HudHudException(ErrorCategory.Validation, "خطأ في التعبير: " + err);
            set(v);
        }, ltr: true, after: RenderAll);

    private void DataSection(ScreenDef s, ComponentDef c)
    {
        var t = TableOf(c);
        var items = new List<FrameworkElement>();
        void TablePicker() => items.Add(Kit.Row("الجدول", PCombo(c, PropKeys.TableId, Kit.Tables(_w), () => { RenderAll(); BuildInspector(); })));
        void FieldPicker(string key, string label, Func<FieldDef, bool>? where = null, string? help = null) => items.Add(Kit.Row(label, PCombo(c, key, Kit.Fields(t, true, where)), help));
        void FilterEditor()
        {
            if (t is null) return;
            var has = c.Prop(PropKeys.Filter) is not null;
            items.Add(Ui.Row(Ui.Btn(has ? "⏷ تعديل التصفية الثابتة" : "⏷ تصفية ثابتة", () =>
            {
                var cur = c.Prop(PropKeys.Filter) is { } j ? Json.Deserialize<ConditionNode>(j) : null;
                var r = Runtime.FilterDialog.Edit(_w.S, t, cur);
                if (!r.Accepted) return;
                _w.Change("تصفية ثابتة", () => { if (r.Filter is null || r.Filter.IsEmptyGroup) c.Props.Remove(PropKeys.Filter); else c.Props[PropKeys.Filter] = Json.Serialize(r.Filter, false); });
                BuildInspector();
            }), has ? Ui.Btn("✕", () => { _w.Change("إزالة التصفية", () => c.Props.Remove(PropKeys.Filter)); BuildInspector(); }, tooltip: "إزالة التصفية") : new Border()));
        }
        void SourcePicker(string help = "عنصر جدول/قائمة يحدد السجل المعروض") => items.Add(Kit.Row("مصدر السجل", PCombo(c, PropKeys.SourceComponent, ComponentNames(x => x.Type is ComponentType.DataGrid or ComponentType.ListView or ComponentType.TreeView or ComponentType.Kanban or ComponentType.Calendar or ComponentType.Timeline or ComponentType.Gantt)), help));
        var aggs = Kit.EnumItems<AggregateKind>(a => a switch { AggregateKind.Count => "عدد", AggregateKind.Sum => "مجموع", AggregateKind.Average => "متوسط", AggregateKind.Min => "أدنى", AggregateKind.Max => "أعلى", AggregateKind.CountDistinct => "عدد مميز", _ => "بدون" })
            .Where(a => a.Item1 != AggregateKind.None).Select(a => ((string?)a.Item1.ToString(), a.Item2));
        var periods = new (string?, string)[] { (null, "بدون"), ("day", "يوم"), ("week", "أسبوع"), ("month", "شهر"), ("quarter", "ربع سنة"), ("year", "سنة") };

        switch (c.Type)
        {
            case ComponentType.Shape:
                items.Add(Kit.Row("الشكل",PCombo(c,"ShapeKind",WidgetMath.Shapes.Select(x=>((string?)x.Key,x.Title)))));
                if(!WidgetMath.Shape(c).Open)items.Add(Kit.Row("التعبئة",PColor(c,"Fill")));
                items.Add(Kit.Row("لون الخط",PColor(c,"Stroke")));items.Add(Kit.Row("سمك الخط",PNum(c,"StrokeWidth")));
                items.Add(Kit.Row("تدوير الشكل بالدرجات",PNum(c,"Angle")));items.Add(Kit.Row("العتامة 0–100",PNum(c,"ShapeOpacity")));items.Add(PBool(c,"Dashed","خط متقطع"));
                break;
            case ComponentType.Gauge:
                TablePicker();
                if(t!=null){FilterEditor();items.Add(Kit.Row("الدالة",PCombo(c,PropKeys.Aggregate,aggs)));FieldPicker(PropKeys.ValueFieldId,"حقل رقمي",f=>FieldTypeInfo.IsNumeric(f.Type));}
                else {items.Add(Kit.Row("مصدر تفاعلي",PCombo(c,PropKeys.SourceComponent,ComponentNames(o=>o.Type is ComponentType.NumberBox or ComponentType.Slider or ComponentType.Rating or ComponentType.Stepper or ComponentType.Calculator or ComponentType.Timer or ComponentType.DateRange))));
                    if(c.Prop(PropKeys.SourceComponent)==null)items.Add(Kit.Row("القيمة أو التعبير",PText(c,PropKeys.Value),"مثال: =[slider1]"));}
                items.Add(Kit.Row("الحد الأدنى",PNum(c,PropKeys.Minimum)));items.Add(Kit.Row("الهدف",PNum(c,PropKeys.Maximum)));items.Add(Kit.Row("لون الإنجاز",PColor(c,"Fill")));break;
            case ComponentType.Slider or ComponentType.Stepper:
                items.Add(Kit.Row("الحد الأدنى",PNum(c,PropKeys.Minimum)));items.Add(Kit.Row("الحد الأعلى",PNum(c,PropKeys.Maximum)));items.Add(Kit.Row("مقدار الخطوة",PNum(c,"Step")));
                goto case ComponentType.Rating;
            case ComponentType.Rating:
                items.Add(Kit.Row("القيمة الأولية أو التعبير",PText(c,PropKeys.Value)));VariableRow(items,c);break;
            case ComponentType.ColorInput:items.Add(Kit.Row("اللون الأولي",PColor(c,PropKeys.Value)));VariableRow(items,c);break;
            case ComponentType.Timer:
                items.Add(PBool(c,"Countdown","عد تنازلي"));if(c.PropBool("Countdown"))items.Add(Kit.Row("المدة بالثواني",PNum(c,"Seconds"),"من 1 إلى 604800"));VariableRow(items,c);break;
            case ComponentType.DateRange:items.Add(Ui.Text($"الأيام: [{c.Name}] · البداية: [{c.Name}_Start] · النهاية: [{c.Name}_End]",12,wrap:true));break;
            case ComponentType.Clock:items.Add(Kit.Row("شكل العرض",PCombo(c,"ClockMode",[("Time","الوقت"),("Date","التاريخ"),("DateTime","تاريخ ووقت"),("Week","اليوم والأسبوع")])));break;
            case ComponentType.TextViewer:items.Add(Kit.Row("النص أو تعبير مصدره",PText(c,PropKeys.Value,true)));items.Add(PBool(c,"JsonView","تنسيق JSON"));break;
            case ComponentType.Calculator:
                items.Add(Kit.Row("عملية الحساب",PCombo(c,"Calculation",WidgetMath.Calculations.Select(x=>((string?)x.Key,x.Label)))));
                items.Add(Kit.Row("القيمة الأولى",PText(c,PropKeys.Value)));items.Add(Kit.Row("القيمة الثانية أو النسبة",PText(c,"Operand")));VariableRow(items,c);break;
            case ComponentType.DataGrid:
                items.Add(Kit.Row("استعلام محفوظ (عرض للقراءة فقط)",PCombo(c,PropKeys.QueryId,_w.Design.Queries.Select(q=>((string?)q.Id,q.Name)).Prepend(((string?)null,"بدون — جدول عادي")),BuildInspector)));
                if(c.Prop(PropKeys.QueryId) is {} qid)
                {
                    items.Add(Ui.Text("تُستخدم الأعمدة والفلاتر من آخر تعريف محفوظ. أحداث تحديد السجل غير متاحة في نتائج التجميع.",12,muted:true,wrap:true));
                    items.Add(Ui.Btn("فتح الاستعلام",()=>_w.Show<QueriesDesigner>().Open(qid)));
                    break;
                }
                TablePicker(); FilterEditor();
                if (t is not null) items.Add(Kit.Row("الأعمدة (أسماء داخلية مفصولة بفواصل)", PText(c, PropKeys.Columns, ltr: true), "فارغ = كل الحقول الظاهرة في القوائم. المتاح: " + string.Join(", ", t.OrderedFields.Select(f => f.Name))));
                items.Add(Kit.Row("شريط الأدوات", PCombo(c, PropKeys.ShowToolbar, [(null, "كامل"), ("compact", "مختصر"), ("false", "مخفي")])));
                items.Add(PBool(c, PropKeys.AllowAdd, "السماح بالإضافة", true)); items.Add(PBool(c, PropKeys.AllowEdit, "السماح بالفتح/التعديل", true)); items.Add(PBool(c, PropKeys.AllowDelete, "السماح بالحذف", true));
                items.Add(Kit.Row("عدد الصفوف في الصفحة", PNum(c, PropKeys.PageSize)));
                items.Add(Kit.Row("نموذج الفتح", PCombo(c, PropKeys.FormId, FormItems(t))));
                break;
            case ComponentType.ListView or ComponentType.Timeline:
                TablePicker(); FilterEditor(); FieldPicker(PropKeys.TitleFieldId, "حقل العنوان");
                if (c.Type == ComponentType.Timeline) FieldPicker(PropKeys.DateFieldId, "حقل التاريخ", f => FieldTypeInfo.IsDate(f.Type));
                items.Add(Kit.Row("عدد العناصر", PNum(c, PropKeys.PageSize)));
                break;
            case ComponentType.TreeView:
                TablePicker(); FilterEditor(); FieldPicker(PropKeys.TitleFieldId, "حقل العنوان");
                FieldPicker(PropKeys.ParentFieldId, "حقل الأب (علاقة ذاتية)", f => f.Type == FieldType.Relation && f.Settings.RelationTableId == t?.Id);
                break;
            case ComponentType.Kanban:
                TablePicker(); FilterEditor(); FieldPicker(PropKeys.StatusFieldId, "حقل الحالة (الأعمدة)", f => f.Type == FieldType.SingleChoice); FieldPicker(PropKeys.TitleFieldId, "حقل العنوان");
                break;
            case ComponentType.Calendar:
                TablePicker(); FilterEditor(); FieldPicker(PropKeys.DateFieldId, "حقل التاريخ", f => FieldTypeInfo.IsDate(f.Type)); FieldPicker(PropKeys.TitleFieldId, "حقل العنوان");
                break;
            case ComponentType.Gantt:
                TablePicker(); FilterEditor(); FieldPicker(PropKeys.DateFieldId, "تاريخ البداية", f => FieldTypeInfo.IsDate(f.Type)); FieldPicker(PropKeys.EndDateFieldId, "تاريخ النهاية", f => FieldTypeInfo.IsDate(f.Type)); FieldPicker(PropKeys.TitleFieldId, "حقل العنوان");
                break;
            case ComponentType.Chart:
                TablePicker(); FilterEditor();
                items.Add(Kit.Row("نوع الرسم", PCombo(c, PropKeys.ChartType, Enum.GetNames<Controls.ChartKind>().Select(n => ((string?)n, n switch { "Bar" => "أعمدة", "HorizontalBar" => "أشرطة أفقية", "Line" => "خطي", "Area" => "مساحي", "Pie" => "دائري", "Donut" => "حلقي", "Funnel" => "قمعي", _ => "جدول" })))));
                FieldPicker(PropKeys.GroupFieldId, "التجميع حسب");
                items.Add(Kit.Row("فترة زمنية (لحقول التاريخ)", PCombo(c, PropKeys.Period, periods)));
                items.Add(Kit.Row("الدالة", PCombo(c, PropKeys.Aggregate, aggs)));
                FieldPicker(PropKeys.ValueFieldId, "حقل القيمة", f => FieldTypeInfo.IsNumeric(f.Type));
                items.Add(Kit.Row("أقصى عدد للمجموعات", PNum(c, "MaxGroups")));
                break;
            case ComponentType.Kpi:
                TablePicker(); FilterEditor();
                items.Add(Kit.Row("الدالة", PCombo(c, PropKeys.Aggregate, aggs)));
                FieldPicker(PropKeys.ValueFieldId, "حقل القيمة", f => FieldTypeInfo.IsNumeric(f.Type));
                items.Add(Kit.Row("الفترة", PCombo(c, PropKeys.Period, periods)));
                FieldPicker(PropKeys.DateFieldId, "حقل تاريخ الفترة (فارغ = تاريخ الإنشاء)", f => FieldTypeInfo.IsDate(f.Type));
                items.Add(ProjectionPicker.Kpi(_w, c, BuildInspector));
                items.Add(PBool(c, PropKeys.ComparePrevious, "مقارنة بالفترة السابقة"));
                items.Add(Kit.Row("التنسيق", PText(c, PropKeys.Format, ltr: true), "مثال: N0 أو N2 أو P0"));
                items.Add(Kit.Row("الأيقونة", PText(c, PropKeys.Icon)));
                break;
            case ComponentType.Form:
                TablePicker(); items.Add(Kit.Row("النموذج", PCombo(c, PropKeys.FormId, FormItems(t))));
                SourcePicker("فارغ = نموذج سجل جديد. عند الربط يعرض السجل المحدد في العنصر المصدر.");
                break;
            case ComponentType.RecordDetails or ComponentType.AttachmentGallery:
                TablePicker(); SourcePicker();
                break;
            case ComponentType.Signature:
                TablePicker(); SourcePicker(); FieldPicker(PropKeys.FieldId, "حقل التوقيع", f => f.Type is FieldType.Signature or FieldType.Image);
                break;
            case ComponentType.FilterPanel:
                TablePicker();
                items.Add(Kit.Row("العنصر المستهدف بالتصفية", PCombo(c, PropKeys.TargetComponent, ComponentNames(x => x.Type is ComponentType.DataGrid or ComponentType.ListView or ComponentType.Chart or ComponentType.Kpi or ComponentType.Gauge or ComponentType.Kanban or ComponentType.Calendar))));
                items.Add(Kit.Row("الحقول (أسماء داخلية)", PText(c, PropKeys.Columns, ltr: true)));
                break;
            case ComponentType.ComboBox or ComponentType.MultiSelect or ComponentType.RadioButton:
                if(c.Type==ComponentType.ComboBox)items.Add(PBool(c,"Searchable","بحث داخل الخيارات (ارتفاع مقترح 82)"));
                items.Add(Kit.Row("خيارات ثابتة (مفصولة بفواصل)", PText(c, PropKeys.Choices)));
                items.Add(Ui.Text("أو اربط بجدول/حقل اختيار:", 11, muted: true));
                TablePicker(); FieldPicker(PropKeys.FieldId, "حقل الخيارات (اختيار)", f => f.Type is FieldType.SingleChoice or FieldType.MultiChoice);
                FieldPicker(PropKeys.TitleFieldId, "أو حقل العرض من سجلات الجدول");
                if (c.Type == ComponentType.RadioButton) items.Add(Kit.Row("الاتجاه", PCombo(c, PropKeys.Orientation, [(null, "عمودي"), ("Horizontal", "أفقي")])));
                items.Add(Kit.Row("القيمة الأولية", PText(c, PropKeys.Value)));
                VariableRow(items, c);
                break;
            case ComponentType.TextBox or ComponentType.NumberBox or ComponentType.RichTextBox or ComponentType.DatePicker or ComponentType.TimePicker or ComponentType.CheckBox or ComponentType.ToggleSwitch or ComponentType.FilePicker:
                items.Add(Kit.Row("القيمة الأولية", PText(c, PropKeys.Value), "ثابتة أو تعبير يبدأ بـ ="));
                if (c.Type is ComponentType.TextBox or ComponentType.NumberBox) items.Add(Kit.Row("نص إرشادي", PText(c, PropKeys.Placeholder)));
                if(c.Type==ComponentType.TextBox){items.Add(PBool(c,"Multiline","متعدد الأسطر"));items.Add(PBool(c,"Counter","عداد الأحرف والكلمات"));items.Add(PBool(c,"ReadOnly","قراءة فقط"));items.Add(Kit.Row("أقصى عدد للأحرف (0 بلا حد)",PNum(c,"MaxLength")));}
                if (c.Type == ComponentType.FilePicker) items.Add(Kit.Row("مرشح الملفات", PText(c, "Filter", ltr: true), "مثال: صور|*.png;*.jpg"));
                VariableRow(items, c);
                break;
            case ComponentType.SearchBox:
                items.Add(Kit.Row("يبحث في العنصر", PCombo(c, PropKeys.TargetComponent, ComponentNames(x => x.Type is ComponentType.DataGrid or ComponentType.ListView or ComponentType.Kanban))));
                items.Add(Kit.Row("نص إرشادي", PText(c, PropKeys.Placeholder)));
                break;
            case ComponentType.Image:
                items.Add(Kit.Row("مسار الصورة", PText(c, PropKeys.ImagePath, ltr: true), "مسار نسبي داخل مجلد النظام أو مطلق."));
                items.Add(Ui.Btn("📁 اختيار صورة ونسخها إلى النظام", () =>
                {
                    var f = Ui.OpenFile("صور|*.png;*.jpg;*.jpeg;*.bmp;*.gif");
                    if (f is null) return;
                    var dir = System.IO.Path.Combine(_w.S.Sys.Context.Paths.Root, "Assets");
                    System.IO.Directory.CreateDirectory(dir);
                    var name = $"{Domain.Ids.New()[..8]}{System.IO.Path.GetExtension(f).ToLowerInvariant()}";
                    System.IO.File.Copy(f, System.IO.Path.Combine(dir, name));
                    _w.Change("صورة", () => c.Props[PropKeys.ImagePath] = "Assets/" + name);
                    RenderAll();
                }));
                items.Add(Kit.Row("التمدد", PCombo(c, "Stretch", [(null, "احتواء"), ("Fill", "ملء")])));
                break;
            case ComponentType.QrCode or ComponentType.Barcode:
                items.Add(Kit.Row("القيمة", PText(c, PropKeys.Value), "ثابتة أو تعبير مثل =[grid_SelectedId]"));
                break;
            case ComponentType.ProgressBar:
                items.Add(Kit.Row("القيمة", PText(c, PropKeys.Value))); items.Add(Kit.Row("الحد الأدنى", PNum(c, PropKeys.Minimum))); items.Add(Kit.Row("الحد الأقصى", PNum(c, PropKeys.Maximum)));
                break;
            case ComponentType.Button:
                items.Add(Kit.Row("النمط", PCombo(c, "Style", [(null, "أساسي"), ("Default", "عادي"), ("Danger", "تحذيري")])));
                items.Add(Kit.Row("الأيقونة", PText(c, PropKeys.Icon)));
                items.Add(Kit.Row("جدول السياق للإجراءات", PCombo(c, PropKeys.TableId, Kit.Tables(_w))));
                items.Add(Kit.Row("العنصر المصدر للسجل المحدد", PCombo(c, PropKeys.SourceComponent, ComponentNames(x => x.Type is ComponentType.DataGrid or ComponentType.ListView or ComponentType.TreeView or ComponentType.Kanban))));
                break;
            case ComponentType.Label:
                items.Add(Kit.Row("الأيقونة", PText(c, PropKeys.Icon)));
                break;
            case ComponentType.Navigation:
                items.Add(Kit.Row("الاتجاه", PCombo(c, PropKeys.Orientation, [(null, "عمودي"), ("Horizontal", "أفقي")])));
                break;
        }
        if (items.Count > 0) Section("البيانات والربط", [.. items]);
    }

    private static void VariableRow(List<FrameworkElement> items, ComponentDef c) =>
        items.Add(Ui.Text($"قيمة العنصر متاحة في التعبيرات باسم [{c.Prop(PropKeys.Variable) ?? c.Name}]", 11, muted: true, wrap: true));

    private IEnumerable<(string?, string)> FormItems(TableDef? t)
    {
        yield return (null, "— النموذج الافتراضي —");
        foreach (var f in _w.Design.Forms.Where(f => t is null || f.TableId == t.Id)) yield return (f.Id, f.ToString());
    }

    private void AppearanceSection(ComponentDef c)
    {
        Section("المظهر",
            Kit.Row("لون النص", PColor(c, PropKeys.Foreground)),
            Kit.Row("لون الخلفية", PColor(c, PropKeys.Background)),
            Kit.Row("لون الحد", PColor(c, PropKeys.BorderColor)),
            Kit.Row("سمك الحد", PNum(c, PropKeys.BorderThickness)),
            Kit.Row("استدارة الزوايا", PNum(c, PropKeys.CornerRadius)),
            Kit.Row("حجم الخط", PNum(c, PropKeys.FontSize)),
            Kit.Row("وزن الخط", PCombo(c, PropKeys.FontWeight, [(null, "عادي"), ("Bold", "عريض"), ("SemiBold", "نصف عريض"), ("Light", "خفيف")])),
            Kit.Row("الخط", PText(c, PropKeys.FontFamily), "مثال: Segoe UI أو Tahoma"),
            Kit.Row("محاذاة النص", PCombo(c, PropKeys.TextAlign, [(null, "يمين"), ("Center", "وسط"), ("Left", "يسار")])),
            Kit.Row("الحشوة الداخلية", PText(c, PropKeys.Padding, ltr: true), "رقم أو 4 أرقام: 8 أو 8,4,8,4"),
            Kit.Row("الهامش", PText(c, PropKeys.Margin, ltr: true)),
            PBool(c, PropKeys.Shadow, "ظل"));
    }

    private static IEnumerable<(string Key, string Label)> EventsFor(ComponentType t) => t switch
    {
        ComponentType.Slider or ComponentType.Rating or ComponentType.Stepper or ComponentType.ColorInput or ComponentType.Calculator or ComponentType.DateRange => [("Changed","عند تغير القيمة")],
        ComponentType.Timer => [("Elapsed","عند انتهاء العد التنازلي")],
        ComponentType.Shape or ComponentType.Gauge or ComponentType.Profile or ComponentType.Button or ComponentType.Label or ComponentType.Image or ComponentType.Card or ComponentType.Kpi or ComponentType.Chart => [("Click", "عند النقر")],
        ComponentType.TextBox or ComponentType.SearchBox or ComponentType.NumberBox => [("Changed", "عند تغيير القيمة"), ("Enter", "عند ضغط Enter")],
        ComponentType.RichTextBox or ComponentType.DatePicker or ComponentType.TimePicker or ComponentType.ComboBox or ComponentType.MultiSelect or ComponentType.CheckBox
            or ComponentType.RadioButton or ComponentType.ToggleSwitch or ComponentType.FilePicker or ComponentType.FilterPanel or ComponentType.Kanban => [("Changed", "عند التغيير")],
        ComponentType.DataGrid or ComponentType.ListView or ComponentType.TreeView or ComponentType.Calendar or ComponentType.Timeline or ComponentType.Gantt => [("SelectionChanged", "عند تغيير التحديد"), ("RowDoubleClick", "عند النقر المزدوج على سجل")],
        ComponentType.Form or ComponentType.Signature => [("Saved", "بعد الحفظ")],
        _ => []
    };

    private void EventsSection(ScreenDef s, ComponentDef c)
    {
        if(c.Type==ComponentType.Timer && !c.PropBool("Countdown") || c.Type==ComponentType.DataGrid && c.Prop(PropKeys.QueryId)!=null)return;
        var evs = EventsFor(c.Type).ToList();
        if (evs.Count == 0) return;
        var items = new List<FrameworkElement>();
        foreach (var (key, label) in evs)
        {
            var steps = c.Events.TryGetValue(key, out var st) ? st : [];
            var k = key; var l = label;
            items.Add(Kit.Row(label, Ui.Btn($"⚡ {ActionEditor.Summary(steps)}", () =>
            {
                var cur = c.Events.TryGetValue(k, out var x) ? x : [];
                var r = ActionEditor.Edit(_w, $"{c.Name} — {l}", cur, TableOf(c) ?? (c.Prop(PropKeys.SourceComponent) is { } src ? TableOf(s.FindComponent(src) ?? c) : null), s.AllComponents().Select(o => o.Name));
                if (r is null) return;
                _w.Change("إجراءات " + l, () => { if (r.Count == 0) c.Events.Remove(k); else c.Events[k] = r; });
                RenderAll();
            })));
        }
        Section("الأحداث والإجراءات", [.. items]);
    }
}
