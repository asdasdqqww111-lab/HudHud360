using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

/// <summary>Data designer: tables (real SQLite tables), 30 field types with settings and validation, relations
/// (1:1, 1:N, N:M via junction, self), indexes, impact analysis before deletion and one-click scaffolding.</summary>
public sealed partial class DataDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _tables;
    private readonly ListBox _fields = new() { MinHeight = 200 };
    private readonly StackPanel _tableProps = new();
    private readonly StackPanel _inspector = new();
    private readonly StackPanel _relations = new();
    private readonly StackPanel _indexes = new();
    private string? _tableId, _fieldId;
    public string Title => "البيانات"; public string Icon => "database";
    public FrameworkElement View { get; }

    public DataDesigner(StudioWindow w)
    {
        _w = w;
        var (tablesPanel, tables) = Kit.ListWithTools("الجداول",
            ("نسخ البنية", CopyTable, "نسخ الحقول والفهارس دون السجلات أو ربط العلاقات الأصلية"),
            ("قاموس البيانات", ExportDictionary, "تصدير توثيق المخطط دون قيم السجلات"),
            ("＋ جدول", AddTable, "إضافة جدول جديد"),
            ("🗑", DeleteTable, "حذف الجدول (يُحتفظ ببياناته في جدول متقاعد)"),
            ("⚡ توليد الواجهات", Scaffold, "توليد نموذج وشاشة قائمة وتقرير وعنصر تنقل لهذا الجدول"));
        _tables = tables;
        _tables.SelectionChanged += (_, _) => { if (_tables.SelectedItem is ListBoxItem { Tag: string id }) { _tableId = id; _fieldId = null; BuildTable(); } };

        var fieldTools = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        foreach (var (t, a, tip) in new (string, Action, string)[] {
            ("مكتبة الحقول", Library, "قوالب متخصصة مع البحث والتصنيف"), ("＋ حقل", AddField, "إضافة حقل"), ("🗑 حذف الحقل", DeleteField, "حذف الحقل (يُعاد تسمية العمود ويُحتفظ ببياناته)"),
            ("▲", () => MoveField(-1), "تحريك لأعلى"), ("▼", () => MoveField(1), "تحريك لأسفل"), ("⧉ تكرار", DuplicateField, "نسخ الحقل") })
        { var b = Ui.Btn(t, a, tooltip: tip); b.Margin = new Thickness(0, 0, 4, 4); fieldTools.Children.Add(b); }
        _fields.SelectionChanged += (_, _) => { if (_fields.SelectedItem is ListBoxItem { Tag: string id }) { _fieldId = id; BuildInspector(); } };

        var tabs = new TabControl();
        var fieldsTab = new DockPanel();
        var top = new StackPanel { Children = { _tableProps, Ui.Text("الحقول", 15, bold: true), fieldTools, Kit.FindIn(_fields, "الحقول") } };
        DockPanel.SetDock(top, Dock.Top);
        fieldsTab.Children.Add(top); fieldsTab.Children.Add(_fields);
        tabs.Items.Add(new TabItem { Header = "الحقول", Content = fieldsTab });
        tabs.Items.Add(new TabItem { Header = "العلاقات", Content = Kit.Scroll(_relations) });
        tabs.Items.Add(new TabItem { Header = "الفهارس", Content = Kit.Scroll(_indexes) });
        View = Kit.ThreePane("data", "الجداول", "خصائص الحقل", Kit.Panel(tablesPanel), Kit.Panel(tabs), Kit.Panel(Kit.Scroll(_inspector)), 240, 360);
    }

    private TableDef? Table => _w.Design.Table(_tableId);
    private FieldDef? Field => Table?.Fields.FirstOrDefault(f => f.Id == _fieldId);

    public void Reload()
    {
        _tables.Items.Clear();
        foreach (var t in _w.Design.Tables.OrderBy(t => t.IsJunction))
            _tables.Items.Add(Kit.Item($"{t.Icon ?? (t.IsJunction ? "⇄" : "▦")}  {t.DisplayName}", t.Id, $"{t.Name} — {t.Fields.Count} حقل"));
        Kit.Select(_tables, o => (string?)o == _tableId);
        if (_tables.Items.Count == 0) { _tableId = null; BuildTable(); }
    }

    // ------------------------------------------------------------ tables
    private void AddTable()
    {
        var name = Kit.Ask("جدول جديد", "اسم الجدول (مثال: العملاء):");
        if (string.IsNullOrWhiteSpace(name)) return;
        TableDef? t = null;
        _w.Change("إضافة جدول " + name, () => t = DesignOps.AddTable(_w.Design, name));
        _tableId = t!.Id;
        Reload();
    }

    public void Open(string id) { _tableId=id; _fieldId=null; Reload(); }

    private void CopyTable()
    {
        if(Table is not {} t) { Ui.Info("اختر جدولاً أولاً."); return; }
        var name=Kit.Ask("نسخ البنية","عنوان الجدول الجديد دون نسخ البيانات:",t+" — نسخة");
        if(string.IsNullOrWhiteSpace(name)) return;
        _w.Change("نسخ بنية جدول",()=>_tableId=StudioData.CopyTable(_w.Design,t,name).Id);
        _fieldId=null; Reload();
    }
    private void ExportDictionary()
    {
        var path=Ui.SaveFile("Text (*.txt)|*.txt","قاموس البيانات.txt");
        if(path!=null) System.IO.File.WriteAllText(path,StudioData.Dictionary(_w.Design),new System.Text.UTF8Encoding(true));
    }
    private bool Referenced(TableDef table,FieldDef? field=null)
    {
        var uses=StudioData.SourceUses(_w.Design,table,field).Distinct().ToList();
        if(uses.Count==0) return false;
        Ui.Info("عالج هذه الارتباطات قبل الحذف:\n"+string.Join("\n",uses)); return true;
    }
    private void DeleteTable()
    {
        if (Table is not { } t) return;
        if (Referenced(t)) return;
        var usages = DesignOps.TableUsages(_w.Design, t);
        var msg = $"حذف الجدول «{t.DisplayName}» من التصميم؟\n\nلن تُحذف البيانات فعلياً: سيُعاد تسمية الجدول في قاعدة البيانات ويُحتفظ به.";
        if (usages.Count > 0) msg += "\n\nالجدول مستخدم في:\n• " + string.Join("\n• ", usages.Take(15)) + "\nسيتم إزالة هذه المراجع أيضاً.";
        if (!Ui.Confirm(msg, "حذف جدول", danger: true, yes: "حذف")) return;
        _w.Change("حذف جدول " + t.DisplayName, () => DesignOps.RemoveTable(_w.Design, t));
        _tableId = null;
        Reload();
    }

    private void Scaffold()
    {
        if (Table is not { } t) return;
        if (!Ui.Confirm($"توليد نموذج إدخال وشاشة قائمة وتقرير وعنصر تنقل للجدول «{t.DisplayName}»؟")) return;
        _w.Change("توليد واجهات " + t.DisplayName, () => DesignOps.Scaffold(_w.Design, t));
        Ui.Info("تم التوليد. يمكنك تعديلها من أقسام الشاشات والنماذج والتقارير والتنقل، ثم احفظ لتطبيقها.");
    }

    private void BuildTable()
    {
        _tableProps.Children.Clear(); _fields.Items.Clear(); _relations.Children.Clear(); _indexes.Children.Clear();
        if (Table is not { } t)
        {
            _tableProps.Children.Add(Ui.Text(_w.Design.Tables.Count == 0 ? "لا توجد جداول بعد. ابدأ بإضافة جدول." : "اختر جدولاً.", 13, muted: true, wrap: true));
            BuildInspector();
            return;
        }
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition()); head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) }); head.ColumnDefinitions.Add(new ColumnDefinition());
        var dn = Kit.Row("اسم الجدول", Kit.Text(_w, "اسم الجدول", () => t.DisplayName, v => t.DisplayName = string.IsNullOrWhiteSpace(v) ? t.DisplayName : v!.Trim(), after: Reload));
        var iconButton = new Button { Width = 40, Height = 40, MinWidth = 40, MinHeight = 40, ToolTip = "أيقونة الجدول — نقرة للاختيار التالي، نقرة مزدوجة للحقل النصي" };
        AutomationProperties.SetName(iconButton, "أيقونة الجدول");
        void SetIconButton()
        {
            iconButton.Content = new TextBlock { Text = string.IsNullOrWhiteSpace(t.Icon) ? "▦" : t.Icon, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        SetIconButton();
        iconButton.Click += (_, _) =>
        {
            string[] glyphs = ["▦", "🗄", "📦", "📄", "🔗", "🔢", "📑", "🔔", "⚖", "🛠", "📥", "🧾", "🌐"];
            var idx = Array.IndexOf(glyphs, t.Icon);
            var next = glyphs[(idx + 1) % glyphs.Length];
            _w.Change("أيقونة الجدول", () => t.Icon = next);
            SetIconButton();
        };
        iconButton.MouseDoubleClick += (_, _) =>
        {
            var text = Kit.Text(_w, "أيقونة الجدول", () => t.Icon, v => t.Icon = v, after: Reload);
            var dlg = new HhWindow("أيقونة الجدول", 360, 170, true) { SizeToContent = SizeToContent.Height };
            var ok = Ui.Btn("موافق", () => dlg.Close(), "Hud.Btn.Primary");
            dlg.Content = Ui.Col(new StackPanel { Margin = new Thickness(16), Children = { text } }, Ui.Row(ok));
            dlg.ShowDialog();
            SetIconButton();
        };
        var icon = Kit.Row("أيقونة", iconButton);
        var disp = Kit.Row("حقل العرض", Kit.Combo(_w, "حقل العرض", Kit.Fields(t), () => t.DisplayFieldId, v => t.DisplayFieldId = v), "يُستخدم لعرض السجل في الحقول المرتبطة");
        Grid.SetColumn(icon, 1); Grid.SetColumn(disp, 2);
        head.Children.Add(dn); head.Children.Add(icon); head.Children.Add(disp);
        _tableProps.Children.Add(head);
        var physical = Ui.Text($"الاسم الداخلي في قاعدة البيانات: {HudHudFormatService.Isolate(t.Name)}" + (t.IsJunction ? "  | جدول وسيط لعلاقة متعدد-متعدد" : ""), 11, muted: true);
        physical.FlowDirection = FlowDirection.RightToLeft;
        _tableProps.Children.Add(physical);
        _tableProps.Children.Add(Kit.Row("وصف", Kit.Text(_w, "وصف الجدول", () => t.Description, v => t.Description = v)));
        _tableProps.Children.Add(ProjectionPicker.Editor(_w, "عملية تحقق قبل حفظ السجل", t.BeforeSaveValidation,
            ProjectionPicker.Fields(t), v => t.BeforeSaveValidation = v, BuildTable, validation: true));

        foreach (var f in t.OrderedFields)
        {
            var flags = (f.Required ? " • مطلوب" : "") + (f.Unique ? " • فريد" : "") + (f.Id == t.DisplayFieldId ? " • حقل العرض" : "");
            var rel = f.Type == FieldType.Relation && _w.Design.Table(f.Settings.RelationTableId) is { } rt ? $" → {rt.DisplayName}" : "";
            _fields.Items.Add(Kit.Item($"{f.DisplayName}   ({FieldTypeInfo.ArabicNames[f.Type]}{rel}){flags}", f.Id, f.Name));
        }
        Kit.Select(_fields, o => (string?)o == _fieldId);
        BuildRelations(t); BuildIndexes(t);
        if (_fields.Items.Count == 0) BuildInspector();
    }

    // ------------------------------------------------------------ fields
    private void AddField()
    {
        if (Table is not { } t) return;
        var d = new FormDialog("حقل جديد", 460);
        var name = d.Add("اسم الحقل", new TextBox());
        var type = d.Add("النوع", new ComboBox { ItemsSource = Enum.GetValues<FieldType>().Select(x => new KeyValuePair<FieldType, string>(x, FieldTypeInfo.ArabicNames[x])).ToList(), DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = 0 });
        var req = d.Add("", new CheckBox { Content = "حقل مطلوب" });
        d.Validate = () => string.IsNullOrWhiteSpace(name.Text) ? "اسم الحقل مطلوب." : null;
        if (d.ShowDialog() != true) return;
        var ft = (FieldType)type.SelectedValue;
        FieldDef? f = null;
        _w.Change("إضافة حقل " + name.Text, () =>
        {
            f = DesignOps.AddField(_w.Design, t, name.Text, ft, req.IsChecked == true);
            if (ft == FieldType.Relation) f.Settings.RelationTableId = _w.Design.Tables.FirstOrDefault(x => x.Id != t.Id && !x.IsJunction)?.Id ?? t.Id;
        });
        _fieldId = f!.Id;
        BuildTable();
        if (ft == FieldType.Relation) Ui.Info("حقل الربط يحتاج تحديد الجدول المرتبط من لوحة الخصائص. لعلاقات كاملة (مع سلوك الحذف) استخدم تبويب «العلاقات».");
    }

    private void DeleteField()
    {
        if (Table is not { } t || Field is not { } f) return;
        if (Referenced(t,f)) return;
        var uses = DesignOps.FieldUsages(_w.Design, t, f);
        var msg = $"حذف الحقل «{f.DisplayName}»؟\nلن تُفقد البيانات: يُعاد تسمية العمود إلى عمود متقاعد ويبقى في قاعدة البيانات.";
        if (uses.Count > 0) msg += "\n\nالحقل مستخدم في:\n• " + string.Join("\n• ", uses.Take(15));
        if (!Ui.Confirm(msg, "حذف حقل", danger: true, yes: "حذف")) return;
        _w.Change("حذف حقل " + f.DisplayName, () =>
        {
            t.Fields.Remove(f);
            if (t.DisplayFieldId == f.Id) t.DisplayFieldId = t.OrderedFields.FirstOrDefault(x => FieldTypeInfo.IsTextual(x.Type))?.Id;
            foreach (var ix in t.Indexes) ix.FieldIds.Remove(f.Id);
            t.Indexes.RemoveAll(ix => ix.FieldIds.Count == 0);
            if (f.Settings.RelationId is { } rid && _w.Design.Relations.FirstOrDefault(r => r.Id == rid && r.ForeignKeyFieldId == f.Id) is { } rel) _w.Design.Relations.Remove(rel);
        });
        _fieldId = null;
        BuildTable();
    }

    private void MoveField(int delta)
    {
        if (Table is not { } t || Field is not { } f) return;
        _w.Change("ترتيب الحقول", () =>
        {
            var list = t.OrderedFields.ToList();
            Kit.Move(list, f, delta);
            for (var i = 0; i < list.Count; i++) list[i].Order = i;
        });
        BuildTable();
    }

    private void DuplicateField()
    {
        if (Table is not { } t || Field is not { } f) return;
        FieldDef? copy = null;
        _w.Change("تكرار حقل", () =>
        {
            copy = Json.DeepClone(f);
            copy.Id = Domain.Ids.New();
            copy.DisplayName = f.DisplayName + " (نسخة)";
            copy.Name = Identifiers.Suggest(f.Name + "Copy", t.Fields.Select(x => x.Name), "Field");
            copy.Unique = false; copy.Order = t.Fields.Max(x => x.Order) + 1;
            copy.Settings.RelationId = null;
            t.Fields.Add(copy);
        });
        _fieldId = copy!.Id;
        BuildTable();
    }

    private void BuildInspector()
    {
        _inspector.Children.Clear();
        if (Table is not { } t || Field is not { } f) { _inspector.Children.Add(Ui.Text("اختر حقلاً لعرض خصائصه.", 13, muted: true)); return; }
        var s = f.Settings;
        void Refresh() { BuildTable(); }
        _inspector.Children.Add(Ui.Text("خصائص الحقل", 15, bold: true));
        _inspector.Children.Add(Kit.Row("الاسم الظاهر", Kit.Text(_w, "اسم الحقل", () => f.DisplayName, v => f.DisplayName = string.IsNullOrWhiteSpace(v) ? f.DisplayName : v!.Trim(), after: Refresh)));
        var internalName = Kit.Text(_w, "الاسم الداخلي", () => f.Name, v =>
        {
            if (v is null || !Identifiers.IsValid(v)) throw new HudHudException(ErrorCategory.Validation, "الاسم الداخلي يجب أن يبدأ بحرف إنجليزي ويحتوي حروفاً إنجليزية وأرقاماً و _ فقط.");
            if (t.Fields.Any(x => x != f && string.Equals(x.Name, v, StringComparison.OrdinalIgnoreCase)) || SystemColumns.All.Contains(v, StringComparer.OrdinalIgnoreCase)) throw new HudHudException(ErrorCategory.Validation, "الاسم الداخلي مستخدم.");
            f.Name = v;
        }, ltr: true);
        _inspector.Children.Add(Kit.Row("الاسم الداخلي (عمود قاعدة البيانات)", internalName, "تغييره يُعيد تسمية العمود مع الاحتفاظ بالبيانات."));
        FieldUsage(f);
        _inspector.Children.Add(Kit.Row("النوع", Kit.Combo(_w, "نوع الحقل", Kit.EnumItems<FieldType>(x => FieldTypeInfo.ArabicNames[x]), () => f.Type, v => { if (s.RelationId!=null) throw new HudHudException(ErrorCategory.Validation,"عدّل العلاقة من استوديو العلاقات أولاً."); f.Type = v; s.PresetNumber=null; s.DisplayUnit=null; DesignOps.ApplyTypeDefaults(f); }, after: () => { Refresh(); BuildInspector(); }),
            "تغيير النوع لحقل يحتوي بيانات يُنشئ عموداً جديداً ويحوّل القيم الممكنة، ويُحتفظ بالعمود القديم."));
        _inspector.Children.Add(Kit.Row("الوصف / التلميح", Kit.Text(_w, "وصف الحقل", () => s.HelpText, v => s.HelpText = v)));
        _inspector.Children.Add(Kit.Check(_w, "مطلوب", () => f.Required, v => f.Required = v, Refresh));
        _inspector.Children.Add(Kit.Check(_w, "قيمة فريدة (لا تتكرر)", () => f.Unique, v => f.Unique = v, Refresh));
        _inspector.Children.Add(Kit.Check(_w, "مفهرس (بحث وفرز أسرع)", () => f.Indexed, v => f.Indexed = v));
        _inspector.Children.Add(Kit.Check(_w, "للقراءة فقط", () => f.ReadOnly, v => f.ReadOnly = v));
        _inspector.Children.Add(Kit.Check(_w, "مخفي في القوائم", () => f.HiddenInLists, v => f.HiddenInLists = v));
        if (f.Type is not (FieldType.AutoNumber or FieldType.Formula or FieldType.Calculated or FieldType.Signature or FieldType.Image or FieldType.File))
            _inspector.Children.Add(Kit.Row("القيمة الافتراضية", Kit.Text(_w, "القيمة الافتراضية", () => f.DefaultValue, v => f.DefaultValue = v), "قيمة ثابتة أو تعبير يبدأ بـ = مثل =Today() أو =UserName()"));
        if (f.BeforeSaveCalculation != null || !f.ReadOnly && Engines.Operations.ComplexOperationsEngine.ProjectionField(f) && f.Type is not (FieldType.AutoNumber or FieldType.Calculated))
            _inspector.Children.Add(ProjectionPicker.Editor(_w, "حساب قيمة الحقل قبل الحفظ", f.BeforeSaveCalculation,
                ProjectionPicker.Fields(t), v => f.BeforeSaveCalculation = v, BuildInspector));
        _inspector.Children.Add(Kit.Row("نص إرشادي داخل الحقل", Kit.Text(_w, "النص الإرشادي", () => s.Placeholder, v => s.Placeholder = v)));

        var sec = new StackPanel();
        void Num(string label, Func<double?> g, Action<double?> st) => sec.Children.Add(Kit.Row(label, Kit.Number(_w, label, g, st)));
        switch (f.Type)
        {
            case FieldType.ShortText or FieldType.LongText or FieldType.Email or FieldType.Phone or FieldType.Url or FieldType.Secret:
                Num("الحد الأدنى للطول", () => s.MinLength, v => s.MinLength = (int?)v);
                Num("الحد الأقصى للطول", () => s.MaxLength, v => s.MaxLength = (int?)v);
                sec.Children.Add(Kit.Row("نمط تحقق (Regex)", Kit.Text(_w, "نمط التحقق", () => s.RegexPattern, v =>
                {
                    if (v is not null) _ = new System.Text.RegularExpressions.Regex(v, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(200));
                    s.RegexPattern = v;
                }, ltr: true)));
                break;
            case FieldType.Integer or FieldType.Decimal or FieldType.Money or FieldType.Percent or FieldType.Duration:
                Num("الحد الأدنى", () => s.Min, v => s.Min = v);
                Num("الحد الأقصى", () => s.Max, v => s.Max = v);
                if (f.Type != FieldType.Integer) Num("المنازل العشرية", () => s.Decimals, v => s.Decimals = v is null ? null : (int)Math.Clamp(v.Value, 0, 8));
                if(f.Type is FieldType.Integer or FieldType.Decimal) sec.Children.Add(Kit.Row("وحدة العرض",Kit.Text(_w,"وحدة العرض",()=>s.DisplayUnit,v=>s.DisplayUnit=v)));
                if (f.Type == FieldType.Money) sec.Children.Add(Kit.Row("رمز العملة", Kit.Text(_w, "رمز العملة", () => s.CurrencySymbol, v => s.CurrencySymbol = v)));
                break;
            case FieldType.Rating: Num("أقصى تقييم", () => s.RatingMax, v => s.RatingMax = (int)Math.Clamp(v ?? 5, 1, 10)); break;
            case FieldType.SingleChoice or FieldType.MultiChoice:
                sec.Children.Add(Kit.Row("الخيارات (خيار في كل سطر)", Kit.Text(_w, "الخيارات", () => string.Join("\n", s.Choices), v =>
                    s.Choices = (v ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList(), multiline: true)));
                break;
            case FieldType.AutoNumber:
                sec.Children.Add(Kit.Row("بادئة الترقيم", Kit.Text(_w, "بادئة الترقيم", () => s.AutoNumberPrefix, v => s.AutoNumberPrefix = v)));
                Num("عدد الخانات", () => s.AutoNumberPadding, v => s.AutoNumberPadding = (int)Math.Clamp(v ?? 5, 1, 12));
                break;
            case FieldType.Image or FieldType.File:
                sec.Children.Add(Kit.Row("الامتدادات المسموحة (مفصولة بفواصل)", Kit.Text(_w, "الامتدادات", () => string.Join(", ", s.AllowedExtensions), v =>
                    s.AllowedExtensions = (v ?? "").Split([',', '،', ' '], StringSplitOptions.RemoveEmptyEntries).Select(x => x.StartsWith('.') ? x.ToLowerInvariant() : "." + x.ToLowerInvariant()).Distinct().ToList(), ltr: true)));
                Num("الحجم الأقصى (ميجابايت)", () => s.MaxFileSizeMb, v => s.MaxFileSizeMb = v);
                break;
            case FieldType.Relation:
                if(s.RelationId!=null) sec.Children.Add(Ui.Text($"جدول العلاقة: {_w.Design.Table(s.RelationTableId)}",12));
                else sec.Children.Add(Kit.Row("الجدول المرتبط", Kit.Combo(_w, "الجدول المرتبط", Kit.Tables(_w, false), () => s.RelationTableId, v => { s.RelationTableId = v; s.RelationDisplayFieldId = null; }, after: () => { Refresh(); BuildInspector(); })));
                sec.Children.Add(Kit.Row("حقل العرض من الجدول المرتبط", Kit.Combo(_w, "حقل العرض المرتبط", Kit.Fields(_w.Design.Table(s.RelationTableId)), () => s.RelationDisplayFieldId, v => s.RelationDisplayFieldId = v)));
                break;
            case FieldType.Formula or FieldType.Calculated:
                sec.Children.Add(Kit.Row("التعبير", Kit.Text(_w, "تعبير الحقل", () => s.Expression, v =>
                {
                    if (v is not null) Core.Expressions.ExpressionParser.Parse(v.TrimStart('='));
                    s.Expression = v;
                }, multiline: true, ltr: true), f.Type == FieldType.Formula ? "يُحسب عند العرض ولا يُخزّن. مثال: [Price] * [Qty]" : "يُحسب عند الحفظ ويُخزّن. مثال: Round([Total] * 0.15, 2)"));
                Num("المنازل العشرية", () => s.Decimals, v => s.Decimals = (int?)v);
                break;
            case FieldType.Date or FieldType.DateTime or FieldType.Time:
                sec.Children.Add(Kit.Row("التنسيق", Kit.Text(_w, "تنسيق التاريخ", () => s.Format, v => s.Format = v, ltr: true), "مثال: yyyy/MM/dd"));
                break;
        }
        sec.Children.Add(Kit.Row("تحقق مخصص (تعبير يجب أن يكون صحيحاً)", Kit.Text(_w, "التحقق المخصص", () => s.ValidationExpression, v =>
        {
            if (v is not null) Core.Expressions.ExpressionParser.Parse(v.TrimStart('='));
            s.ValidationExpression = v;
        }, ltr: true), "مثال: [EndDate] >= [StartDate]"));
        sec.Children.Add(Kit.Row("رسالة خطأ التحقق", Kit.Text(_w, "رسالة التحقق", () => s.ValidationMessage, v => s.ValidationMessage = v)));
        _inspector.Children.Add(new Expander { Header = "الإعدادات والتحقق", IsExpanded = true, Content = sec, Margin = new Thickness(0, 8, 0, 0) });
    }

    // ------------------------------------------------------------ relations
    private static string RelName(RelationType t) => t switch { RelationType.OneToOne => "واحد إلى واحد", RelationType.OneToMany => "واحد إلى متعدد", _ => "متعدد إلى متعدد" };
    private static string ActName(ReferentialAction a) => a switch { ReferentialAction.Cascade => "حذف تتابعي", ReferentialAction.SetNull => "تفريغ الربط", ReferentialAction.NoAction => "بدون إجراء", _ => "منع الحذف" };

    private void BuildRelations(TableDef t)
    {
        _relations.Children.Add(Ui.Text("علاقات هذا الجدول", 15, bold: true));
        _relations.Children.Add(Ui.Btn("＋ علاقة جديدة", () => AddRelation(t), "Hh.PrimaryButton"));
        var rels = _w.Design.Relations.Where(r => r.FromTableId == t.Id || r.ToTableId == t.Id || r.JunctionTableId == t.Id).ToList();
        if (rels.Count == 0) _relations.Children.Add(Ui.Text("لا توجد علاقات.", 12, muted: true));
        foreach (var r in rels)
        {
            var from = _w.Design.Table(r.FromTableId)?.DisplayName ?? "؟"; var to = _w.Design.Table(r.ToTableId)?.DisplayName ?? "؟";
            var card = new StackPanel();
            card.Children.Add(Ui.Text($"{r.DisplayName}", 13, bold: true));
            card.Children.Add(Ui.Text($"{from}  ⟵  {to}   •   {RelName(r.Type)}" + (r.FromTableId == r.ToTableId ? "  • ذاتية" : ""), 12, muted: true));
            if (r.Type != RelationType.ManyToMany)
                card.Children.Add(Kit.Row("عند حذف السجل الأب", Kit.Combo(_w, "سلوك الحذف", Kit.EnumItems<ReferentialAction>(ActName), () => r.OnDelete, v =>
                {
                    r.OnDelete = v;
                    if (v == ReferentialAction.SetNull && _w.Design.Table(r.ToTableId)?.Fields.FirstOrDefault(f => f.Id == r.ForeignKeyFieldId) is { } fk) fk.Required = false;
                })));
            card.Children.Add(Kit.Row("اسم العلاقة", Kit.Text(_w, "اسم العلاقة", () => r.DisplayName, v => r.DisplayName = v ?? r.DisplayName)));
            var rr = r;
            card.Children.Add(Ui.Btn("حذف العلاقة", () =>
            {
                var keep = Ui.Confirm("حذف العلاقة. هل تريد الإبقاء على حقل الربط وبياناته؟\n(نعم = إبقاء الحقل كرقم، لا = إزالة الحقل من التصميم مع الاحتفاظ بالبيانات في عمود متقاعد)", "حذف علاقة", yes: "إبقاء الحقل", no: "إزالة الحقل");
                _w.Change("حذف علاقة", () => DesignOps.RemoveRelation(_w.Design, rr, !keep));
                Reload();
            }, "Hh.DangerButton"));
            _relations.Children.Add(Kit.Panel(card));
        }
    }

    private void AddRelation(TableDef t)
    {
        var d = new FormDialog("علاقة جديدة", 520);
        var parent = d.Add("الجدول الأب (الطرف «واحد»)", new ComboBox { ItemsSource = _w.Design.Tables.Where(x => !x.IsJunction).ToList(), SelectedItem = t });
        var child = d.Add("الجدول الابن (الطرف «متعدد»)", new ComboBox { ItemsSource = _w.Design.Tables.Where(x => !x.IsJunction).ToList() });
        var type = d.Add("نوع العلاقة", new ComboBox { ItemsSource = Enum.GetValues<RelationType>().Select(x => new KeyValuePair<RelationType, string>(x, RelName(x))).ToList(), DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = 1 });
        var del = d.Add("عند حذف الأب", new ComboBox { ItemsSource = Enum.GetValues<ReferentialAction>().Select(x => new KeyValuePair<ReferentialAction, string>(x, ActName(x))).ToList(), DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = 0 });
        d.Add("", Ui.Text("لعلاقة ذاتية (مثل موظف ← مدير) اختر الجدول نفسه في الطرفين. علاقة متعدد-متعدد تُنشئ جدولاً وسيطاً تلقائياً.", 11, muted: true, wrap: true));
        d.Validate = () => parent.SelectedItem is null || child.SelectedItem is null ? "اختر الجدولين." : null;
        if (d.ShowDialog() != true) return;
        _w.Change("إضافة علاقة", () => DesignOps.AddRelation(_w.Design, (TableDef)parent.SelectedItem!, (TableDef)child.SelectedItem!, (RelationType)type.SelectedValue, (ReferentialAction)del.SelectedValue));
        Reload();
    }

    // ------------------------------------------------------------ indexes
    private void BuildIndexes(TableDef t)
    {
        _indexes.Children.Add(Ui.Text("الفهارس المركبة", 15, bold: true));
        _indexes.Children.Add(Ui.Text("الفهارس على حقل واحد تُضبط من خاصية «مفهرس» أو «فريد» في الحقل. هنا الفهارس على عدة حقول.", 12, muted: true, wrap: true));
        _indexes.Children.Add(Ui.Btn("＋ فهرس", () =>
        {
            var d = new FormDialog("فهرس جديد", 460);
            var list = d.Add("الحقول", new ListBox { SelectionMode = SelectionMode.Multiple, ItemsSource = t.OrderedFields.Where(f => FieldTypeInfo.HasColumn(f.Type)).ToList(), DisplayMemberPath = nameof(FieldDef.DisplayName), Height = 200 });
            var uq = d.Add("", new CheckBox { Content = "فريد (يمنع تكرار التركيبة)" });
            d.Validate = () => list.SelectedItems.Count == 0 ? "اختر حقلاً واحداً على الأقل." : null;
            if (d.ShowDialog() != true) return;
            var ids = list.SelectedItems.Cast<FieldDef>().Select(f => f.Id).ToList();
            _w.Change("إضافة فهرس", () => t.Indexes.Add(new IndexDef { Name = Identifiers.Suggest("ix_" + string.Join("_", ids.Select(i => t.Fields.First(f => f.Id == i).Name)), t.Indexes.Select(x => x.Name), "ix"), FieldIds = ids, Unique = uq.IsChecked == true }));
            BuildTable();
        }));
        foreach (var ix in t.Indexes)
        {
            var names = string.Join("، ", ix.FieldIds.Select(i => t.Fields.FirstOrDefault(f => f.Id == i)?.DisplayName ?? "؟"));
            var i = ix;
            _indexes.Children.Add(Kit.Panel(Ui.Row(Ui.Text($"{(ix.Unique ? "🔑 فريد" : "⚡ فهرس")}: {names}", 13), Ui.Btn("حذف", () => { _w.Change("حذف فهرس", () => t.Indexes.Remove(i)); BuildTable(); }))));
        }
    }
}
