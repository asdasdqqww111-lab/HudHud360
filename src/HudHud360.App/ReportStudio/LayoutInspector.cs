using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Data;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Reporting.Layout;

namespace HudHud360.App.ReportStudio;

/// <summary>Property panel of the designer: element, band, multi-selection or report (page, pagination, formats, theme, data, watermarks).</summary>
public sealed class LayoutInspector : StackPanel
{
    private readonly ReportServices _rs;
    private readonly DesignSession _ds;
    private readonly DesignSurface _surface;
    private static readonly string[] Fonts = ["Noto Naskh Arabic", "Noto Kufi Arabic", "Noto Sans"];

    public LayoutInspector(ReportServices rs, DesignSession ds, DesignSurface surface)
    {
        _rs = rs; _ds = ds; _surface = surface;
        Margin = new Thickness(10);
    }

    private ReportLayout L => _ds.Layout;
    private TableDef? Table => L.Data.TableId is { } id ? _rs.S.Sys.Context.Design.Table(id) : null;

    /// <summary>Fields the designer may bind: hidden fields of the current user are never offered.</summary>
    private List<FieldDef> Fields() => Table is { } t ? t.OrderedFields.Where(f => _rs.User.FieldAccessFor(t.Id, f.Id) != FieldAccess.Hidden).ToList() : [];

    private ComboBox FieldCombo(string? selected, Action<string?> changed, bool allowNone = true, Func<FieldDef, bool>? filter = null)
    {
        var items = new List<(string? Path, string Label)>();
        if (allowNone) items.Add((null, "—"));
        items.AddRange(Fields().Where(f => filter?.Invoke(f) ?? true).Select(f => ((string?)f.Name, f.DisplayName)));
        if (selected is not null && items.All(i => i.Path != selected)) items.Add((selected, selected + " ⚠"));
        return ReportUi.Combo(items, items.FirstOrDefault(i => i.Path == selected), i => i.Label, i => changed(i.Path));
    }

    public void Refresh()
    {
        Children.Clear();
        var sel = _surface.Selection.Select(id => _ds.Find(id)).Where(x => x is not null).Select(x => x!.Value).ToList();
        if (sel.Count == 1) ElementPanel(sel[0].Band, sel[0].Element);
        else if (sel.Count > 1) MultiPanel(sel.Select(x => x.Element).ToList());
        else if (_surface.SelectedBand is { } bid && L.Band(bid) is { } band) BandPanel(band);
        else ReportPanel();
    }

    private void Add(UIElement e) => Children.Add(e);
    private void Edit(string label, Action<ReportLayout> change) => _ds.Execute(label, change);
    private void EditEl(LayoutElement e, string label, Action<LayoutElement> change) => _ds.Update(e.Id, label, change);

    // ------------------------------------------------------------------ element
    private void ElementPanel(LayoutBand band, LayoutElement e)
    {
        Add(Ui.Text($"{ReportUi.Glyph(e.Kind)}  {ReportUi.Label(e.Kind)}", 15, bold: true));
        Add(ReportUi.Field("الاسم", ReportUi.Str(e.Name, v => EditEl(e, "تسمية", x => x.Name = v))));
        Add(Ui.Muted(Ui.Text($"في الشريط: {(string.IsNullOrWhiteSpace(band.Name) ? ReportUi.Label(band.Kind) : band.Name)}", 11)));

        Add(ReportUi.Section("الموضع والحجم (مم)"));
        Add(ReportUi.Field("X / Y", Ui.Row(ReportUi.Num(e.X, v => _ds.SetBounds(e.Id, v, e.Y, e.W, e.H)), ReportUi.Num(e.Y, v => _ds.SetBounds(e.Id, e.X, v, e.W, e.H)))));
        Add(ReportUi.Field("العرض / الارتفاع", Ui.Row(ReportUi.Num(e.W, v => _ds.SetBounds(e.Id, e.X, e.Y, v, e.H), 0), ReportUi.Num(e.H, v => _ds.SetBounds(e.Id, e.X, e.Y, e.W, v), 0))));
        Add(ReportUi.Field("التدوير °", ReportUi.Num(e.Rotation, v => _ds.Rotate(e.Id, v), -360, 360)));

        Add(ReportUi.Section("المحتوى"));
        switch (e.Kind)
        {
            case ElementKind.Text:
            case ElementKind.Stamp:
            case ElementKind.Checkbox:
            case ElementKind.Icon:
                Add(ReportUi.Str(e.Text, v => EditEl(e, "نص", x => x.Text = v), multiline: e.Kind == ElementKind.Text));
                if (e.Kind == ElementKind.Text) Add(TokenMenu(t => EditEl(e, "إدراج رمز", x => x.Text = (x.Text ?? "") + t)));
                break;
            case ElementKind.Field:
                Add(ReportUi.Field("الحقل", FieldCombo(e.Binding, v => EditEl(e, "ربط الحقل", x => x.Binding = v))));
                Add(ReportUi.Field("التنسيق", ReportUi.Str(e.Format, v => EditEl(e, "تنسيق", x => x.Format = string.IsNullOrWhiteSpace(v) ? null : v.Trim()))));
                Add(Ui.Muted(Ui.Text("أمثلة: yyyy/MM/dd • HH:mm • N2 • #,##0.00 • P0", 11, wrap: true)));
                Add(ReportUi.Field("نص بديل", ReportUi.Str(e.Text, v => EditEl(e, "نص", x => x.Text = string.IsNullOrWhiteSpace(v) ? null : v))));
                break;
            case ElementKind.PageNumber:
                Add(Ui.Muted(Ui.Text("يستخدم صيغة الترقيم من إعدادات التقرير، أو نصاً مخصصاً يحتوي {page} و{pages}.", 11, wrap: true)));
                Add(ReportUi.Field("نص مخصص", ReportUi.Str(e.Text, v => EditEl(e, "نص الترقيم", x => x.Text = string.IsNullOrWhiteSpace(v) ? null : v))));
                break;
            case ElementKind.Image:
            case ElementKind.Logo:
                Add(Ui.Row(Ui.Btn("اختيار صورة…", () => PickImage(r => EditEl(e, "صورة", x => x.Resource = r))), Ui.Btn("شعار النظام", () => EditEl(e, "صورة", x => x.Resource = "logo"))));
                Add(ReportUi.Field("من حقل", FieldCombo(e.Binding, v => EditEl(e, "ربط الصورة", x => x.Binding = v), filter: f => f.Type is FieldType.Image or FieldType.Signature)));
                Add(ReportUi.Field("الملاءمة", ReportUi.EnumCombo(e.Fit, f => f switch { ImageFit.Contain => "احتواء", ImageFit.Cover => "تغطية (قص)", ImageFit.Stretch => "تمديد", _ => "الحجم الأصلي" }, v => EditEl(e, "ملاءمة", x => x.Fit = v))));
                break;
            case ElementKind.Barcode:
            case ElementKind.QrCode:
                Add(ReportUi.Field("القيمة", ReportUi.Str(e.Text, v => EditEl(e, "قيمة الرمز", x => x.Text = string.IsNullOrWhiteSpace(v) ? null : v))));
                Add(ReportUi.Field("أو من حقل", FieldCombo(e.Binding, v => EditEl(e, "ربط الرمز", x => x.Binding = v))));
                if (e.Kind == ElementKind.Barcode) Add(Ui.Muted(Ui.Text("Code 128: أحرف لاتينية وأرقام فقط.", 11)));
                break;
            case ElementKind.Table: TablePanel(e); break;
            case ElementKind.Chart: ChartPanel(e); break;
            case ElementKind.Signature: SignaturePanel(e); break;
        }

        if (e.Kind is not (ElementKind.Table or ElementKind.Chart)) StylePanel([e]);

        Add(ReportUi.Section("السلوك"));
        Add(ReportUi.Field("الصفحات", ReportUi.EnumCombo(e.Pages, ReportUi.Label, v => EditEl(e, "صفحات الظهور", x => x.Pages = v))));
        Add(ReportUi.Check("يتمدد مع المحتوى", e.CanGrow, v => EditEl(e, "تمدد", x => x.CanGrow = v)));
        Add(ReportUi.Check("مخفي", e.Hidden, v => _ds.SetHidden([e.Id], v)));
        Add(ReportUi.Check("مقفل", e.Locked, v => _ds.SetLocked([e.Id], v)));
        if (Table is { } t)
        {
            Add(Ui.Row(Ui.Btn(e.VisibleWhen is null ? "شرط الظهور…" : "✔ شرط الظهور…", () => EditCondition(t, e.VisibleWhen, c => EditEl(e, "شرط الظهور", x => x.VisibleWhen = c))),
                Ui.Btn("قواعد التنسيق الشرطي (" + e.Rules.Count + ")…", () => RulesDialog(t, e.Rules, rules => EditEl(e, "تنسيق شرطي", x => x.Rules = rules)))));
        }
    }

    private void StylePanel(List<LayoutElement> els)
    {
        var s = els[0].Style;
        void All(string label, Action<ElementStyle> change) => _ds.Execute(label, _ => { foreach (var e in els) if (_ds.Find(e.Id) is { } f) change(f.Element.Style); });
        Add(ReportUi.Section("التنسيق"));
        Add(ReportUi.Field("الخط", ReportUi.Combo(new string?[] { null }.Concat(Fonts), s.FontFamily, f => f ?? "خط القالب", v => All("الخط", x => x.FontFamily = v))));
        Add(ReportUi.Field("الحجم", ReportUi.Num(s.FontSize ?? L.Theme.FontSize, v => All("حجم الخط", x => x.FontSize = v), 3, 200)));
        Add(Ui.Row(
            ReportUi.Check("عريض", s.Bold, v => All("عريض", x => x.Bold = v)), ReportUi.Check("مائل", s.Italic, v => All("مائل", x => x.Italic = v)),
            ReportUi.Check("تسطير", s.Underline, v => All("تسطير", x => x.Underline = v)), ReportUi.Check("يتوسطه خط", s.Strike, v => All("خط", x => x.Strike = v))));
        Add(ReportUi.Field("اللون", ColorBox(s.Color, v => All("لون النص", x => x.Color = v))));
        Add(ReportUi.Field("الخلفية", ColorBox(s.Background, v => All("الخلفية", x => x.Background = v))));
        Add(ReportUi.Field("الشفافية", ReportUi.Num(s.Opacity, v => All("الشفافية", x => x.Opacity = v), 0, 1)));
        Add(ReportUi.Field("المحاذاة", ReportUi.EnumCombo(s.Align, a => a switch { HAlign.Start => "البداية", HAlign.Center => "الوسط", HAlign.End => "النهاية", _ => "ضبط" }, v => All("محاذاة", x => x.Align = v))));
        Add(ReportUi.Field("رأسياً", ReportUi.EnumCombo(s.VAlign, a => a switch { VAlign.Top => "أعلى", VAlign.Middle => "وسط", _ => "أسفل" }, v => All("محاذاة رأسية", x => x.VAlign = v))));
        Add(ReportUi.Field("الاتجاه", ReportUi.EnumCombo(s.Direction, d => d switch { TextDirection.Auto => "حسب التقرير", TextDirection.RightToLeft => "من اليمين", _ => "من اليسار" }, v => All("الاتجاه", x => x.Direction = v))));
        Add(ReportUi.Field("تباعد الأسطر", ReportUi.Num(s.LineHeight, v => All("تباعد الأسطر", x => x.LineHeight = v), 0.8, 3)));
        Add(ReportUi.Field("الحشوة (مم)", ReportUi.Num(s.Padding, v => All("الحشوة", x => x.Padding = v), 0, 50)));
        Add(ReportUi.Field("الحد", ReportUi.EnumCombo(s.Border, b => b switch { BorderStyle.None => "بدون", BorderStyle.Solid => "متصل", BorderStyle.Dashed => "متقطع", _ => "منقط" }, v => All("الحد", x => x.Border = v))));
        Add(ReportUi.Field("سمك / لون الحد", Ui.Row(ReportUi.Num(s.BorderWidth, v => All("سمك الحد", x => x.BorderWidth = v), 0, 10), ColorBox(s.BorderColor, v => All("لون الحد", x => x.BorderColor = v)))));
        Add(ReportUi.Field("استدارة (مم)", ReportUi.Num(s.Radius, v => All("الاستدارة", x => x.Radius = v), 0, 100)));
        Add(Ui.Row(ReportUi.Check("ظل", s.Shadow, v => All("الظل", x => x.Shadow = v)), ReportUi.Check("التفاف النص", s.Wrap, v => All("التفاف", x => x.Wrap = v))));
        Add(ReportUi.Field("أقصى أسطر", ReportUi.Num(s.MaxLines, v => All("أقصى أسطر", x => x.MaxLines = (int)v), 0, 500)));
    }

    private static FrameworkElement ColorBox(string? value, Action<string?> commit)
    {
        var swatch = new Border { Width = 22, Height = 18, BorderThickness = new Thickness(1), BorderBrush = System.Windows.Media.Brushes.Gray, Background = value is null ? System.Windows.Media.Brushes.Transparent : ReportUi.Brush(value), Margin = new Thickness(0, 0, 4, 0) };
        var pick = Ui.Btn(value ?? "—", () => { var c = Manager.ColorPicker.Pick(value); if (c is not null) commit(c); });
        var clear = Ui.Btn("✕", () => commit(null), tooltip: "بدون لون");
        return Ui.Row(swatch, pick, clear);
    }

    private FrameworkElement TokenMenu(Action<string> insert)
    {
        var c = new ComboBox { MinWidth = 160 };
        c.Items.Add(new ComboBoxItem { Content = "＋ إدراج حقل ديناميكي…", IsEnabled = false });
        foreach (var (token, label) in Tokens.Catalogue) c.Items.Add(new ComboBoxItem { Content = $"{label}  {token}", Tag = token });
        foreach (var f in Fields()) c.Items.Add(new ComboBoxItem { Content = $"حقل: {f.DisplayName}", Tag = "{field:" + f.Name + "}" });
        c.SelectedIndex = 0;
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is ComboBoxItem { Tag: string t }) { insert(t); c.SelectedIndex = 0; } };
        return c;
    }

    private void PickImage(Action<string> set)
    {
        var path = Ui.OpenFile("الصور|*.png;*.jpg;*.jpeg;*.gif;*.bmp", "اختيار صورة");
        if (path is null) return;
        Ui.Run(() => set(_rs.Library.AddResource(_rs.User, path)), "إضافة صورة");
    }

    private void EditCondition(TableDef t, ConditionNode? current, Action<ConditionNode?> set)
    {
        var r = Runtime.FilterDialog.Edit(_rs.S, t, current, "شرط مرئي (بدون أكواد)");
        if (r.Accepted) set(r.Filter);
    }

    private void RulesDialog(TableDef t, List<ConditionalRule> rules, Action<List<ConditionalRule>> save)
    {
        var list = rules.Select(r => new ConditionalRule { Name = r.Name, When = r.When, Color = r.Color, Background = r.Background, Bold = r.Bold, Hide = r.Hide }).ToList();
        var dlg = new FormDialog("قواعد التنسيق الشرطي", 520);
        var box = new ListBox { MinHeight = 140 };
        void Fill() { box.Items.Clear(); foreach (var r in list) box.Items.Add(new ListBoxItem { Content = $"{(string.IsNullOrWhiteSpace(r.Name) ? "قاعدة" : r.Name)} → {(r.Hide ? "إخفاء" : $"{r.Color ?? ""} {r.Background ?? ""} {(r.Bold == true ? "عريض" : "")}")}", Tag = r }); }
        Fill();
        dlg.Add("القواعد (تُطبَّق بالترتيب)", box);
        dlg.AddElement(Ui.Row(
            Ui.Btn("＋ قاعدة", () =>
            {
                var f = Runtime.FilterDialog.Edit(_rs.S, t, null, "شرط القاعدة");
                if (!f.Accepted || f.Filter is null) return;
                var name = Ui.Prompt("اسم القاعدة", "الاسم:", "قاعدة " + (list.Count + 1)) ?? "";
                var color = Manager.ColorPicker.Pick("#C00000", "لون النص عند تحقق الشرط");
                list.Add(new ConditionalRule { Name = name, When = f.Filter, Color = color, Bold = true });
                Fill();
            }),
            Ui.Btn("خلفية…", () => { if (box.SelectedItem is ListBoxItem { Tag: ConditionalRule r }) { r.Background = Manager.ColorPicker.Pick(r.Background, "لون الخلفية"); Fill(); } }),
            Ui.Btn("إخفاء/إظهار", () => { if (box.SelectedItem is ListBoxItem { Tag: ConditionalRule r }) { r.Hide = !r.Hide; Fill(); } }),
            Ui.Btn("🗑", () => { if (box.SelectedItem is ListBoxItem { Tag: ConditionalRule r }) { list.Remove(r); Fill(); } })));
        dlg.AddElement(Ui.Muted(Ui.Text("الشروط تُبنى بالمنشئ المرئي وتُتحقق قبل الحفظ؛ لا يُنفَّذ أي كود.", 11, wrap: true)));
        if (dlg.ShowDialog() == true) save(list);
    }

    private void TablePanel(LayoutElement e)
    {
        var ts = e.Table ??= new TableSpec();
        Add(Ui.Muted(Ui.Text("الجدول يتدفق عبر الصفحات تلقائياً مع تكرار العناوين.", 11, wrap: true)));
        Add(ReportUi.Field("المصدر", ReportUi.EnumCombo(ts.Source, s => s == TableSource.Rows ? "السجلات" : "ملخص المجموعات", v => EditEl(e, "مصدر الجدول", x => x.Table!.Source = v))));
        var cols = new ListBox { MinHeight = 120, MaxHeight = 220 };
        foreach (var c in ts.Columns) cols.Items.Add(new ListBoxItem { Content = $"{(c.Visible ? "" : "⊘ ")}{c.Header ?? c.Path}  [{c.Path}]  ×{c.Width:0.#}{(c.Aggregate != AggregateKind.None ? "  Σ" : "")}", Tag = c });
        Add(cols);
        TableColumnSpec? Sel() => (cols.SelectedItem as ListBoxItem)?.Tag as TableColumnSpec;
        int Idx() => cols.SelectedIndex;
        Add(new WrapPanel
        {
            Children =
            {
                Ui.Btn("＋ عمود", () =>
                {
                    var f = Ui.Choose("إضافة عمود", "الحقل:", Fields(), x => x.DisplayName);
                    if (f is null) return;
                    EditEl(e, "إضافة عمود", x => x.Table!.Columns.Add(new TableColumnSpec { Path = f.Name, Header = f.DisplayName, Align = ReportTemplates.IsNumericPath(Table!, f.Name) ? HAlign.End : HAlign.Start }));
                }),
                Ui.Btn("▲", () => { var i = Idx(); if (i > 0) EditEl(e, "ترتيب الأعمدة", x => (x.Table!.Columns[i - 1], x.Table.Columns[i]) = (x.Table.Columns[i], x.Table.Columns[i - 1])); }),
                Ui.Btn("▼", () => { var i = Idx(); if (i >= 0 && i < ts.Columns.Count - 1) EditEl(e, "ترتيب الأعمدة", x => (x.Table!.Columns[i + 1], x.Table.Columns[i]) = (x.Table.Columns[i], x.Table.Columns[i + 1])); }),
                Ui.Btn("خصائص…", () => { var i = Idx(); if (Sel() is { } c) ColumnDialog(e, i, c); }),
                Ui.Btn("🗑", () => { var i = Idx(); if (i >= 0) EditEl(e, "حذف عمود", x => x.Table!.Columns.RemoveAt(i)); }),
            }
        });
        cols.MouseDoubleClick += (_, _) => { var i = Idx(); if (Sel() is { } c) ColumnDialog(e, i, c); };
        Add(ReportUi.Section("مظهر الجدول"));
        Add(ReportUi.Field("ارتفاع الصف", ReportUi.Num(ts.RowHeightMm, v => EditEl(e, "ارتفاع الصف", x => x.Table!.RowHeightMm = v), 3, 100)));
        Add(ReportUi.Field("ارتفاع العنوان", ReportUi.Num(ts.HeaderHeightMm, v => EditEl(e, "ارتفاع العنوان", x => x.Table!.HeaderHeightMm = v), 3, 100)));
        Add(ReportUi.Field("حجم الخط", ReportUi.Num(ts.FontSize ?? L.Theme.FontSize, v => EditEl(e, "خط الجدول", x => x.Table!.FontSize = v), 4, 40)));
        Add(ReportUi.Field("خلفية العنوان", ColorBox(ts.HeaderBackground, v => EditEl(e, "خلفية العنوان", x => x.Table!.HeaderBackground = v))));
        Add(ReportUi.Field("لون العنوان", ColorBox(ts.HeaderColor, v => EditEl(e, "لون العنوان", x => x.Table!.HeaderColor = v))));
        Add(new WrapPanel
        {
            Children =
            {
                ReportUi.Check("إظهار العنوان", ts.ShowHeader, v => EditEl(e, "العنوان", x => x.Table!.ShowHeader = v)),
                ReportUi.Check("تكرار العنوان في كل صفحة", ts.RepeatHeader, v => EditEl(e, "تكرار العنوان", x => x.Table!.RepeatHeader = v)),
                ReportUi.Check("صفوف متناوبة", ts.AlternateRows, v => EditEl(e, "صفوف متناوبة", x => x.Table!.AlternateRows = v)),
                ReportUi.Check("حدود", ts.Borders, v => EditEl(e, "حدود", x => x.Table!.Borders = v)),
                ReportUi.Check("السماح بتقسيم الصف", ts.AllowRowSplit, v => EditEl(e, "تقسيم الصف", x => x.Table!.AllowRowSplit = v)),
                ReportUi.Check("الإجمالي العام", ts.ShowGrandTotals, v => EditEl(e, "الإجمالي", x => x.Table!.ShowGrandTotals = v)),
                ReportUi.Check("عدد السجلات", ts.ShowCount, v => EditEl(e, "العدد", x => x.Table!.ShowCount = v)),
            }
        });
        if (Table is { } t) Add(Ui.Btn("تنسيق الصفوف الشرطي (" + ts.RowRules.Count + ")…", () => RulesDialog(t, ts.RowRules, rules => EditEl(e, "تنسيق الصفوف", x => x.Table!.RowRules = rules))));
    }

    private void ColumnDialog(LayoutElement e, int index, TableColumnSpec c)
    {
        var copy = new TableColumnSpec { Path = c.Path, Header = c.Header, Width = c.Width, Visible = c.Visible, Align = c.Align, Format = c.Format, Aggregate = c.Aggregate, Wrap = c.Wrap, MergeRepeated = c.MergeRepeated };
        var dlg = new FormDialog("خصائص العمود", 440);
        dlg.Add("العنوان", ReportUi.Str(copy.Header, v => copy.Header = v));
        dlg.Add("المسار / الحقل", ReportUi.Str(copy.Path, v => copy.Path = v.Trim()));
        dlg.Add("العرض النسبي", ReportUi.Num(copy.Width, v => copy.Width = v, 0.1, 20));
        dlg.Add("المحاذاة", ReportUi.EnumCombo(copy.Align, a => a switch { HAlign.Start => "البداية", HAlign.Center => "الوسط", HAlign.End => "النهاية", _ => "ضبط" }, v => copy.Align = v));
        dlg.Add("التنسيق", ReportUi.Str(copy.Format, v => copy.Format = string.IsNullOrWhiteSpace(v) ? null : v.Trim()));
        dlg.Add("التجميع", ReportUi.EnumCombo(copy.Aggregate, SafeAgg, v => copy.Aggregate = v));
        dlg.AddElement(ReportUi.Check("ظاهر", copy.Visible, v => copy.Visible = v));
        dlg.AddElement(ReportUi.Check("التفاف النص", copy.Wrap, v => copy.Wrap = v));
        dlg.AddElement(ReportUi.Check("دمج القيم المتكررة المتتالية", copy.MergeRepeated, v => copy.MergeRepeated = v));
        dlg.Validate = () => SafeFormat.IsValid(copy.Format) ? null : "التنسيق غير مسموح. استخدم تنسيقات التاريخ أو الأرقام الآمنة فقط.";
        if (dlg.ShowDialog() == true) EditEl(e, "خصائص العمود", x => { if (index >= 0 && index < x.Table!.Columns.Count) x.Table.Columns[index] = copy; });
    }

    private static string SafeAgg(AggregateKind a) => a switch
    {
        AggregateKind.None => "بدون", AggregateKind.Sum => "مجموع", AggregateKind.Average => "متوسط", AggregateKind.Min => "أدنى", AggregateKind.Max => "أعلى",
        AggregateKind.Count => "عدد", AggregateKind.CountDistinct => "عدد مميز", _ => a.ToString()
    };

    private void ChartPanel(LayoutElement e)
    {
        var c = e.Chart ??= new ChartSpec();
        Add(ReportUi.Field("النوع", ReportUi.EnumCombo(c.Kind, k => k switch
        {
            ChartKind.Bar => "أعمدة", ChartKind.Line => "خطي", ChartKind.Pie => "دائري", ChartKind.Area => "مساحي", ChartKind.Comparison => "مقارنة", ChartKind.Kpi => "مؤشر KPI", _ => "بطاقات إحصائية"
        }, v => EditEl(e, "نوع المخطط", x => x.Chart!.Kind = v))));
        Add(ReportUi.Field("الفئة", FieldCombo(c.Category, v => EditEl(e, "فئة المخطط", x => x.Chart!.Category = v))));
        Add(ReportUi.Field("القيمة", FieldCombo(c.Value, v => EditEl(e, "قيمة المخطط", x => x.Chart!.Value = v), filter: f => FieldTypeInfo.IsNumeric(f.Type))));
        Add(ReportUi.Field("التجميع", ReportUi.EnumCombo(c.Aggregate, SafeAgg, v => EditEl(e, "تجميع المخطط", x => x.Chart!.Aggregate = v))));
        Add(ReportUi.Field("قيمة ثانية", FieldCombo(c.Value2, v => EditEl(e, "قيمة المقارنة", x => x.Chart!.Value2 = v), filter: f => FieldTypeInfo.IsNumeric(f.Type))));
        Add(ReportUi.Field("أقصى فئات", ReportUi.Num(c.MaxCategories, v => EditEl(e, "عدد الفئات", x => x.Chart!.MaxCategories = (int)v), 1, 50)));
        Add(ReportUi.Field("التسمية", ReportUi.Str(c.Caption, v => EditEl(e, "تسمية المخطط", x => x.Chart!.Caption = string.IsNullOrWhiteSpace(v) ? null : v))));
        Add(Ui.Row(ReportUi.Check("إظهار القيم", c.ShowValues, v => EditEl(e, "القيم", x => x.Chart!.ShowValues = v)), ReportUi.Check("وسيلة الإيضاح", c.ShowLegend, v => EditEl(e, "الإيضاح", x => x.Chart!.ShowLegend = v))));
        Add(ReportUi.Field("ألوان", ReportUi.Str(string.Join(",", c.Palette), v => EditEl(e, "ألوان المخطط", x => x.Chart!.Palette = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(ColorUtil.IsValid).ToList()))));
        Add(Ui.Muted(Ui.Text("المخطط يُحسب من البيانات الحقيقية المسموحة للمستخدم فقط عند التشغيل.", 11, wrap: true)));
        StylePanel([e]);
    }

    private void SignaturePanel(LayoutElement e)
    {
        var s = e.Signature ??= new SignatureSpec();
        Add(ReportUi.Field("الدور", ReportUi.EnumCombo(s.Role, r => r switch { SignatureRole.Preparer => "المُعِد", SignatureRole.Reviewer => "المراجِع", SignatureRole.Approver => "المعتمِد", _ => "مخصص" }, v => EditEl(e, "دور التوقيع", x => x.Signature!.Role = v))));
        Add(ReportUi.Field("التسمية", ReportUi.Str(s.Label, v => EditEl(e, "تسمية التوقيع", x => x.Signature!.Label = v))));
        Add(ReportUi.Field("الاسم", ReportUi.Str(s.PersonName, v => EditEl(e, "اسم الموقّع", x => x.Signature!.PersonName = string.IsNullOrWhiteSpace(v) ? null : v))));
        Add(ReportUi.Field("المسمى الوظيفي", ReportUi.Str(s.JobTitle, v => EditEl(e, "المسمى", x => x.Signature!.JobTitle = string.IsNullOrWhiteSpace(v) ? null : v))));
        Add(ReportUi.Field("التاريخ", ReportUi.Str(s.Date, v => EditEl(e, "تاريخ التوقيع", x => x.Signature!.Date = string.IsNullOrWhiteSpace(v) ? null : v))));
        Add(ReportUi.Check("خط التوقيع", s.ShowLine, v => EditEl(e, "خط التوقيع", x => x.Signature!.ShowLine = v)));
        Add(Ui.Row(Ui.Btn("صورة توقيع…", () => PickImage(r => EditEl(e, "صورة التوقيع", x => x.Signature!.ImageResource = r))), Ui.Btn("إزالة الصورة", () => EditEl(e, "صورة التوقيع", x => x.Signature!.ImageResource = null))));
        Add(Ui.Muted(Ui.Text("صورة التوقيع للعرض فقط وليست توقيعاً إلكترونياً موثقاً.", 11, wrap: true)));
    }

    // ------------------------------------------------------------------ multi-selection
    private void MultiPanel(List<LayoutElement> els)
    {
        var ids = els.Select(e => e.Id).ToList();
        Add(Ui.Text($"{els.Count} عناصر محددة", 15, bold: true));
        Add(ReportUi.Section("محاذاة وتوزيع"));
        Add(new WrapPanel
        {
            Children =
            {
                Ui.Btn("⇤ يسار", () => _ds.Align(ids, AlignKind.Left)), Ui.Btn("⇥ يمين", () => _ds.Align(ids, AlignKind.Right)), Ui.Btn("⤒ أعلى", () => _ds.Align(ids, AlignKind.Top)),
                Ui.Btn("⤓ أسفل", () => _ds.Align(ids, AlignKind.Bottom)), Ui.Btn("↔ وسط أفقي", () => _ds.Align(ids, AlignKind.CenterH)), Ui.Btn("↕ وسط رأسي", () => _ds.Align(ids, AlignKind.CenterV)),
                Ui.Btn("توزيع أفقي", () => _ds.Distribute(ids, true)), Ui.Btn("توزيع رأسي", () => _ds.Distribute(ids, false)),
                Ui.Btn("نفس العرض", () => _ds.SameSize(ids, true, false)), Ui.Btn("نفس الارتفاع", () => _ds.SameSize(ids, false, true)),
                Ui.Btn("تجميع", () => _ds.Group(ids)), Ui.Btn("فك التجميع", () => _ds.Ungroup(ids)),
            }
        });
        StylePanel(els);
    }

    // ------------------------------------------------------------------ band
    private void BandPanel(LayoutBand b)
    {
        Add(Ui.Text("شريط: " + b, 15, bold: true));
        Add(ReportUi.Field("الاسم", ReportUi.Str(b.Name, v => _ds.UpdateBand(b.Id, "اسم الشريط", x => x.Name = v))));
        Add(ReportUi.Field("النوع", ReportUi.EnumCombo(b.Kind, ReportUi.Label, v => _ds.UpdateBand(b.Id, "نوع الشريط", x => x.Kind = v))));
        if (b.Kind is BandKind.GroupHeader or BandKind.GroupFooter)
            Add(ReportUi.Field("مستوى التجميع", ReportUi.Num(b.GroupLevel + 1, v => _ds.UpdateBand(b.Id, "مستوى التجميع", x => x.GroupLevel = Math.Max(0, (int)v - 1)), 1, 5)));
        Add(ReportUi.Field("الارتفاع (مم)", ReportUi.Num(b.HeightMm, v => _ds.ResizeBand(b.Id, v), 0, 2000)));
        Add(ReportUi.Field("الصفحات", ReportUi.EnumCombo(b.Pages, ReportUi.Label, v => _ds.UpdateBand(b.Id, "صفحات الشريط", x => x.Pages = v))));
        Add(ReportUi.Field("الخلفية", ColorBox(b.Background, v => _ds.UpdateBand(b.Id, "خلفية الشريط", x => x.Background = v))));
        Add(new WrapPanel
        {
            Children =
            {
                ReportUi.Check("ظاهر", b.Visible, v => _ds.UpdateBand(b.Id, "إظهار الشريط", x => x.Visible = v)),
                ReportUi.Check("يتمدد", b.CanGrow, v => _ds.UpdateBand(b.Id, "تمدد الشريط", x => x.CanGrow = v)),
                ReportUi.Check("إبقاء متماسكاً", b.KeepTogether, v => _ds.UpdateBand(b.Id, "تماسك الشريط", x => x.KeepTogether = v)),
                ReportUi.Check("يبدأ في صفحة جديدة", b.StartOnNewPage, v => _ds.UpdateBand(b.Id, "صفحة جديدة", x => x.StartOnNewPage = v)),
                ReportUi.Check("يتكرر في كل صفحة", b.RepeatOnEveryPage, v => _ds.UpdateBand(b.Id, "تكرار الشريط", x => x.RepeatOnEveryPage = v)),
            }
        });
        if (Table is { } t) Add(Ui.Btn(b.VisibleWhen is null ? "شرط الظهور…" : "✔ شرط الظهور…", () => EditCondition(t, b.VisibleWhen, c => _ds.UpdateBand(b.Id, "شرط الشريط", x => x.VisibleWhen = c))));
        Add(Ui.Row(Ui.Btn("▲ للأعلى", () => _ds.MoveBand(b.Id, -1)), Ui.Btn("▼ للأسفل", () => _ds.MoveBand(b.Id, 1)),
            Ui.Btn("🗑 حذف الشريط", () => { if (Ui.Confirm($"حذف الشريط «{(string.IsNullOrWhiteSpace(b.Name) ? ReportUi.Label(b.Kind) : b.Name)}» وكل عناصره؟", danger: true)) { _ds.RemoveBand(b.Id); _surface.SelectBand(null); } })));
    }

    // ------------------------------------------------------------------ report
    private void ReportPanel()
    {
        Add(Ui.Text("إعدادات التقرير", 15, bold: true));
        Add(ReportUi.Field("العنوان", ReportUi.Str(L.Title, v => Edit("العنوان", l => l.Title = v))));
        Add(ReportUi.Field("العنوان الفرعي", ReportUi.Str(L.Subtitle, v => Edit("العنوان الفرعي", l => l.Subtitle = string.IsNullOrWhiteSpace(v) ? null : v))));

        var pg = L.Page;
        Add(ReportUi.Section("الصفحة"));
        Add(ReportUi.Field("الورق", ReportUi.EnumCombo(pg.Paper, p => p == PaperKind.Custom ? "مخصص" : p.ToString(), v => Edit("الورق", l => { l.Page.Paper = v; ReportTemplatesFit(l); }))));
        if (pg.Paper == PaperKind.Custom)
            Add(ReportUi.Field("العرض×الارتفاع", Ui.Row(ReportUi.Num(pg.WidthMm, v => Edit("عرض الورق", l => l.Page.WidthMm = v), 50, 2000), ReportUi.Num(pg.HeightMm, v => Edit("ارتفاع الورق", l => l.Page.HeightMm = v), 50, 5000))));
        Add(ReportUi.Field("الاتجاه", ReportUi.EnumCombo(pg.Orientation, o => o == PageOrientation.Portrait ? "عمودي" : "أفقي", v => Edit("الاتجاه", l => { l.Page.Orientation = v; ReportTemplatesFit(l); }))));
        Add(ReportUi.Field("هوامش ↑ ↓", Ui.Row(ReportUi.Num(pg.Margins.Top, v => Edit("الهامش العلوي", l => l.Page.Margins.Top = v), 0, 200), ReportUi.Num(pg.Margins.Bottom, v => Edit("الهامش السفلي", l => l.Page.Margins.Bottom = v), 0, 200))));
        Add(ReportUi.Field("هوامش → ←", Ui.Row(ReportUi.Num(pg.Margins.Right, v => Edit("الهامش الأيمن", l => l.Page.Margins.Right = v), 0, 200), ReportUi.Num(pg.Margins.Left, v => Edit("الهامش الأيسر", l => l.Page.Margins.Left = v), 0, 200))));
        Add(ReportUi.Field("المنطقة الآمنة", ReportUi.Num(pg.SafeAreaMm, v => Edit("المنطقة الآمنة", l => l.Page.SafeAreaMm = v), 0, 30)));
        Add(ReportUi.Check("هوامش متعاكسة (للطباعة على الوجهين)", pg.Mirror, v => Edit("هوامش متعاكسة", l => l.Page.Mirror = v)));
        Add(ReportUi.Field("الصفحة الأولى", ReportUi.Combo(new PageOrientation?[] { null, PageOrientation.Portrait, PageOrientation.Landscape }, pg.First?.Orientation, o => o is null ? "مثل باقي الصفحات" : o == PageOrientation.Portrait ? "عمودية" : "أفقية",
            v => Edit("اتجاه الصفحة الأولى", l => l.Page.First = v is null && l.Page.First?.Margins is null ? null : new PageVariant { Orientation = v, Margins = l.Page.First?.Margins }))));
        Add(ReportUi.Field("الصفحة الأخيرة", ReportUi.Combo(new PageOrientation?[] { null, PageOrientation.Portrait, PageOrientation.Landscape }, pg.Last?.Orientation, o => o is null ? "مثل باقي الصفحات" : o == PageOrientation.Portrait ? "عمودية" : "أفقية",
            v => Edit("اتجاه الصفحة الأخيرة", l => l.Page.Last = v is null && l.Page.Last?.Margins is null ? null : new PageVariant { Orientation = v, Margins = l.Page.Last?.Margins }))));

        Add(ReportUi.Section("ترقيم الصفحات"));
        Add(ReportUi.Field("الصيغة", ReportUi.Combo(["صفحة {page} من {pages}", "Page {page} of {pages}", "{page} / {pages}", "- {page} -", L.Pagination.Format], L.Pagination.Format, s => s, v => Edit("صيغة الترقيم", l => l.Pagination.Format = v))));
        Add(ReportUi.Field("صيغة مخصصة", ReportUi.Str(L.Pagination.Format, v => Edit("صيغة الترقيم", l => l.Pagination.Format = string.IsNullOrWhiteSpace(v) ? "صفحة {page} من {pages}" : v))));
        Add(ReportUi.Field("يبدأ من", ReportUi.Num(L.Pagination.StartNumber, v => Edit("بداية الترقيم", l => l.Pagination.StartNumber = (int)v), 0, 100000)));
        Add(ReportUi.Check("إخفاء الرقم في الصفحة الأولى", L.Pagination.HideOnFirstPage, v => Edit("إخفاء الترقيم", l => l.Pagination.HideOnFirstPage = v)));

        var f = L.Formats;
        Add(ReportUi.Section("اللغة والتنسيقات"));
        Add(ReportUi.Field("اللغة", ReportUi.Combo(["ar", "en"], f.Language, x => x == "ar" ? "العربية" : "English", v => Edit("اللغة", l => l.Formats.Language = v))));
        Add(ReportUi.Field("الاتجاه", ReportUi.EnumCombo(f.Direction, d => d switch { TextDirection.RightToLeft => "من اليمين لليسار", TextDirection.LeftToRight => "من اليسار لليمين", _ => "تلقائي" }, v => Edit("اتجاه التقرير", l => l.Formats.Direction = v))));
        Add(ReportUi.Field("تنسيق التاريخ", ReportUi.Combo(["yyyy/MM/dd", "dd/MM/yyyy", "yyyy-MM-dd", "d MMMM yyyy", f.DateFormat], f.DateFormat, s => s, v => Edit("تنسيق التاريخ", l => l.Formats.DateFormat = v))));
        Add(Ui.Row(ReportUi.Check("24 ساعة", f.Use24Hour, v => Edit("نظام الساعة", l => l.Formats.Use24Hour = v)), ReportUi.Check("إظهار الثواني", f.ShowSeconds, v => Edit("الثواني", l => l.Formats.ShowSeconds = v))));
        Add(ReportUi.Field("الأرقام", ReportUi.Combo(["en", "ar"], f.NumberCulture, x => x == "en" ? "0123456789" : "٠١٢٣٤٥٦٧٨٩", v => Edit("الأرقام", l => l.Formats.NumberCulture = v))));
        Add(ReportUi.Field("رمز العملة", ReportUi.Str(f.CurrencySymbol, v => Edit("العملة", l => l.Formats.CurrencySymbol = string.IsNullOrWhiteSpace(v) ? null : v.Trim()))));
        Add(ReportUi.Field("المنازل العشرية", ReportUi.Num(f.Decimals, v => Edit("المنازل العشرية", l => l.Formats.Decimals = (int)v), 0, 6)));

        var th = L.Theme;
        Add(ReportUi.Section("السمة"));
        Add(ReportUi.Field("الخط", ReportUi.Combo(Fonts, th.FontFamily, s => s, v => Edit("خط السمة", l => l.Theme.FontFamily = v))));
        Add(ReportUi.Field("حجم الخط", ReportUi.Num(th.FontSize, v => Edit("حجم خط السمة", l => l.Theme.FontSize = v), 5, 30)));
        Add(ReportUi.Field("اللون الأساسي", ColorBox(th.Primary, v => Edit("اللون الأساسي", l => l.Theme.Primary = v ?? "#1E1F22"))));
        Add(ReportUi.Field("لون التمييز", ColorBox(th.Accent, v => Edit("لون التمييز", l => l.Theme.Accent = v ?? "#B08A1E"))));
        Add(ReportUi.Field("عنوان الجدول", ColorBox(th.TableHeaderBackground, v => Edit("خلفية عنوان الجدول", l => l.Theme.TableHeaderBackground = v ?? "#1E1F22"))));
        Add(ReportUi.Field("نص العنوان", ColorBox(th.TableHeaderText, v => Edit("نص عنوان الجدول", l => l.Theme.TableHeaderText = v ?? "#FFFFFF"))));
        Add(ReportUi.Field("الصف المتناوب", ColorBox(th.AlternateRow, v => Edit("الصف المتناوب", l => l.Theme.AlternateRow = v ?? "#F7F3E6"))));
        Add(ReportUi.Field("خطوط الجدول", ColorBox(th.GridLine, v => Edit("خطوط الجدول", l => l.Theme.GridLine = v ?? "#D9D9D9"))));
        Add(ReportUi.Field("الشعار", Ui.Row(Ui.Btn("اختيار…", () => PickImage(r => Edit("شعار السمة", l => l.Theme.LogoResourceId = r))), Ui.Btn("شعار النظام", () => Edit("شعار السمة", l => l.Theme.LogoResourceId = null)))));

        DataPanel();
        WatermarkPanel();

        Add(ReportUi.Section("الاعتماد"));
        Add(ReportUi.Field("الحالة", ReportUi.Str(L.Approval.Status, v => Edit("حالة الاعتماد", l => l.Approval.Status = string.IsNullOrWhiteSpace(v) ? null : v))));
        Add(ReportUi.Field("المُعِد", ReportUi.Str(L.Approval.PreparedBy, v => Edit("المعد", l => l.Approval.PreparedBy = string.IsNullOrWhiteSpace(v) ? null : v))));
        Add(ReportUi.Field("المراجِع", ReportUi.Str(L.Approval.ReviewedBy, v => Edit("المراجع", l => l.Approval.ReviewedBy = string.IsNullOrWhiteSpace(v) ? null : v))));
        Add(ReportUi.Field("المعتمِد", ReportUi.Str(L.Approval.ApprovedBy, v => Edit("المعتمد", l => l.Approval.ApprovedBy = string.IsNullOrWhiteSpace(v) ? null : v))));
        Add(Ui.Muted(Ui.Text("الحالة نص يُطبع في التقرير ولا تمثل توقيعاً إلكترونياً. سير الموافقات الفعلي يتم من «المهام والموافقات».", 11, wrap: true)));
    }

    /// <summary>After paper/orientation changes, elements wider than the new body are flagged by the validator (not silently moved).</summary>
    private static void ReportTemplatesFit(ReportLayout l)
    {
        var body = ReportTemplates.BodyWidth(l);
        foreach (var e in l.AllElements.Where(e => e.Kind == ElementKind.Table && e.X == 0)) e.W = body;
        foreach (var e in l.AllElements.Where(e => e.Kind == ElementKind.Line && e.X == 0 && e.W > body)) e.W = body;
    }

    private void DataPanel()
    {
        Add(ReportUi.Section("البيانات"));
        var tables = _rs.S.Sys.Context.Design.Tables.Where(t => !t.IsJunction && _rs.User.Can(t.Id, TablePermission.View)).ToList();
        Add(ReportUi.Field("الجدول", ReportUi.Combo(new TableDef?[] { null }.Concat(tables), Table, t => t?.DisplayName ?? "— بدون بيانات —",
            v => Edit("جدول البيانات", l => { l.Data.TableId = v?.Id; _ds.Doc.TableId = v?.Id; if (v is not null) ReportTemplates.Rebind(l, v); }))));
        if (Table is not { } t) return;
        Add(Ui.Btn(L.Data.Filter is null ? "تصفية التصميم…" : "✔ تصفية التصميم…", () => EditCondition(t, L.Data.Filter, c => Edit("تصفية التصميم", l => l.Data.Filter = c))));
        Add(Ui.Muted(Ui.Text("في التصاميم الشخصية تُطبق التصفية كتصفية مستخدم: تتطلب صلاحية التصفية ولا تقبل حقولاً محجوبة.", 11, wrap: true)));
        Add(Ui.Text("التجميع", 12, bold: true));
        for (var i = 0; i < L.Data.Groups.Count; i++)
        {
            var gi = i; var g = L.Data.Groups[i];
            Add(Ui.Row(FieldCombo(g.Path, v => Edit("حقل التجميع", l => { if (v is null) l.Data.Groups.RemoveAt(gi); else l.Data.Groups[gi].Path = v; }), allowNone: true),
                ReportUi.Check("صفحة جديدة", g.StartOnNewPage, v => Edit("صفحة لكل مجموعة", l => l.Data.Groups[gi].StartOnNewPage = v)),
                ReportUi.Check("مجاميع فرعية", g.ShowSubtotals, v => Edit("مجاميع فرعية", l => l.Data.Groups[gi].ShowSubtotals = v)),
                ReportUi.Check("تنازلي", g.Descending, v => Edit("ترتيب المجموعة", l => l.Data.Groups[gi].Descending = v))));
        }
        if (L.Data.Groups.Count < 3) Add(Ui.Btn("＋ مستوى تجميع", () => { var f = Ui.Choose("تجميع", "الحقل:", Fields(), x => x.DisplayName); if (f is not null) Edit("إضافة تجميع", l => l.Data.Groups.Add(new GroupLevel { Path = f.Name })); }));
        Add(Ui.Text("الترتيب", 12, bold: true));
        for (var i = 0; i < L.Data.Sort.Count; i++)
        {
            var si = i; var s = L.Data.Sort[i];
            Add(Ui.Row(FieldCombo(s.Path, v => Edit("حقل الترتيب", l => { if (v is null) l.Data.Sort.RemoveAt(si); else l.Data.Sort[si].Path = v; })),
                ReportUi.Check("تنازلي", s.Descending, v => Edit("اتجاه الترتيب", l => l.Data.Sort[si].Descending = v))));
        }
        Add(Ui.Btn("＋ ترتيب", () => { var f = Ui.Choose("ترتيب", "الحقل:", Fields(), x => x.DisplayName); if (f is not null) Edit("إضافة ترتيب", l => l.Data.Sort.Add(new SortSpec { Path = f.Name })); }));
        Add(Ui.Text("معاملات التشغيل", 12, bold: true));
        foreach (var p in L.Data.Parameters.ToList())
            Add(Ui.Row(Ui.Text($"{p.Label} ({p.Kind}) ← {Table?.Field(p.Field ?? "")?.DisplayName ?? p.Field}", 12), Ui.Btn("🗑", () => Edit("حذف معامل", l => l.Data.Parameters.RemoveAll(x => x.Name == p.Name)))));
        Add(Ui.Btn("＋ معامل", AddParameter));
        Add(ReportUi.Field("أقصى سجلات", ReportUi.Num(L.Data.MaxRows, v => Edit("أقصى سجلات", l => l.Data.MaxRows = (int)v), 1, 1_000_000)));
        Add(ReportUi.Check("تضمين المؤرشف", L.Data.IncludeArchived, v => Edit("المؤرشف", l => l.Data.IncludeArchived = v)));
    }

    private void AddParameter()
    {
        var p = new ReportParameter { Name = "p" + (L.Data.Parameters.Count + 1) };
        var dlg = new FormDialog("معامل تشغيل", 440);
        dlg.Add("التسمية", ReportUi.Str("", v => p.Label = v));
        dlg.Add("النوع", ReportUi.EnumCombo(p.Kind, k => k switch { ParameterKind.Text => "نص", ParameterKind.Number => "رقم", ParameterKind.Date => "تاريخ", ParameterKind.DateRange => "فترة", ParameterKind.Choice => "اختيار", _ => "المستخدم الحالي" }, v => p.Kind = v));
        dlg.Add("الحقل", FieldCombo(null, v => p.Field = v, allowNone: false));
        dlg.Add("المقارنة", ReportUi.EnumCombo(p.Op, o => o.ToString(), v => p.Op = v));
        dlg.Add("خيارات (للاختيار، مفصولة بفواصل)", ReportUi.Str("", v => p.Choices = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()));
        dlg.AddElement(ReportUi.Check("إلزامي", false, v => p.Required = v));
        dlg.Validate = () => string.IsNullOrWhiteSpace(p.Label) ? "التسمية مطلوبة." : p.Kind != ParameterKind.CurrentUser && p.Field is null && Fields().Count > 0 ? "اختر الحقل." : null;
        if (dlg.ShowDialog() == true) { p.Field ??= Fields().FirstOrDefault()?.Name; Edit("إضافة معامل", l => l.Data.Parameters.Add(p)); }
    }

    private void WatermarkPanel()
    {
        Add(ReportUi.Section("العلامة المائية"));
        for (var i = 0; i < L.Watermarks.Count; i++)
        {
            var wi = i; var w = L.Watermarks[i];
            Add(ReportUi.Field("النص", ReportUi.Str(w.Text, v => Edit("نص العلامة", l => l.Watermarks[wi].Text = string.IsNullOrWhiteSpace(v) ? null : v))));
            if (!string.IsNullOrWhiteSpace(w.Text) && LayoutValidator.ImpliesApproval(w.Text!))
                Add(Ui.Text("⚠ هذا النص يوحي بالاعتماد. العلامة المائية لا تثبت اعتماداً.", 11, wrap: true).WithResource(TextBlock.ForegroundProperty, "Hh.Danger"));
            Add(Ui.Row(Ui.Btn("صورة…", () => PickImage(r => Edit("صورة العلامة", l => l.Watermarks[wi].ImageResource = r))), Ui.Btn("بدون صورة", () => Edit("صورة العلامة", l => l.Watermarks[wi].ImageResource = null))));
            Add(ReportUi.Field("اللون", ColorBox(w.Color, v => Edit("لون العلامة", l => l.Watermarks[wi].Color = v ?? "#B0B0B0"))));
            Add(ReportUi.Field("الشفافية / التدوير", Ui.Row(ReportUi.Num(w.Opacity, v => Edit("شفافية العلامة", l => l.Watermarks[wi].Opacity = v), 0, 1), ReportUi.Num(w.Rotation, v => Edit("تدوير العلامة", l => l.Watermarks[wi].Rotation = v), -180, 180))));
            Add(ReportUi.Field("الحجم", Ui.Row(ReportUi.Num(w.FontSize, v => Edit("حجم العلامة", l => l.Watermarks[wi].FontSize = v), 6, 300), ReportUi.Num(w.WidthMm, v => Edit("عرض العلامة", l => l.Watermarks[wi].WidthMm = v), 5, 1000), ReportUi.Num(w.HeightMm, v => Edit("ارتفاع العلامة", l => l.Watermarks[wi].HeightMm = v), 5, 1000))));
            Add(ReportUi.Field("الموضع (0–1)", Ui.Row(ReportUi.Num(w.CenterX, v => Edit("موضع العلامة", l => l.Watermarks[wi].CenterX = v), 0, 1), ReportUi.Num(w.CenterY, v => Edit("موضع العلامة", l => l.Watermarks[wi].CenterY = v), 0, 1))));
            Add(ReportUi.Field("الصفحات", ReportUi.EnumCombo(w.Pages, ReportUi.Label, v => Edit("صفحات العلامة", l => l.Watermarks[wi].Pages = v))));
            Add(Ui.Row(ReportUi.Check("أمام المحتوى", w.InFront, v => Edit("موضع العلامة", l => l.Watermarks[wi].InFront = v)), Ui.Btn("🗑 حذف", () => Edit("حذف العلامة", l => l.Watermarks.RemoveAt(wi)))));
        }
        Add(Ui.Btn("＋ علامة مائية", () => Edit("إضافة علامة مائية", l => l.Watermarks.Add(new WatermarkDef { Text = "مسودة" }))));
    }
}
