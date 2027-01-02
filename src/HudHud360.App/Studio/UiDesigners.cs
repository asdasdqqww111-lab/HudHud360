using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using HudHud360.App.Runtime;
using HudHud360.Engines.System;

namespace HudHud360.App.Studio;

// ============================================================================ Forms
/// <summary>Form designer: sections, columns, field placement/order, labels, read-only/hidden/required overrides,
/// defaults, conditional visibility, multi-step wizard, child-record panels and after-save actions.</summary>
public sealed class FormsDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _forms;
    private readonly StackPanel _formProps = new();
    private readonly TreeView _layout = new() { MinHeight = 260 };
    private readonly StackPanel _inspector = new();
    private string? _formId; private object? _selected; // FormSection or FormFieldDef
    public string Title => "النماذج"; public string Icon => "forms";
    public FrameworkElement View { get; }

    public FormsDesigner(StudioWindow w)
    {
        _w = w;
        var (panel, list) = Kit.ListWithTools("النماذج", ("＋ نموذج", AddForm, "توليد نموذج لجدول"), ("⧉", Duplicate, "تكرار"), ("🗑", Delete, "حذف"));
        _forms = list;
        _forms.SelectionChanged += (_, _) => { if (_forms.SelectedItem is ListBoxItem { Tag: string id }) { _formId = id; _selected = null; Build(); } };
        _layout.SelectedItemChanged += (_, _) => { if (_layout.SelectedItem is TreeViewItem ti) { _selected = ti.Tag; BuildInspector(); } };
        var tools = new WrapPanel();
        foreach (var (t, a, tip) in new (string, Action, string)[] {
            ("＋ قسم", AddSection, "إضافة قسم"), ("＋ حقول", AddFields, "إضافة حقول من الجدول إلى القسم المحدد"), ("▲", () => Move(-1), "لأعلى"), ("▼", () => Move(1), "لأسفل"),
            ("⇄ نقل لقسم", MoveToSection, "نقل الحقل إلى قسم آخر"), ("🗑", RemoveSelected, "إزالة من النموذج (لا يحذف الحقل من الجدول)"),
            ("👁 معاينة", Preview, "معاينة تشغيلية حقيقية داخل المصمم (دون حفظ بيانات)"), ("🔍 فحص", AnalyzeDialog, "فحص سلامة التصميم"), ("🚀 نشر إصدار", Publish, "حفظ نسخة مجمّدة مرقّمة من التصميم الحالي"), ("🕘 الإصدارات", VersionsDialog, "عرض إصدارات النموذج واستعادتها ومقارنتها") })
        { var b = Ui.Btn(t, a, tooltip: tip); b.Margin = new Thickness(0, 0, 4, 4); tools.Children.Add(b); }
        var center = new DockPanel();
        var head = new StackPanel { Children = { _formProps, Ui.Text("الأقسام والحقول", 15, bold: true), tools } };
        DockPanel.SetDock(head, Dock.Top);
        center.Children.Add(head); center.Children.Add(_layout);
        View = Kit.ThreePane("forms", "النماذج", "خصائص العنصر", Kit.Panel(panel), Kit.Panel(Kit.Scroll(center)), Kit.Panel(Kit.Scroll(_inspector)), 240, 340);
    }

    private FormDef? Form => _w.Design.Form(_formId);
    private TableDef? Table => _w.Design.Table(Form?.TableId);

    public void Reload()
    {
        _forms.Items.Clear();
        foreach (var f in _w.Design.Forms) _forms.Items.Add(Kit.Item($"🧾 {f}  ({_w.Design.Table(f.TableId)?.DisplayName ?? "⚠ جدول محذوف"})", f.Id));
        if (Form is null) _formId = _w.Design.Forms.FirstOrDefault()?.Id;
        Kit.Select(_forms, o => (string?)o == _formId);
        if (_forms.Items.Count == 0) Build();
    }

    public void Open(string formId) { _formId = formId; Reload(); }

    private void AddForm()
    {
        var t = Ui.Choose("نموذج جديد", "الجدول:", _w.Design.Tables.Where(x => !x.IsJunction).ToList(), x => x.DisplayName);
        if (t is null) return;
        FormDef? f = null;
        _w.Change("نموذج جديد", () => f = DesignOps.GenerateForm(_w.Design, t));
        Open(f!.Id);
    }

    private void Duplicate()
    {
        if (Form is not { } f) return;
        FormDef? c = null;
        _w.Change("تكرار نموذج", () =>
        {
            c = Json.DeepClone(f); c.Id = Domain.Ids.New(); c.Title = f.Title + " (نسخة)";
            c.Name = Identifiers.Suggest(f.Name + "Copy", _w.Design.Forms.Select(x => x.Name), "Form");
            foreach (var s in c.Sections) s.Id = Domain.Ids.New();
            _w.Design.Forms.Add(c);
        });
        Open(c!.Id);
    }

    private void Delete()
    {
        if (Form is not { } f) return;
        var used = _w.Design.Screens.SelectMany(s => s.AllComponents().Select(c => (s, c))).Where(x => x.c.Prop(PropKeys.FormId) == f.Id).Select(x => $"{x.s} › {x.c.Name}").ToList();
        if (!Ui.Confirm($"حذف النموذج «{f}»؟" + (used.Count > 0 ? "\nمستخدم في: " + string.Join("، ", used) + "\n(سيُستخدم النموذج الافتراضي بدلاً منه)" : ""), "حذف نموذج", danger: true, yes: "حذف")) return;
        _w.Change("حذف نموذج", () =>
        {
            _w.Design.Forms.Remove(f);
            foreach (var s in _w.Design.Screens) foreach (var c in s.AllComponents()) if (c.Prop(PropKeys.FormId) == f.Id) c.Props.Remove(PropKeys.FormId);
            void Strip(List<NavItem> items) { items.RemoveAll(n => n.TargetType == NavTargetType.Form && n.TargetId == f.Id); foreach (var n in items) Strip(n.Children); }
            Strip(_w.Design.Navigation);
        });
        _formId = null; Reload();
    }

    private void Build()
    {
        _formProps.Children.Clear(); _layout.Items.Clear();
        if (Form is not { } f || Table is not { } t) { _formProps.Children.Add(Ui.Text(_w.Design.Forms.Count == 0 ? "لا توجد نماذج. اضغط «＋ نموذج»." : "النموذج مرتبط بجدول محذوف.", 13, muted: true, wrap: true)); BuildInspector(); return; }
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition());
        void Put(FrameworkElement e, int col) { Grid.SetColumn(e, col); e.Margin = new Thickness(0, 0, 8, 0); g.Children.Add(e); }
        Put(Kit.Row("العنوان", Kit.Text(_w, "عنوان النموذج", () => f.Title, v => f.Title = v ?? "", after: Reload)), 0);
        Put(Kit.Row("طريقة العرض", Kit.Combo(_w, "طريقة العرض", [(FormPresentation.Dialog, "نافذة"), (FormPresentation.SidePanel, "لوحة جانبية"), (FormPresentation.Page, "صفحة")], () => f.Presentation, v => f.Presentation = v)), 1);
        Put(Kit.Row("العرض", Kit.Number(_w, "عرض النموذج", () => f.Width, v => f.Width = Math.Clamp(v ?? 640, 320, 1800))), 2);
        _formProps.Children.Add(g);
        _formProps.Children.Add(Ui.Text($"الجدول: {t.DisplayName}", 12, muted: true));
        _formProps.Children.Add(Ui.Row(
            Kit.Check(_w, "السماح بحفظ مسودة", () => f.AllowDrafts, v => f.AllowDrafts = v),
            Kit.Check(_w, "عرض المرفقات", () => f.ShowAttachments, v => f.ShowAttachments = v),
            Kit.Check(_w, "مفعّل (يُستخدم كافتراضي عند التشغيل)", () => f.Enabled, v => f.Enabled = v)));
        _formProps.Children.Add(Ui.Row(
            Kit.Row("سلوك Enter", Kit.Combo(_w, "سلوك Enter في النموذج", [(FormEnterBehavior.NextField, "التالي"), (FormEnterBehavior.Stay, "ثابت"), (FormEnterBehavior.Wrap, "يلتف للأول")], () => f.EnterBehavior, v => f.EnterBehavior = v), "لا يحفظ Enter السجل أبداً؛ الحفظ بزر أو Ctrl+S."),
            Kit.Row("الكثافة", Kit.Combo(_w, "كثافة العرض", [(FormDensity.Comfortable, "مريحة"), (FormDensity.Compact, "مدمجة")], () => f.Density, v => f.Density = v))));
        _formProps.Children.Add(Kit.Row("قالب العرض (UI Kit)", Kit.Combo(_w, "قالب عرض النموذج", [(FormLayoutTemplate.Classic, "كلاسيكي احترافي"), (FormLayoutTemplate.Cards, "بطاقات حديثة"), (FormLayoutTemplate.Wizard, "معالج متعدد الخطوات"), (FormLayoutTemplate.CompactEntry, "مدمج"), (FormLayoutTemplate.QuickEntry, "إدخال سريع"), (FormLayoutTemplate.Tabs, "تبويبات الأقسام"), (FormLayoutTemplate.Dense, "بيانات كثيفة"), (FormLayoutTemplate.Document, "سجلات ووثائق"), (FormLayoutTemplate.Finance, "عمليات مالية وحسابية")], () => f.LayoutTemplate, v => f.LayoutTemplate = v), "القالب الافتراضي عند التشغيل؛ يمكن للمستخدم تغييره من نافذة الإدخال ويُحفظ اختياره. المعالج يجعل كل قسم خطوة عند خلو خطوات النموذج."));
        _formProps.Children.Add(Kit.Row("خلفية النموذج", Kit.Text(_w, "خلفية النموذج", () => f.Background, v => f.Background = v, after: Build), "لون #RRGGBB أو اسم مورد سمة مثل Hh.Surface — فارغ = الافتراضي."));
        _formProps.Children.Add(Kit.Row("خطوات المعالج (أسماء مفصولة بفواصل، فارغ = بدون خطوات)", Kit.Text(_w, "خطوات النموذج", () => string.Join("، ", f.Steps), v =>
            f.Steps = (v ?? "").Split([',', '،'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(), after: Build), "كل قسم يحدد رقم خطوته من خصائصه."));
        var childRels = _w.Design.Relations.Where(r => r.FromTableId == t.Id && r.Type != RelationType.OneToOne).ToList();
        if (childRels.Count > 0)
        {
            var sp = new WrapPanel();
            foreach (var r in childRels)
            {
                var rr = r;
                var label = r.Type == RelationType.ManyToMany ? $"{r.DisplayName}" : $"سجلات {_w.Design.Table(r.ToTableId)?.DisplayName}";
                sp.Children.Add(Kit.Check(_w, label, () => f.ChildRelationIds.Contains(rr.Id), v => { if (v) f.ChildRelationIds.Add(rr.Id); else f.ChildRelationIds.Remove(rr.Id); }));
            }
            _formProps.Children.Add(Kit.Row("لوحات السجلات المرتبطة (رأس-تفاصيل)", sp));
        }
        _formProps.Children.Add(Ui.Btn($"⚡ بعد الحفظ: {ActionEditor.Summary(f.AfterSave)}", () =>
        {
            var r = ActionEditor.Edit(_w, "إجراءات بعد الحفظ", f.AfterSave, t);
            if (r is null) return;
            _w.Change("إجراءات بعد الحفظ", () => f.AfterSave = r);
            Build();
        }));

        foreach (var s in f.Sections)
        {
            var sec = new TreeViewItem { Header = $"▤ {(string.IsNullOrWhiteSpace(s.Title) ? "قسم" : s.Title)}  •  {s.Columns} عمود" + (f.Steps.Count > 0 ? $"  •  خطوة {s.Step + 1}" : "") + (s.VisibleWhen is not null ? "  ⓘ" : ""), Tag = s, IsExpanded = true };
            foreach (var ff in s.Fields)
            {
                var fd = t.Fields.FirstOrDefault(x => x.Id == ff.FieldId);
                var flags = (ff.Hidden ? " 🚫" : "") + (ff.ReadOnly ? " 🔒" : "") + (ff.Required == true || ff.Required is null && fd?.Required == true ? " *" : "") + (ff.ColumnSpan > 1 ? $" ↔{ff.ColumnSpan}" : "") + (ff.VisibleWhen is not null ? " ⓘ" : "");
                sec.Items.Add(new TreeViewItem { Header = fd is null ? "⚠ حقل محذوف" : $"{ff.Label ?? fd.DisplayName}  ({FieldTypeInfo.ArabicNames[fd.Type]}){flags}", Tag = ff });
            }
            _layout.Items.Add(sec);
            if (ReferenceEquals(s, _selected)) sec.IsSelected = true;
            foreach (TreeViewItem it in sec.Items) if (ReferenceEquals(it.Tag, _selected)) it.IsSelected = true;
        }
        var missing = t.OrderedFields.Count(x => !f.AllFields.Any(a => a.FieldId == x.Id) && x.Type != FieldType.AutoNumber);
        if (missing > 0) _formProps.Children.Add(Kit.Tools(Ui.Text($"{missing} حقل من الجدول غير موجود في النموذج.", 12, muted: true), Ui.Btn("إضافة الحقول الناقصة",()=>{
            var added=0; _w.Change("مزامنة حقول النموذج",()=>added=StudioCanvas.Sync(f,t));
            if(added==0) Ui.Info("لا توجد حقول عادية ناقصة. لا تضاف الحقول السرية تلقائياً."); else Build();
        },tooltip:"إلحاق الحقول غير السرية دون تغيير التخطيط الحالي")));
        BuildInspector();
    }

    private FormSection? SectionOf(object? o) => o switch { FormSection s => s, FormFieldDef ff => Form?.Sections.FirstOrDefault(s => s.Fields.Contains(ff)), _ => Form?.Sections.LastOrDefault() };

    /// <summary>Selection objects are replaced on undo; re-resolve by identity after each change via Build().</summary>
    private void AddSection()
    {
        if (Form is not { } f) return;
        var name = Kit.Ask("قسم جديد", "عنوان القسم:", "قسم جديد");
        if (name is null) return;
        var s = new FormSection { Title = name, Columns = 2 };
        _w.Change("إضافة قسم", () => f.Sections.Add(s));
        _selected = Form!.Sections.LastOrDefault(); Build();
    }

    private void AddFields()
    {
        if (Form is not { } f || Table is not { } t) return;
        var sec = SectionOf(_selected);
        if (sec is null) { AddSection(); sec = Form?.Sections.LastOrDefault(); if (sec is null) return; }
        var available = t.OrderedFields.Where(x => !f.AllFields.Any(a => a.FieldId == x.Id)).ToList();
        if (available.Count == 0) { Ui.Info("كل حقول الجدول موجودة في النموذج."); return; }
        var d = new FormDialog("إضافة حقول", 420);
        var lb = d.Add("الحقول", new ListBox { SelectionMode = SelectionMode.Multiple, ItemsSource = available, DisplayMemberPath = nameof(FieldDef.DisplayName), Height = 280 });
        if (d.ShowDialog() != true || lb.SelectedItems.Count == 0) return;
        var ids = lb.SelectedItems.Cast<FieldDef>().Select(x => x.Id).ToList();
        var secId = sec.Id;
        _w.Change("إضافة حقول للنموذج", () => { var target = Form!.Sections.First(s => s.Id == secId); foreach (var id in ids) target.Fields.Add(new FormFieldDef { FieldId = id, ColumnSpan = t.Fields.First(x => x.Id == id).Type is FieldType.LongText or FieldType.RichText ? 2 : 1 }); });
        Build();
    }

    private void Move(int delta)
    {
        if (Form is not { } f) return;
        if (_selected is FormSection s) { var i = f.Sections.IndexOf(s); _w.Change("ترتيب الأقسام", () => Kit.Move(f.Sections, s, delta)); _selected = Form!.Sections.ElementAtOrDefault(Math.Clamp(i + delta, 0, Form.Sections.Count - 1)); }
        else if (_selected is FormFieldDef ff && SectionOf(ff) is { } sec)
        {
            var si = f.Sections.IndexOf(sec); var fi = sec.Fields.IndexOf(ff);
            _w.Change("ترتيب الحقول", () => Kit.Move(sec.Fields, ff, delta));
            var ns = Form!.Sections[si]; _selected = ns.Fields.ElementAtOrDefault(Math.Clamp(fi + delta, 0, ns.Fields.Count - 1));
        }
        Build();
    }

    private void MoveToSection()
    {
        if (Form is not { } f || _selected is not FormFieldDef ff || SectionOf(ff) is not { } from) return;
        var target = Ui.Choose("نقل الحقل", "إلى القسم:", f.Sections.Where(s => s != from).ToList(), s => s.Title);
        if (target is null) return;
        var fi = from.Fields.IndexOf(ff); var fromId = from.Id; var toId = target.Id;
        _w.Change("نقل حقل", () => { var a = Form!.Sections.First(s => s.Id == fromId); var b = Form.Sections.First(s => s.Id == toId); var item = a.Fields[fi]; a.Fields.RemoveAt(fi); b.Fields.Add(item); });
        _selected = null; Build();
    }

    private void RemoveSelected()
    {
        if (Form is not { } f) return;
        if (_selected is FormSection s)
        {
            if (s.Fields.Count > 0 && !Ui.Confirm($"إزالة القسم «{s.Title}» مع {s.Fields.Count} حقل من النموذج؟ (لا تُحذف الحقول من الجدول)")) return;
            _w.Change("إزالة قسم", () => f.Sections.Remove(s));
        }
        else if (_selected is FormFieldDef ff && SectionOf(ff) is { } sec) _w.Change("إزالة حقل من النموذج", () => sec.Fields.Remove(ff));
        _selected = null; Build();
    }

    private void BuildInspector()
    {
        _inspector.Children.Clear();
        // re-resolve the selection against the current design object graph
        if (_selected is FormSection os && Form?.Sections.Contains(os) != true) _selected = Form?.Sections.FirstOrDefault(x => x.Id == os.Id);
        if (_selected is FormFieldDef of && Form?.AllFields.Contains(of) != true) _selected = Form?.AllFields.FirstOrDefault(x => x.FieldId == of.FieldId);
        switch (_selected)
        {
            case FormSection s:
                _inspector.Children.Add(Ui.Text("خصائص القسم", 15, bold: true));
                _inspector.Children.Add(Kit.Row("العنوان", Kit.Text(_w, "عنوان القسم", () => s.Title, v => s.Title = v ?? "", after: Build)));
                _inspector.Children.Add(Kit.Row("عدد الأعمدة", Kit.Number(_w, "أعمدة القسم", () => s.Columns, v => s.Columns = (int)Math.Clamp(v ?? 2, 1, 4), Build)));
                if (Form!.Steps.Count > 0)
                    _inspector.Children.Add(Kit.Row("الخطوة", Kit.Combo(_w, "خطوة القسم", Form.Steps.Select((n, i) => (i, $"{i + 1}. {n}")), () => s.Step, v => s.Step = v, Build)));
                _inspector.Children.Add(Kit.Check(_w, "مطوي افتراضياً", () => s.Collapsed, v => s.Collapsed = v));
                _inspector.Children.Add(Kit.Row("يظهر فقط إذا", Expr("شرط ظهور القسم", () => s.VisibleWhen, v => s.VisibleWhen = v), "مثال: [Type] = \"شركة\""));
                break;
            case FormFieldDef ff:
                var fd = Table?.Fields.FirstOrDefault(x => x.Id == ff.FieldId);
                _inspector.Children.Add(Ui.Text(fd is null ? "حقل محذوف" : $"{fd.DisplayName}", 15, bold: true));
                if (fd is not null) _inspector.Children.Add(Ui.Text($"{FieldTypeInfo.ArabicNames[fd.Type]} • {fd.Name}", 11, muted: true));
                _inspector.Children.Add(Kit.Row("التسمية في النموذج", Kit.Text(_w, "تسمية الحقل", () => ff.Label, v => ff.Label = v, after: Build), "فارغ = اسم الحقل"));
                _inspector.Children.Add(Kit.Row("امتداد الأعمدة", Kit.Number(_w, "امتداد الحقل", () => ff.ColumnSpan, v => ff.ColumnSpan = (int)Math.Clamp(v ?? 1, 1, 4), Build)));
                _inspector.Children.Add(Kit.Row("إلزامي", Kit.Combo(_w, "إلزامية الحقل", [((bool?)null, $"حسب الجدول ({(fd?.Required == true ? "مطلوب" : "اختياري")})"), (true, "مطلوب"), (false, "اختياري")], () => ff.Required, v => ff.Required = v, Build),
                    "لا يمكن جعل حقل مطلوب في الجدول اختيارياً؛ التحقق في طبقة الخدمات يبقى سارياً."));
                _inspector.Children.Add(Kit.Check(_w, "للقراءة فقط", () => ff.ReadOnly, v => ff.ReadOnly = v, Build));
                _inspector.Children.Add(Kit.Check(_w, "مخفي", () => ff.Hidden, v => ff.Hidden = v, Build));
                _inspector.Children.Add(Kit.Check(_w, "إكمال تلقائي من القيم السابقة", () => ff.AutoComplete, v => ff.AutoComplete = v));
                _inspector.Children.Add(Kit.Row("قيمة افتراضية في هذا النموذج", Kit.Text(_w, "قيمة افتراضية", () => ff.DefaultValue, v => ff.DefaultValue = v), "ثابتة أو تعبير يبدأ بـ ="));
                _inspector.Children.Add(Kit.Row("يظهر فقط إذا", Expr("شرط ظهور الحقل", () => ff.VisibleWhen, v => ff.VisibleWhen = v)));
                _inspector.Children.Add(Kit.Row("يُفعّل فقط إذا", Expr("شرط تفعيل الحقل", () => ff.EnabledWhen, v => ff.EnabledWhen = v), "عند عدم تحقق الشرط يصبح الحقل للقراءة فقط."));
                _inspector.Children.Add(Kit.Row("إلزامي فقط إذا", Expr("شرط إلزامية الحقل", () => ff.RequiredWhen, v => ff.RequiredWhen = v), "يظهر نجمة ويُمنع الحفظ أثناء تحقق الشرط."));
                _inspector.Children.Add(Kit.Row("تعليمات تحت الحقل", Kit.Text(_w, "تعليمات الحقل في النموذج", () => ff.HelpText, v => ff.HelpText = v), "فارغ = تعليمات الحقل من الجدول."));
                _inspector.Children.Add(Kit.Row("ترتيب التبويب (0 = تلقائي)", Kit.Number(_w, "ترتيب تبويب الحقل", () => ff.TabIndex, v => ff.TabIndex = (int)Math.Clamp(v ?? 0, 0, 9999))));
                _inspector.Children.Add(Kit.Row("سلوك Enter للحقل", Kit.Combo(_w, "سلوك Enter للحقل", [(FormFieldEnterBehavior.Inherit, "حسب النموذج"), (FormFieldEnterBehavior.NextField, "التالي"), (FormFieldEnterBehavior.Stay, "ثابت"), (FormFieldEnterBehavior.Wrap, "يلتف للأول")], () => ff.EnterBehavior, v => ff.EnterBehavior = v)));
                break;
            default:
                _inspector.Children.Add(Ui.Text("اختر قسماً أو حقلاً لتعديل خصائصه.", 13, muted: true, wrap: true));
                break;
        }
    }

    /// <summary>Real run-mode preview inside the designer: the actual RecordFormPanel with saving disabled.</summary>
    private void Preview()
    {
        if (Form is not { } f || Table is not { } t) return;
        new FormPreviewWindow(_w.S, t, f).ShowDialog();
    }

    private void AnalyzeDialog()
    {
        if (Form is not { } f || Table is not { } t) return;
        var r = FormAnalyzer.Analyze(f, t);
        var text = r.Issues.Count == 0 ? "النموذج سليم: لا توجد ملاحظات." :
            string.Join("\n", r.Issues.Select(i => (i.Severity == FormIssueSeverity.Error ? "⛔ خطأ: " : "⚠ تنبيه: ") + i.Message));
        Ui.Info(text, $"فحص النموذج — {r.Errors.Count} خطأ، {r.Warnings.Count} تنبيه");
    }

    private void Publish()
    {
        if (Form is not { } f || Table is not { } t) return;
        var analysis = FormAnalyzer.Analyze(f, t);
        if (analysis.HasErrors)
        {
            Ui.Info("لا يمكن نشر الإصدار قبل إصلاح الأخطاء:\n" + string.Join("\n", analysis.Errors.Select(e => "• " + e.Message)), "أخطاء تمنع النشر");
            return;
        }
        var note = Ui.Prompt("نشر إصدار نموذج", "ملاحظة الإصدار (اختياري، وإلغاء = بدون ملاحظة):");
        _w.Change("نشر إصدار نموذج", () => FormPublisher.Publish(_w.Design.FormVersions, f, _w.S.User.UserName, note));
        var version = _w.Design.FormVersions.Where(v => v.FormId == f.Id).Select(v => v.Version).DefaultIfEmpty(0).Max();
        Ui.Info($"تم نشر الإصدار رقم {version} من النموذج «{f}». التصميم الحالي يبقى قابلاً للتعديل كمسودة.", "نشر إصدار");
    }

    private void VersionsDialog()
    {
        if (Form is not { } f) return;
        var mine = _w.Design.FormVersions.Where(v => v.FormId == f.Id).OrderByDescending(v => v.Version).ToList();
        if (mine.Count == 0)
        {
            Ui.Info("لا توجد إصدارات منشورة لهذا النموذج بعد.\nاستخدم «🚀 نشر إصدار» لحفظ نسخة مجمّدة مرقّمة من التصميم الحالي.", "إصدارات النموذج");
            return;
        }
        var pick = Ui.Choose("إصدارات النموذج", "اختر إصداراً:", mine,
            v => $"إصدار {v.Version} — {v.PublishedAt:yyyy-MM-dd HH:mm} — {v.PublishedBy}{(string.IsNullOrWhiteSpace(v.Note) ? "" : " — " + v.Note)}");
        if (pick is null) return;
        var act = Ui.Choose("إصدار النموذج", "ماذا تفعل بهذا الإصدار؟", ["استعادة كتصميم حالي (مسودة)", "مقارنة مع التصميم الحالي", "إلغاء"]);
        if (act is null || act == "إلغاء") return;
        if (act.StartsWith("مقارنة"))
        {
            var lines = FormPublisher.Diff(f, pick.Snapshot);
            Ui.Info(lines.Count == 0 ? "لا توجد فروق بين هذا الإصدار والتصميم الحالي." : string.Join("\n", lines), $"مقارنة إصدار {pick.Version} بالتصميم الحالي");
            return;
        }
        if (!Ui.Confirm($"استعادة إصدار {pick.Version} كتصميم حالي؟\nسيُستبدل التصميم الحالي بالكامل (يمكن التراجع بـ Ctrl+Z، والإصدارات المنشورة لا تتأثر).", "استعادة إصدار", yes: "استعادة"))
            return;
        var restored = FormPublisher.Restore(pick);
        var formId = f.Id;
        _w.Change("استعادة إصدار نموذج", () =>
        {
            var i = _w.Design.Forms.FindIndex(x => x.Id == formId);
            if (i >= 0) _w.Design.Forms[i] = restored; else _w.Design.Forms.Add(restored);
        });
        _selected = null;
        Build();
    }

    private TextBox Expr(string what, Func<string?> get, Action<string?> set) => Kit.Text(_w, what, get, v =>
    {
        if (v is not null && !Core.Expressions.ExpressionParser.TryParse(v.TrimStart('='), out _, out var err)) throw new HudHudException(ErrorCategory.Validation, "خطأ في التعبير: " + err);
        set(v);
    }, ltr: true, after: Build);
}

/// <summary>Design-mode preview window: hosts a real <see cref="RecordFormPanel"/> for a new record
/// with saving disabled, so typing, Enter navigation and live rules can be tried safely.</summary>
public sealed class FormPreviewWindow : HhWindow
{
    public FormPreviewWindow(SystemSession s, TableDef t, FormDef f)
        : base("معاينة النموذج", Math.Max(560, (f.Width > 0 ? f.Width : 640) + 80), 720, false)
    {
        var panel = new RecordFormPanel(s, t, null, f, null, null, embedded: true, preview: true);
        Title = panel.Caption + " — معاينة (لا تحفظ)";

        // §6 preview controls: zoom, background opacity, and display-mode scope.
        // The mode applies the platform dark/light palette into a scoped ResourceDictionary on the
        // preview host, so the SAME form renders in the other mode without touching the app theme.
        var zoom = new ScaleTransform(1, 1);
        panel.LayoutTransform = zoom;
        var zoomLabel = Ui.Text("100%", 13, muted: true);
        var zoomSlider = new Slider { Minimum = 0.5, Maximum = 1.6, Value = 1, Width = 130, VerticalAlignment = VerticalAlignment.Center, ToolTip = "تكبير/تصغير المعاينة" };
        System.Windows.Automation.AutomationProperties.SetName(zoomSlider, "تكبير المعاينة");
        zoomSlider.ValueChanged += (_, e) => { zoom.ScaleX = zoom.ScaleY = e.NewValue; zoomLabel.Text = $"{e.NewValue:P0}"; };

        var bgLayer = new Border();
        bgLayer.SetResourceReference(Border.BackgroundProperty, "Hh.Bg");
        var opacityLabel = Ui.Text("100%", 13, muted: true);
        var opacitySlider = new Slider { Minimum = 0.15, Maximum = 1, Value = 1, Width = 130, VerticalAlignment = VerticalAlignment.Center, ToolTip = "عتامة خلفية المعاينة" };
        System.Windows.Automation.AutomationProperties.SetName(opacitySlider, "عتامة خلفية المعاينة");
        opacitySlider.ValueChanged += (_, e) => { bgLayer.Opacity = e.NewValue; opacityLabel.Text = $"{e.NewValue:P0}"; };

        var scope = new Border();
        var modes = new[] { "حسب النظام", "داكن", "فاتح" };
        var modeBar = HudHud360.App.Infrastructure.UiKit.Segmented(modes, 0, i =>
        {
            scope.Resources.Clear();
            var themes = AppHost.Services.GetService<ThemeService>();
            if (themes is null) return;
            if (i == 1) themes.Apply(new ThemeDef(), scope.Resources);
            else if (i == 2) themes.Apply(ThemeService.PlatformLight(), scope.Resources);
        });
        System.Windows.Automation.AutomationProperties.SetName(modeBar, "وضع عرض المعاينة");

        var scroller = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var inner = new Grid();
        inner.Children.Add(bgLayer);
        inner.Children.Add(scroller);
        scope.Child = inner;

        var dock = new DockPanel();
        var note = Ui.Text("وضع المعاينة داخل المصمم: جرّب الكتابة، التنقل بـ Enter، والحقول الشرطية. أزرار الحفظ معطّلة هنا حتى لا تُكتب بيانات حقيقية أثناء التصميم.", 12, muted: true, wrap: true);
        note.Margin = new Thickness(12, 8, 12, 4);
        DockPanel.SetDock(note, Dock.Top);
        dock.Children.Add(note);
        var tools = Ui.Row(
            Ui.Text("تكبير:", 13, muted: true), zoomSlider, zoomLabel,
            Ui.Text("عتامة الخلفية:", 13, muted: true), opacitySlider, opacityLabel,
            Ui.Text("الوضع:", 13, muted: true), modeBar);
        tools.Margin = new Thickness(12, 4, 12, 6);
        DockPanel.SetDock(tools, Dock.Top);
        dock.Children.Add(tools);
        dock.Children.Add(scope);
        Content = dock;
    }
}

// ============================================================================ Navigation
/// <summary>Navigation designer: menu tree (groups, nesting), targets, icons, visibility conditions, menu position/tabs/breadcrumbs.</summary>
public sealed class NavigationDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly TreeView _tree = new() { MinHeight = 300 };
    private readonly StackPanel _inspector = new();
    private readonly StackPanel _settings = new();
    private string? _itemId;
    public string Title => "التنقل"; public string Icon => "menu-2";
    public FrameworkElement View { get; }

    public NavigationDesigner(StudioWindow w)
    {
        _w = w;
        var tools = new WrapPanel();
        foreach (var (t, a, tip) in new (string, Action, string)[] {
            ("＋ عنصر", AddItem, "إضافة عنصر تنقل"), ("＋ مجموعة", AddGroup, "إضافة مجموعة"), ("▲", () => Move(-1), "لأعلى"), ("▼", () => Move(1), "لأسفل"),
            ("⇥ داخل", Indent, "نقل داخل المجموعة السابقة"), ("⇤ خارج", Outdent, "نقل للمستوى الأعلى"), ("🗑", Delete, "حذف"),
            ("⚙ توليد قياسي", Standard, "إضافة عناصر لكل الشاشات والتقارير غير الموجودة") })
        { var b = Ui.Btn(t, a, tooltip: tip); b.Margin = new Thickness(0, 0, 4, 4); tools.Children.Add(b); }
        _tree.SelectedItemChanged += (_, _) => { if (_tree.SelectedItem is TreeViewItem { Tag: string id }) { _itemId = id; BuildInspector(); } };
        var center = new DockPanel();
        var head = new StackPanel { Children = { Ui.Text("قائمة التنقل", 15, bold: true), tools } };
        DockPanel.SetDock(head, Dock.Top);
        center.Children.Add(head); center.Children.Add(_tree);
        View = Kit.ThreePane("navigation", "الإعدادات", "الخصائص", Kit.Panel(Kit.Scroll(_settings)), Kit.Panel(center), Kit.Panel(Kit.Scroll(_inspector)), 270, 340);
    }

    private List<NavItem> Root => _w.Design.Navigation;
    private NavItem? Item => Root.SelectMany(n => n.SelfAndDescendants()).FirstOrDefault(n => n.Id == _itemId);
    private List<NavItem> ListOf(NavItem n) => Root.Contains(n) ? Root : Root.SelectMany(x => x.SelfAndDescendants()).First(p => p.Children.Contains(n)).Children;

    public void Reload()
    {
        var ns = _w.Design.NavigationSettings;
        _settings.Children.Clear();
        _settings.Children.Add(Ui.Text("إعدادات القائمة", 15, bold: true));
        _settings.Children.Add(Kit.Row("موضع القائمة", Kit.Combo(_w, "موضع القائمة", [(NavPosition.Right, "يمين"), (NavPosition.Left, "يسار"), (NavPosition.Top, "أعلى")], () => ns.Position, v => ns.Position = v)));
        _settings.Children.Add(Kit.Row("عرض القائمة الجانبية", Kit.Number(_w, "عرض القائمة", () => ns.SidebarWidth, v => ns.SidebarWidth = Math.Clamp(v ?? 240, 160, 420))));
        _settings.Children.Add(Kit.Check(_w, "فتح الصفحات في تبويبات", () => ns.UseTabs, v => ns.UseTabs = v));
        _settings.Children.Add(Kit.Check(_w, "إظهار مسار التنقل", () => ns.ShowBreadcrumbs, v => ns.ShowBreadcrumbs = v));
        _settings.Children.Add(Kit.Check(_w, "قائمة مطوية افتراضياً", () => ns.Collapsed, v => ns.Collapsed = v));
        _settings.Children.Add(Kit.Row("الشاشة الرئيسية", Kit.Combo(_w, "الشاشة الرئيسية", _w.Design.Screens.Select(s => ((string?)s.Id, s.ToString())).Prepend((null, "— أول شاشة متاحة —")), () => _w.Design.HomeScreenId, v => _w.Design.HomeScreenId = v)));
        _settings.Children.Add(Ui.Text("القائمة تعرض لكل مستخدم فقط ما يملك صلاحية فتحه.", 11, muted: true, wrap: true));

        _tree.Items.Clear();
        TreeViewItem Node(NavItem n)
        {
            var t = new TreeViewItem { Header = $"{n.Icon ?? (n.TargetType == NavTargetType.Group ? "📁" : "•")}  {n.Title}   — {Describe(n)}" + (n.Hidden ? "  🚫" : "") + (n.VisibleWhen is not null ? "  ⓘ" : ""), Tag = n.Id, IsExpanded = true };
            foreach (var c in n.Children) t.Items.Add(Node(c));
            if (n.Id == _itemId) t.IsSelected = true;
            return t;
        }
        foreach (var n in Root) _tree.Items.Add(Node(n));
        if (Root.Count == 0) _tree.Items.Add(new TreeViewItem { Header = "القائمة فارغة — في التشغيل تُعرض كل الشاشات تلقائياً. أضف عناصر للتحكم بالترتيب.", IsEnabled = false });
        BuildInspector();
    }

    private string Describe(NavItem n) => n.TargetType switch
    {
        NavTargetType.Screen => "شاشة: " + (_w.Design.Screen(n.TargetId)?.ToString() ?? "⚠ غير موجودة"),
        NavTargetType.Report => "تقرير: " + (_w.Design.Report(n.TargetId)?.ToString() ?? "⚠ غير موجود"),
        NavTargetType.Form => "نموذج: " + (_w.Design.Form(n.TargetId)?.ToString() ?? "⚠ غير موجود"),
        NavTargetType.Group => $"مجموعة ({n.Children.Count})",
        _ => TypeName(n.TargetType)
    };

    private static string TypeName(NavTargetType t) => t switch
    {
        NavTargetType.Screen => "شاشة", NavTargetType.Report => "تقرير", NavTargetType.Form => "نموذج إدخال", NavTargetType.Tasks => "المهام", NavTargetType.Notifications => "الإشعارات",
        NavTargetType.Search => "البحث", NavTargetType.Audit => "سجل التدقيق", _ => "مجموعة"
    };

    private void Insert(NavItem n)
    {
        var sel = Item;
        _w.Change("إضافة عنصر تنقل", () =>
        {
            if (sel?.TargetType == NavTargetType.Group) sel.Children.Add(n);
            else if (sel is not null) { var l = ListOf(sel); l.Insert(l.IndexOf(sel) + 1, n); }
            else Root.Add(n);
        });
        _itemId = n.Id; Reload();
    }

    private void AddItem()
    {
        var types = Enum.GetValues<NavTargetType>().Where(t => t != NavTargetType.Group).ToList();
        var type = Ui.Choose("عنصر تنقل", "النوع:", types.Select(t => new Box(t, TypeName(t))).ToList(), b => b.Label);
        if (type is null) return;
        var n = new NavItem { TargetType = type.Type, Title = type.Label };
        switch (type.Type)
        {
            case NavTargetType.Screen:
                var s = Ui.Choose("الشاشة", "اختر الشاشة:", _w.Design.Screens, x => x.ToString()); if (s is null) return; n.TargetId = s.Id; n.Title = s.ToString(); n.Icon = s.Icon; break;
            case NavTargetType.Report:
                var r = Ui.Choose("التقرير", "اختر التقرير:", _w.Design.Reports, x => x.ToString()); if (r is null) return; n.TargetId = r.Id; n.Title = r.ToString(); n.Icon = "📄"; break;
            case NavTargetType.Form:
                var f = Ui.Choose("النموذج", "اختر النموذج:", _w.Design.Forms, x => x.ToString()); if (f is null) return; n.TargetId = f.Id; n.Title = "إضافة " + f; n.Icon = "＋"; break;
            case NavTargetType.Tasks: n.Icon = "☑"; break;
            case NavTargetType.Notifications: n.Icon = "🔔"; break;
            case NavTargetType.Search: n.Icon = "🔍"; break;
            case NavTargetType.Audit: n.Icon = "🛡"; break;
        }
        Insert(n);
    }

    private sealed record Box(NavTargetType Type, string Label);

    private void AddGroup()
    {
        var name = Kit.Ask("مجموعة", "اسم المجموعة:");
        if (string.IsNullOrWhiteSpace(name)) return;
        var n = new NavItem { Title = name.Trim(), TargetType = NavTargetType.Group, Icon = "📁" };
        _w.Change("إضافة مجموعة", () => Root.Add(n));
        _itemId = n.Id; Reload();
    }

    private void Move(int d) { if (Item is { } n) { _w.Change("ترتيب التنقل", () => Kit.Move(ListOf(n), n, d)); Reload(); } }

    private void Indent()
    {
        if (Item is not { } n) return;
        var list = ListOf(n); var i = list.IndexOf(n);
        if (i <= 0 || list[i - 1].TargetType != NavTargetType.Group) { Ui.Info("العنصر السابق يجب أن يكون مجموعة."); return; }
        _w.Change("نقل داخل مجموعة", () => { list.RemoveAt(i); list[i - 1].Children.Add(n); });
        Reload();
    }

    private void Outdent()
    {
        if (Item is not { } n || Root.Contains(n)) return;
        var parent = Root.SelectMany(x => x.SelfAndDescendants()).First(p => p.Children.Contains(n));
        var grand = ListOf(parent);
        _w.Change("نقل للمستوى الأعلى", () => { parent.Children.Remove(n); grand.Insert(grand.IndexOf(parent) + 1, n); });
        Reload();
    }

    private void Delete()
    {
        if (Item is not { } n) return;
        if (n.Children.Count > 0 && !Ui.Confirm($"حذف المجموعة «{n.Title}» وكل عناصرها ({n.Children.Count})؟")) return;
        _w.Change("حذف عنصر تنقل", () => ListOf(n).Remove(n));
        _itemId = null; Reload();
    }

    private void Standard() { _w.Change("توليد تنقل قياسي", () => DesignOps.EnsureStandardNavigation(_w.Design)); Reload(); }

    private void BuildInspector()
    {
        _inspector.Children.Clear();
        if (Item is not { } n) { _inspector.Children.Add(Ui.Text("اختر عنصراً.", 13, muted: true)); return; }
        _inspector.Children.Add(Ui.Text("خصائص العنصر", 15, bold: true));
        _inspector.Children.Add(Kit.Row("العنوان", Kit.Text(_w, "عنوان العنصر", () => n.Title, v => n.Title = v ?? n.Title, after: Reload)));
        _inspector.Children.Add(Kit.Row("الأيقونة (رمز)", Kit.Text(_w, "أيقونة العنصر", () => n.Icon, v => n.Icon = v, after: Reload)));
        _inspector.Children.Add(Kit.Row("النوع", Ui.Text(TypeName(n.TargetType), 13)));
        IEnumerable<(string?, string)>? targets = n.TargetType switch
        {
            NavTargetType.Screen => _w.Design.Screens.Select(s => ((string?)s.Id, s.ToString())),
            NavTargetType.Report => _w.Design.Reports.Select(s => ((string?)s.Id, s.ToString())),
            NavTargetType.Form => _w.Design.Forms.Select(s => ((string?)s.Id, s.ToString())),
            _ => null
        };
        if (targets is not null) _inspector.Children.Add(Kit.Row("الهدف", Kit.Combo(_w, "هدف العنصر", targets, () => n.TargetId, v => n.TargetId = v, Reload)));
        if(n.TargetType==NavTargetType.Screen && _w.Design.Screen(n.TargetId) is {} screen)
        {
            _inspector.Children.Add(Kit.Row("فتح الوجهة",Kit.Combo(_w,"طريقة فتح الشاشة",[("default","حسب النظام"),("dialog","نافذة حوار"),("tab","تبويب مستقل عند استخدام التبويبات")],()=>n.OpenMode??"default",x=>n.OpenMode=x)));
            _inspector.Children.Add(Ui.Btn("تعديل الشاشة المرتبطة",()=>_w.Show<ScreenDesigner>().Open(screen.Id)));
        }
        if(n.TargetType==NavTargetType.Form && _w.Design.Form(n.TargetId) is {} targetForm) _inspector.Children.Add(Ui.Btn("تعديل النموذج المرتبط",()=>_w.Show<FormsDesigner>().Open(targetForm.Id)));
        _inspector.Children.Add(Kit.Check(_w, "مخفي", () => n.Hidden, v => n.Hidden = v, Reload));
        _inspector.Children.Add(Kit.Row("يظهر فقط إذا (تعبير)", Kit.Text(_w, "شرط ظهور العنصر", () => n.VisibleWhen, v =>
        {
            if (v is not null && !Core.Expressions.ExpressionParser.TryParse(v.TrimStart('='), out _, out var err)) throw new HudHudException(ErrorCategory.Validation, "خطأ في التعبير: " + err);
            n.VisibleWhen = v;
        }, ltr: true, after: Reload), "مثال: IsInRole(\"مدير\")"));
    }
}

// ============================================================================ Theme
/// <summary>Per-system theme editor with identity presets, custom saved themes and a live preview.</summary>
public sealed class ThemeDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly StackPanel _editor = new();
    private readonly Border _preview = new() { Padding = new Thickness(16), Margin = new Thickness(6) };
    public string Title => "الثيم والهوية"; public string Icon => "palette";
    public FrameworkElement View { get; }

    public static IReadOnlyList<ThemeDef> Presets { get; } =
    [
        new ThemeDef(),
        new ThemeDef { Name = "الأسود الهادئ", IsDark = true, Primary = "#D4AF37", Accent = "#F0D57A", Background = "#0F0F10", Surface = "#1A1A1C", Text = "#EDEDED", MutedText = "#9A9A9E", Border = "#2C2C30" },
        ThemeDef.Light(),
        new ThemeDef { Name = "الأبيض والذهبي", IsDark = false, Primary = "#A67C00", Accent = "#C9A227", Background = "#FFFFFF", Surface = "#FAFAF7", Text = "#1A1A1A", MutedText = "#6B6B6B", Border = "#E6E2D6" },
        new ThemeDef { Name = "الرمادي الفاتح", IsDark = false, Primary = "#3D4A5C", Accent = "#C9A227", Background = "#ECEEF1", Surface = "#F7F8FA", Text = "#22262B", MutedText = "#66707A", Border = "#D3D7DD" }
    ];

    public ThemeDesigner(StudioWindow w)
    {
        _w = w;
        View = Kit.ThreePane("theme", null, "المعاينة", null, Kit.Panel(Kit.Scroll(_editor)), Kit.Panel(Kit.Scroll(_preview)), 0, 460);
    }

    private ThemeDef T => _w.Design.Theme;

    public void Reload()
    {
        _editor.Children.Clear();
        _editor.Children.Add(Ui.Text("ثيم النظام", 16, bold: true));
        _editor.Children.Add(Ui.Text("يُطبّق على بيئة التشغيل لهذا النظام فقط. كل نظام له ثيمه المستقل.", 12, muted: true, wrap: true));
        var presets = new WrapPanel();
        foreach (var p in Presets.Concat(_w.Design.CustomThemes))
        {
            var pp = p;
            var sw = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var c in new[] { p.Background, p.Surface, p.Primary, p.Text }) sw.Children.Add(new Border { Width = 14, Height = 14, Background = ThemeService.TryBrush(c), Margin = new Thickness(1) });
            var b = new Button { Content = new StackPanel { Children = { sw, new TextBlock { Text = p.Name, FontSize = 12, Margin = new Thickness(0, 3, 0, 0) } } }, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(8, 6, 8, 6) };
            b.Click += (_, _) => Ui.Run(() => { _w.Change("تطبيق ثيم " + pp.Name, () => _w.Design.Theme = pp.Clone()); Reload(); });
            presets.Children.Add(b);
        }
        _editor.Children.Add(Kit.Row("قوالب جاهزة", presets));
        _editor.Children.Add(Ui.Row(
            Ui.Btn("💾 حفظ كثيم مخصص", () =>
            {
                var n = Kit.Ask("ثيم مخصص", "اسم الثيم:", T.Name + " مخصص");
                if (string.IsNullOrWhiteSpace(n)) return;
                _w.Change("حفظ ثيم مخصص", () => { var c = T.Clone(); c.Name = n.Trim(); T.Name = c.Name; _w.Design.CustomThemes.RemoveAll(x => x.Name == c.Name); _w.Design.CustomThemes.Add(c); });
                Reload();
            }),
            Ui.Btn("🗑 حذف الثيمات المخصصة", () => { if (_w.Design.CustomThemes.Count > 0 && Ui.Confirm("حذف كل الثيمات المخصصة المحفوظة؟")) { _w.Change("حذف ثيمات", () => _w.Design.CustomThemes.Clear()); Reload(); } })));

        _editor.Children.Add(Kit.Row("اسم الثيم", Kit.Text(_w, "اسم الثيم", () => T.Name, v => T.Name = v ?? T.Name)));
        _editor.Children.Add(Kit.Check(_w, "ثيم داكن", () => T.IsDark, v => T.IsDark = v, Refresh));
        void Color(string label, Func<string> get, Action<string> set)
        {
            var tb = Kit.Text(_w, label, get, v => set(Manager.ColorPicker.Normalize(v) ?? throw new HudHudException(ErrorCategory.Validation, "لون غير صالح. مثال: #C9A227")), ltr: true, after: Refresh);
            tb.Width = 110;
            var sw = new Border { Width = 26, Height = 22, Background = ThemeService.TryBrush(get()), BorderThickness = new Thickness(1), BorderBrush = System.Windows.Media.Brushes.Gray, Margin = new Thickness(4, 0, 4, 0) };
            var pick = Ui.Btn("…", () => { var c = Manager.ColorPicker.Pick(get(), label); if (c is null) return; _w.Change(label, () => set(c)); Refresh(); });
            _editor.Children.Add(Kit.Row(label, Ui.Row(tb, sw, pick)));
        }
        Color("اللون الأساسي", () => T.Primary, v => T.Primary = v);
        Color("لون التمييز", () => T.Accent, v => T.Accent = v);
        Color("الخلفية", () => T.Background, v => T.Background = v);
        Color("الأسطح والبطاقات", () => T.Surface, v => T.Surface = v);
        Color("النص", () => T.Text, v => T.Text = v);
        Color("النص الثانوي", () => T.MutedText, v => T.MutedText = v);
        Color("الحدود", () => T.Border, v => T.Border = v);
        _editor.Children.Add(Kit.Tools(Ui.Btn("تصدير الثيم",()=>{
            if(Ui.SaveFile("JSON (*.json)|*.json","HudHud-theme.json") is {} file) System.IO.File.WriteAllText(file,Json.Serialize(T));
        }),Ui.Btn("استيراد ثيم",()=>{
            if(Ui.OpenFile("JSON (*.json)|*.json") is not {} file) return;
            if(new System.IO.FileInfo(file).Length>65536) { Ui.Error("حجم ملف الثيم غير صالح."); return; }
            var theme=Json.Deserialize<ThemeDef>(System.IO.File.ReadAllText(file));
            if(string.IsNullOrWhiteSpace(theme.Name)||string.IsNullOrWhiteSpace(theme.FontFamily)||theme.FontFamily.IndexOfAny(['/', '\\', ':','#'])>=0 || !double.IsFinite(theme.FontSize)||theme.FontSize is <10 or >24 || !double.IsFinite(theme.CornerRadius)||theme.CornerRadius is <0 or >64 || !double.IsFinite(theme.Spacing)||theme.Spacing is <0 or >64 || new[]{theme.Primary,theme.Background,theme.Accent,theme.Surface,theme.Text,theme.MutedText,theme.Border}.Any(v=>!Rgb.TryParse(v,out _))) { Ui.Error("بيانات الثيم أو ألوانه غير صالحة."); return; }
            var p=ThemePalette.From(theme);
            if(!Ui.Confirm($"معاينة «{theme.Name}» بدلاً من «{T.Name}»؟ تصحيحات التباين: {p.Corrections.Count}. يمكنك التراجع قبل الحفظ.")) return;
            _w.Change("استيراد الثيم",()=>_w.Design.Theme=theme); Reload();
        }), Ui.Btn("فحص التباين",()=>{var p=ThemePalette.From(T); Ui.Info($"أدنى نسبة لنص عادي بعد التصحيح: {p.Pairs().Where(v=>v.Min==Contrast.Text).Min(v=>Contrast.Ratio(v.Fg,v.Bg)):0.00}:1\n"+string.Join("\n",p.Corrections),"التباين");})));
        _editor.Children.Add(Kit.Row("الخط", Kit.Combo(_w, "الخط", new[] { "Segoe UI", "Tahoma", "Arial", "Calibri", "Sakkal Majalla", "Traditional Arabic", "Simplified Arabic" }.Select(f => (f, f)), () => T.FontFamily, v => T.FontFamily = v, Refresh)));
        _editor.Children.Add(Kit.Row("حجم الخط", Kit.Number(_w, "حجم الخط", () => T.FontSize, v => T.FontSize = Math.Clamp(v ?? 14, 10, 24), Refresh)));
        _editor.Children.Add(Kit.Row("استدارة الزوايا", Kit.Number(_w, "استدارة الزوايا", () => T.CornerRadius, v => T.CornerRadius = Math.Clamp(v ?? 8, 0, 24), Refresh)));
        _editor.Children.Add(Kit.Row("المسافات", Kit.Number(_w, "المسافات", () => T.Spacing, v => T.Spacing = Math.Clamp(v ?? 8, 2, 24), Refresh)));
        _editor.Children.Add(Kit.Check(_w, "ظلال", () => T.Shadows, v => T.Shadows = v, Refresh));
        BuildPreview();
    }

    private void Refresh() => Reload();

    private void BuildPreview()
    {
        var svc = (ThemeService?)AppHost.Services.GetService(typeof(ThemeService));
        _preview.Resources = new ResourceDictionary();
        svc?.Apply(T, _preview.Resources);
        _preview.SetResourceReference(Border.BackgroundProperty, "Hh.Bg");
        var sp = new StackPanel { FlowDirection = FlowDirection.RightToLeft };
        sp.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Hh.Font");
        var title = Ui.Text("معاينة الثيم", 19, true);
        title.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Text");
        sp.Children.Add(title);
        var card = new Border { Margin = new Thickness(0, T.Spacing, 0, T.Spacing) };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Hh.Card");
        card.SetResourceReference(Border.BackgroundProperty, "Hh.Surface"); card.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        if (T.Shadows) card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Opacity = 0.25 };
        var inner = new StackPanel();
        var h = Ui.Text("بطاقة عميل", 16, true);
        var m = Ui.Text("نص ثانوي توضيحي • آخر تحديث اليوم", 13, muted:true);
        var tb = new TextBox { Text = "حقل إدخال", Margin = new Thickness(0, T.Spacing, 0, T.Spacing) };
        var primary = new Button { Content = "زر أساسي" }; primary.SetResourceReference(FrameworkElement.StyleProperty, "Hh.PrimaryButton");
        var normal = new Button { Content = "زر عادي" };
        inner.Children.Add(h); inner.Children.Add(m); inner.Children.Add(tb); inner.Children.Add(Ui.Row(primary, normal));
        card.Child = inner;
        sp.Children.Add(card);
        var kpi = new Border { CornerRadius = new CornerRadius(T.CornerRadius), Padding = new Thickness(T.Spacing * 1.5) };
        kpi.SetResourceReference(Border.BackgroundProperty, "Hh.Primary");
        var kt = Ui.Text("١٬٢٥٠  طلب هذا الشهر", 19, true); kt.SetResourceReference(TextBlock.ForegroundProperty, "Hh.OnPrimary");
        kpi.Child = kt;
        sp.Children.Add(kpi);
        _preview.Child = sp;
    }
}
