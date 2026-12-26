using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Expressions;
using HudHud360.Core.Localization;
using HudHud360.Core.Ui;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;

namespace HudHud360.App.Studio;

public sealed partial class ActionEditor
{
    private static string? Help(ActionType type) => type switch
    {
        ActionType.Add => "اختر جدولاً ثم نموذجاً لعرض السجل قبل الحفظ. بدون نموذج تتم الإضافة مباشرة.",
        ActionType.Edit => "اختر نموذجاً لمراجعة السجل أو حدّد الحقول لتعديلها مباشرة.",
        ActionType.OpenForm => "يفتح نموذجاً لإنشاء سجل أو تعديل سجل موجود. عند عدم اختيار نموذج يُستخدم أول نموذج للجدول.",
        ActionType.OpenRecord => "يفتح السجل المحدد في النموذج المرتبط بالجدول.",
        ActionType.Save => "يحفظ النموذج المفتوح حالياً. لا ينشئ سجلاً مستقلاً.",
        ActionType.Refresh => "يعيد تحميل بيانات العنصر المختار أو الشاشة كلها.",
        ActionType.BulkUpdate => "يطبّق القيمة على السجلات المحددة عند التشغيل فقط.",
        ActionType.SetField => "يمكن إدخال قيمة ثابتة أو تعبير مثل =[Price]*[Qty].",
        ActionType.Delete => "يحذف السجل المحدد عند التنفيذ. يُنصح بإبقاء طلب التأكيد مفعّلاً.",
        ActionType.Confirm => "تتوقف الخطوات التالية إذا ألغى المستخدم التأكيد.",
        _ => null
    };

    private string Caption(ActionStep s)
    {
        var name = ActionInfo.ArabicNames.GetValueOrDefault(s.Type, s.Type.ToString());
        var detail = string.Join("، ", s.Params.Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .OrderBy(x => x.Key switch { "TableId" => 0, "FormId" or "Field" => 1, _ => 2 })
            .Take(2).Select(x => Describe(x.Key, x.Value).ReplaceLineEndings(" ")));
        return $"{_steps.IndexOf(s) + 1}. {name}" + (detail.Length > 0 ? $"  ({detail})" : "") + (s.Condition != null ? "  ⟨شرط⟩" : "");
    }

    private void Changed(ActionStep step)
    {
        if (_list.SelectedItem is ListBoxItem item && item.Tag == step)
        {
            item.Content = Caption(step);
            item.ToolTip = item.Content;
        }
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Text");
        _status.Text = $"الخطوة {_steps.IndexOf(step) + 1} من {_steps.Count} • التعديلات بانتظار الموافقة";
    }

    private bool Review()
    {
        foreach (var step in _steps)
        {
            var issue = ActionDraft.Check(step, _d, _table);
            foreach (var p in ActionParams.For(step.Type))
            {
                if (issue != null || step.P(p.Key) is not { } raw) continue;
                if (p.Kind == ParamKind.Expression && (raw.StartsWith('=') || p.Key == "Expression") &&
                    !ExpressionParser.TryParse(raw, out _, out var why)) issue = $"{p.Label}: {why}";
            }
            if (issue == null) continue;
            Kit.Select(_list, x => x == step);
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Danger");
            _status.Text = $"الخطوة {_steps.IndexOf(step) + 1} — {issue}";
            return false;
        }
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Success");
        _status.Text = $"اكتمل فحص إعدادات {_steps.Count} خطوة دون تنفيذ.";
        return true;
    }

    private void Insert(params ActionStep[] steps)
    {
        var at = Current is { } cur ? _steps.IndexOf(cur) + 1 : _steps.Count;
        _steps.InsertRange(at, steps);
        Rebuild(steps[0]);
    }

    private void Templates()
    {
        var options = new[] { "فتح نموذج جديد ثم تحديث الشاشة", "فتح السجل المحدد ثم تحديث الشاشة", "تأكيد ثم حفظ النموذج ثم تحديث الشاشة", "تأكيد ثم أرشفة السجل ثم تحديث الشاشة" };
        var chosen = Ui.Choose("قوالب الإجراءات", "تُضاف الخطوات بعد الإجراء المحدد دون تنفيذها.", options);
        if (chosen == null) return;
        ActionStep Step(ActionType type, string? message = null)
        {
            var step = new ActionStep { Type = type };
            if (message != null) step.Params["Message"] = message;
            return step;
        }
        var refresh = Step(ActionType.Refresh);
        switch (Array.IndexOf(options, chosen))
        {
            case 0: Insert(Step(ActionType.OpenForm), refresh); break;
            case 1: Insert(Step(ActionType.OpenRecord), refresh); break;
            case 2: Insert(Step(ActionType.Confirm, "هل تريد حفظ النموذج؟"), Step(ActionType.Save), refresh); break;
            case 3: Insert(Step(ActionType.Confirm, "هل تريد أرشفة السجل المحدد؟"), Step(ActionType.Archive), refresh); break;
        }
    }

    private static ActionPick? PickAction(List<ActionPick> actions)
    {
        var dlg = new FormDialog("إضافة إجراء", 580, "إضافة");
        var input = dlg.Add("ابحث باسم الإجراء أو وظيفته", new TextBox());
        Hint.SetText(input, "مثال: اضافة سجل، نموذج، تحديث…");
        var groups = new[] { "الكل" }.Concat(actions.Select(a => a.Group).Distinct()).ToList();
        var group = dlg.Add("الفئة", new ComboBox { ItemsSource = groups, SelectedIndex = 0 });
        var summary = Ui.Text("", 12, muted: true, wrap: true);
        var list = new ListBox { Height = 260 };
        var hint = Ui.Text("", 13, wrap: true);
        dlg.AddElement(summary); dlg.AddElement(list); dlg.AddElement(hint);
        ActionPick? Selected() => (list.SelectedItem as ListBoxItem)?.Tag as ActionPick;
        void Filter()
        {
            var keys = CaptionSearch.Key(input.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            list.Items.Clear();
            foreach (var option in actions.OrderByDescending(a => keys.All(k => CaptionSearch.Matches(a.Label, k))))
            {
                if (group.SelectedIndex > 0 && option.Group != (string)group.SelectedItem) continue;
                var text = $"{option.Label}  ·  {option.Group}";
                var haystack = CaptionSearch.Key($"{text} {option.Type} {Help(option.Type)}");
                if (keys.All(k => haystack.Contains(k, StringComparison.OrdinalIgnoreCase))) list.Items.Add(Kit.Item(text, option));
            }
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            dlg.OkButton.IsEnabled = list.Items.Count > 0;
            summary.Text = list.Items.Count == 0 ? "لا توجد نتائج. غيّر الفئة أو كلمة البحث." : $"عدد النتائج: {list.Items.Count}";
        }
        list.SelectionChanged += (_, _) => hint.Text = Selected() is { } pick ? Help(pick.Type) ??
            string.Join(" • ", ActionParams.For(pick.Type).Select(x => x.Label).Take(3)) : "";
        group.SelectionChanged += (_, _) => Filter();
        input.TextChanged += (_, _) => Filter();
        input.PreviewKeyDown += (_, e) => { if (e.Key == Key.Down && list.SelectedItem is ListBoxItem item) { item.Focus(); e.Handled = true; } };
        list.MouseDoubleClick += (_, e) => { if (e.OriginalSource is DependencyObject el && ItemsControl.ContainerFromElement(list, el) is ListBoxItem) dlg.DialogResult = true; };
        dlg.Loaded += (_, _) => input.Focus();
        Filter();
        return dlg.ShowDialog() == true ? Selected() : null;
    }

    private string DefaultLabel(ParamSpec p, ActionStep step, TableDef? table) => p.Kind switch
    {
        ParamKind.Table when _table != null => $"جدول السياق — {_table}",
        ParamKind.Table when _d.Tables.Count == 0 => "لا توجد جداول في التصميم",
        ParamKind.Table => "اختر جدولاً أو استخدم سياق التشغيل",
        ParamKind.Form when !ActionDraft.Forms(_d, table).Any() && step.Type is ActionType.Add or ActionType.Edit => "لا توجد نماذج مطابقة — عملية مباشرة",
        ParamKind.Form when !ActionDraft.Forms(_d, table).Any() => "لا توجد نماذج مطابقة",
        ParamKind.Form when step.Type is ActionType.Add or ActionType.Edit => "بدون نموذج — عملية مباشرة",
        ParamKind.Form => "أول نموذج للجدول",
        ParamKind.Field when table == null => "حدّد الجدول أولاً",
        ParamKind.Field => "اختر الحقل",
        ParamKind.Component => "كل العناصر",
        ParamKind.Choice when p.Key == "Mode" => "سجل جديد (افتراضي)",
        _ => "— افتراضي —"
    };

    private static ComboBox OptionsBox(List<ActionOption> options, string? selected, string label)
    {
        var box = new ComboBox { ItemsSource = options, DisplayMemberPath = nameof(ActionOption.Label),
            SelectedIndex = Math.Max(0, options.FindIndex(o => o.Id == selected)), IsTextSearchEnabled = true };
        TextSearch.SetTextPath(box, nameof(ActionOption.Label));
        AutomationProperties.SetName(box, label);
        return box;
    }

    private static FrameworkElement Searchable(ComboBox box, List<ActionOption> options, string label)
    {
        if (options.Count <= 7) return box;
        var row = new DockPanel();
        var search = Ui.Btn("بحث", () =>
        {
            if (Ui.Choose("بحث في الخيارات", label, options, x => x.Label) is { } chosen) box.SelectedItem = chosen;
        });
        DockPanel.SetDock(search, Dock.Right);
        row.Children.Add(search); row.Children.Add(box);
        return row;
    }

    private static readonly JsonSerializerOptions ValueFormat = new() { WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.BasicLatin, System.Text.Unicode.UnicodeRanges.Arabic) };

    private FrameworkElement ValuesEditor(TextBox raw, TableDef? table)
    {
        var panel = new StackPanel();
        var rows = new StackPanel();
        var advanced = new Expander { Header = "تحرير JSON المتقدّم", Content = raw };
        var add = Ui.Btn("＋ ربط حقل", () => EditMapping(null));
        void Store(Dictionary<string,string> values) => raw.Text = values.Count == 0 ? "" : JsonSerializer.Serialize(values, ValueFormat);
        void EditMapping(string? key)
        {
            if (table == null || ActionDraft.ReadValues(raw.Text, out var values) != null) return;
            var fields = table.OrderedFields.Where(ActionDraft.Writable)
                .Where(f => !values.ContainsKey(f.Name) || string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase))
                .Select(f => new ActionOption(f.Name, $"{f} · {FieldTypeInfo.ArabicNames[f.Type]} ({f.Name})")).ToList();
            if (fields.Count == 0) { Ui.Info("لا توجد حقول قابلة للربط. راجع الحقول المرتبطة أو تعريف الجدول."); return; }
            var dlg = new FormDialog("ربط قيمة بحقل", 550, "تطبيق");
            var box = OptionsBox(fields, key == null ? null : table.Field(key)?.Name, "حقل الوجهة");
            dlg.Add("حقل الوجهة", Searchable(box, fields, "حقل الوجهة"));
            var value = dlg.Add("قيمة ثابتة أو تعبير يبدأ بعلامة =", new TextBox { Text = key == null ? "" : values[key] });
            Hint.SetText(value, "مثال: جديد أو =[Qty]*[Price]");
            var source = (_table?.OrderedFields ?? []).Where(f => f.Type != FieldType.Secret).Select(f => new ActionOption(f.Name, f.ToString())).ToList();
            source.Add(new("$recordId", "رقم السجل الحالي")); source.Add(new("$selectedCount", "عدد السجلات المحددة"));
            dlg.AddElement(Ui.Btn("إدراج حقل من السياق", () =>
            {
                if (Ui.Choose("مصدر القيمة", "الحقول والمتغيرات", source, o => o.Label) is not { } selected) return;
                var text = $"[{selected.Id}]";
                value.SelectedText = (value.Text.Length == 0 ? "=" : "") + text;
                value.Focus(); value.CaretIndex = value.SelectionStart + value.SelectionLength;
            }));
            dlg.Validate = () => value.Text.StartsWith('=') && !ExpressionParser.TryParse(value.Text[1..], out _, out var why) ? why : null;
            dlg.Loaded += (_, _) => { value.Focus(); value.CaretIndex = value.Text.Length; };
            if (dlg.ShowDialog() != true || box.SelectedItem is not ActionOption { Id: { } field }) return;
            if (key != null) values.Remove(key);
            values[field] = value.Text;
            Store(values);
        }
        void Render()
        {
            rows.Children.Clear();
            var error = ActionDraft.ReadValues(raw.Text, out var values);
            add.IsEnabled = error == null && table != null;
            if (error != null) { rows.Children.Add(Ui.Text(error, wrap: true).WithResource(TextBlock.ForegroundProperty, "Hh.Danger")); advanced.IsExpanded = true; return; }
            if (table == null) rows.Children.Add(Ui.Text("اختر الجدول لربط الحقول بصرياً.", 12, muted: true));
            foreach (var (key, value) in values)
            {
                var field = table?.Field(key);
                var row = new DockPanel();
                var buttons = Ui.Row(Ui.Btn("تعديل", () => EditMapping(key)), Ui.Btn("إزالة", () => { values.Remove(key); Store(values); }));
                DockPanel.SetDock(buttons, Dock.Right); row.Children.Add(buttons);
                var display = field?.Type == FieldType.Secret ? "••••" : value;
                row.Children.Add(Ui.Text($"{field?.ToString() ?? key} ← {display}", 13, wrap: true));
                rows.Children.Add(row);
            }
        }
        raw.TextChanged += (_, _) => Render();
        panel.Children.Add(rows); panel.Children.Add(add); panel.Children.Add(advanced); Render();
        return panel;
    }
}
