using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Data;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Reporting.Layout;
using Syncfusion.UI.Xaml.Grid;

namespace HudHud360.App.ReportStudio;

/// <summary>
/// One open report: switches between the preview (default) and the designer while keeping the designer's undo history.
/// Preview, export and print always use the same LayoutResult produced by the engine from the current design.
/// </summary>
public sealed class ReportStudioPage : ContentControl
{
    private readonly ReportServices _rs;
    private readonly ConditionNode? _filter;
    private DesignerView? _designer;
    private PreviewView? _preview;
    private ReportDesignDoc _doc;

    public ReportStudioPage(ReportServices rs, ReportDesignDoc doc, bool openDesigner = false, ConditionNode? extraFilter = null)
    {
        _rs = rs; _doc = doc; _filter = extraFilter;
        if (openDesigner) ShowDesigner(doc); else ShowPreview(doc);
    }

    public bool CanDesign => _doc.Scope switch
    {
        DesignScope.Personal => ReportLibrary.CanDesignPersonal(_rs.User),
        DesignScope.System => ReportLibrary.CanManageSystem(_rs.User) || ReportLibrary.CanDesignPersonal(_rs.User),
        _ => ReportLibrary.CanManageGlobal(_rs.User) || ReportLibrary.CanDesignPersonal(_rs.User),
    };

    private void ShowPreview(ReportDesignDoc doc)
    {
        _doc = doc;
        Action<ReportDesignDoc>? back = CanDesign ? d => ShowDesigner(d) : null;
        if (_preview is null) _preview = new PreviewView(_rs, doc, back, extraFilter: _filter);
        else _preview.Reload(doc);
        Content = _preview;
    }

    private void ShowDesigner(ReportDesignDoc fromPreview)
    {
        if (!CanDesign) { Ui.Error("لا تملك صلاحية تصميم التقارير. اطلب صلاحية «تصميم تقارير شخصية» من مدير النظام."); return; }
        _designer ??= new DesignerView(_rs, _doc.Id == fromPreview.Id ? fromPreview : _doc, ShowPreview);
        Content = _designer;
    }

    public bool HasUnsavedDesign => _designer is { Dirty: true };

    /// <summary>Asks before discarding unsaved designer changes (used when the hosting tab closes).</summary>
    public bool ConfirmClose() => _designer is not { Dirty: true } || Ui.Confirm("في التصميم تعديلات غير محفوظة ستُفقد. إغلاق دون حفظ؟", "تعديلات غير محفوظة", danger: true, yes: "إغلاق");

    // ------------------------------------------------------------------ entry points
    /// <summary>
    /// Resolves the layout design for a classic report: the user's/system default design if one exists, otherwise null
    /// (the caller keeps the classic ReportView, which continues to work unchanged).
    /// </summary>
    public static ReportDesignDoc? DesignFor(ReportServices rs, ReportDef r)
    {
        try { return rs.Library.DefaultFor(rs.User, r.Id); }
        catch (Core.Common.HudHudException) { return null; }
    }

    /// <summary>Converts a classic report (after backing up its definition) and opens it in the studio.</summary>
    public static ReportDesignDoc? Migrate(ReportServices rs, ReportDef r)
    {
        if (!ReportLibrary.CanDesignPersonal(rs.User)) { Ui.Error("تحويل التقرير إلى المحرر المتقدم يتطلب صلاحية «تصميم تقارير شخصية»."); return null; }
        var personal = !ReportLibrary.CanManageSystem(rs.User);
        if (!Ui.Confirm($"سيُنشأ تصميم {(personal ? "شخصي" : "للنظام")} من التقرير «{r}».\n\n• يُحفظ تعريف التقرير الأصلي نسخةً احتياطية (مع بصمة SHA-256) قبل التحويل.\n• التقرير الكلاسيكي يبقى كما هو ويعمل كالسابق.\n\nمتابعة؟", "التحويل إلى المحرر المتقدم", yes: "تحويل")) return null;
        ReportDesignDoc? doc = null;
        Ui.Run(() => doc = rs.Library.MigrateLegacy(rs.User, r.Id, personal), "تحويل التقرير");
        return doc;
    }

    /// <summary>Creates a new design: pick a table, a domain-neutral template and the storage level, then open the designer.</summary>
    public static ReportDesignDoc? CreateNew(ReportServices rs, TableDef? table = null, bool quick = false)
    {
        if (!ReportLibrary.CanDesignPersonal(rs.User)) { Ui.Error("إنشاء التقارير يتطلب صلاحية «تصميم تقارير شخصية»."); return null; }
        var tables = rs.S.Sys.Context.Design.Tables.Where(t => !t.IsJunction && rs.User.Can(t.Id, TablePermission.View) && (rs.User.Can(t.Id, TablePermission.Print) || rs.User.Can(t.Id, TablePermission.Export))).ToList();
        if (tables.Count == 0) { Ui.Info("لا توجد جداول يمكنك طباعة بياناتها أو تصديرها."); return null; }
        table ??= tables.Count == 1 ? tables[0] : Ui.Choose("تقرير جديد", "١) اختر مصدر البيانات (الجدول):", tables, t => t.DisplayName);
        if (table is null) return null;

        string key = "administrative";
        if (!quick)
        {
            var hidden = rs.Library.HiddenTemplates();
            var items = ReportTemplates.Catalogue.Where(c => !hidden.Contains(c.Key)).Select(c => new TemplateItem(c.Key, c.Name, c.Description)).ToList();
            var globals = rs.Library.GlobalTemplates(rs.User).Select(g => new TemplateItem("global:" + g.Id, "🌐 " + g.Name, g.Description ?? "قالب عام من المنصة")).ToList();
            var pick = Ui.Choose("تقرير جديد", "٢) اختر قالباً (يمكن تعديل كل شيء لاحقاً):", items.Concat(globals).ToList(), i => $"{i.Name} — {i.Description}");
            if (pick is null) return null;
            key = pick.Key;
        }

        var scope = DesignScope.Personal;
        if (ReportLibrary.CanManageSystem(rs.User))
        {
            var level = Ui.Choose("تقرير جديد", "٣) مستوى الحفظ:", new List<string> { "تصميم للنظام (يراه المستخدمون المصرح لهم)", "تصميم شخصي (لك وحدك)" });
            if (level is null) return null;
            scope = level.StartsWith("تصميم للنظام", StringComparison.Ordinal) ? DesignScope.System : DesignScope.Personal;
        }
        ReportDesignDoc? saved = null;
        var t = table;
        Ui.Run(() =>
        {
            if (key.StartsWith("global:", StringComparison.Ordinal)) { saved = rs.Library.UseTemplate(rs.User, key[7..], t.Id, scope); return; }
            var name = (quick ? "تقرير سريع — " : "") + t.DisplayName;
            var doc = new ReportDesignDoc { Name = name, Scope = scope, TableId = t.Id, TemplateKey = key, Layout = ReportTemplates.Build(key, t, t.DisplayName) };
            doc.Layout.Data.TableId = t.Id;
            saved = rs.Library.Save(rs.User, doc, quick ? "تقرير سريع" : $"من القالب «{key}»");
        }, "إنشاء التقرير");
        return saved;
    }

    private sealed record TemplateItem(string Key, string Name, string Description);
}

/// <summary>Design management (spec §20): search, folders, levels, versions, defaults, import/export, templates and migration.</summary>
public sealed class ReportLibraryView : DockPanel
{
    private readonly ReportServices _rs;
    private readonly Action<string, string, FrameworkElement> _open;
    private readonly TextBox _search = new() { Width = 220, ToolTip = "بحث بالاسم أو الوصف أو المجلد" };
    private readonly ComboBox _folder = new() { MinWidth = 150 };
    private readonly SfDataGrid _list = HudHud360.App.Runtime.SfGrids.CreateReadOnly();
    private readonly TextBlock _info = Ui.Text("", 12, muted: true, wrap: true);
    private List<ReportDesignDoc> _items = [];

    public ReportLibraryView(ReportServices rs, Action<string, string, FrameworkElement> openPage)
    {
        _rs = rs; _open = openPage;
        Margin = new Thickness(12);
        var canDesign = ReportLibrary.CanDesignPersonal(rs.User);
        var head = new StackPanel();
        head.Children.Add(Ui.Title("مكتبة التقارير"));
        var bar = Ui.Row(_search, _folder,
            Ui.Btn("👁 فتح", () => With(d => Open(d, false)), "Hh.PrimaryButton", "معاينة التقرير ببيانات حقيقية"),
            Ui.Btn("✎ تصميم", () => With(d => Open(d, true)), tooltip: "فتح في المصمم (التصاميم العامة أو التي لا تملكها تُحفظ نسخة شخصية)"),
            Ui.Btn("＋ تقرير جديد", () => { if (ReportStudioPage.CreateNew(rs) is { } d) { Load(); Open(d, true); } }),
            Ui.Btn("⚡ تقرير سريع", () => { if (ReportStudioPage.CreateNew(rs, quick: true) is { } d) { Load(); Open(d, true); } }, tooltip: "تخطيط جاهز من حقول الجدول ثم المصمم مباشرة"),
            Ui.Btn("⟳", Load, tooltip: "تحديث"));
        foreach (UIElement b in bar.Children) if (b is Button btn && btn.Content is string c && (c.StartsWith("✎") || c.StartsWith("＋") || c.StartsWith("⚡"))) btn.IsEnabled = canDesign;
        var bar2 = Ui.Row(
            Ui.Btn("نسخة شخصية", () => With(d => Act(() => rs.Library.CopyToPersonal(rs.User, d.Id), "✔ أُنشئت نسخة شخصية."))),
            Ui.Btn("إعادة تسمية", () => With(d => { var n = Ui.Prompt("إعادة تسمية", "الاسم الجديد:", d.Name); if (!string.IsNullOrWhiteSpace(n)) Act(() => rs.Library.Rename(rs.User, d.Id, n.Trim()), "✔ أعيدت التسمية."); })),
            Ui.Btn("نقل إلى مجلد", () => With(d => { var f = Ui.Prompt("نقل إلى مجلد", "اسم المجلد (فارغ = بلا مجلد):", d.Folder); if (f is not null) Act(() => rs.Library.MoveToFolder(rs.User, d.Id, f.Trim()), "✔ نُقل."); })),
            Ui.Btn("⭐ افتراضي", () => With(d => Act(() => rs.Library.SetDefault(rs.User, d.Id), d.Scope == DesignScope.Personal ? "✔ أصبح افتراضياً لك." : "✔ أصبح افتراضياً للنظام."))),
            Ui.Btn("الإصدارات", () => With(Versions)),
            Ui.Btn("تصدير", () => With(Export)),
            Ui.Btn("استيراد", Import),
            Ui.Btn("🗑 حذف", () => With(d => { if (Ui.Confirm($"حذف التصميم «{d.Name}»؟ (يُحتفظ بإصداراته في السجل)", danger: true, yes: "حذف")) Act(() => rs.Library.Delete(rs.User, d.Id), "✔ حُذف."); }), "Hh.DangerButton"),
            Ui.Btn("تحويل تقرير كلاسيكي…", MigrateLegacy, tooltip: "إنشاء تصميم متقدم من تقرير قديم مع نسخة احتياطية للأصل"));
        if (ReportLibrary.CanManageSystem(rs.User)) bar2.Children.Add(Ui.Btn("القوالب الظاهرة…", TemplateVisibility, tooltip: "التحكم في القوالب المتاحة للمستخدمين"));
        if (ReportLibrary.CanManageGlobal(rs.User))
        {
            bar2.Children.Add(Ui.Btn("🌐 نشر كقالب عام", () => With(PublishGlobal), tooltip: "نسخ التصميم كقالب عام على مستوى المنصة (دون بيانات)"));
            bar2.Children.Add(Ui.Btn("🌐 إظهار/إخفاء القالب العام", () => With(ToggleGlobal)));
        }
        head.Children.Add(bar); head.Children.Add(bar2); head.Children.Add(_info);
        DockPanel.SetDock(head, Dock.Top);
        Children.Add(head);

        void Col(string h, string path, double w) => _list.Columns.Add(new GridTextColumn { HeaderText = h, MappingName = path, Width = w, MinimumWidth = 60, AllowEditing = false });
        Col("الاسم", nameof(Row.Name), 260); Col("المستوى", nameof(Row.Level), 110); Col("المجلد", nameof(Row.Folder), 140);
        Col("الجدول", nameof(Row.Table), 150); Col("الإصدار", nameof(Row.Version), 60); Col("آخر تعديل", nameof(Row.Updated), 140); Col("", nameof(Row.Flags), 90);
        _list.SelectionMode = GridSelectionMode.Single;
        _list.MouseDoubleClick += (_, _) => With(d => Open(d, false));
        HudHud360.App.Runtime.SfGridAttach.Attach(_list, _rs.S, "reportlibrary.columns");
        Children.Add(_list);

        Ui.Debounce(_search, Fill);
        _folder.SelectionChanged += (_, _) => Fill();
        Load();
    }

    private sealed record Row(ReportDesignDoc Doc, string Name, string Level, string Folder, string Table, int Version, string Updated, string Flags);

    private void Load() => Ui.Run(() =>
    {
        _items = _rs.Library.List(_rs.User);
        var keep = _folder.SelectedItem as string;
        _folder.Items.Clear();
        _folder.Items.Add("كل المجلدات");
        foreach (var f in _items.Select(d => d.Folder).Where(f => f.Length > 0).Distinct().OrderBy(f => f)) _folder.Items.Add(f);
        _folder.SelectedItem = keep is not null && _folder.Items.Contains(keep) ? keep : "كل المجلدات";
        Fill();
    }, "تحميل مكتبة التقارير");

    private void Fill()
    {
        var q = _search.Text.Trim();
        var folder = _folder.SelectedItem as string is { } f && f != "كل المجلدات" ? f : null;
        var design = _rs.S.Sys.Context.Design;
        var rows = _items
            .Where(d => folder is null || d.Folder == folder)
            .Where(d => q.Length == 0 || d.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (d.Description ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) || d.Folder.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(d => new Row(d, d.Name, ReportUi.Label(d.Scope), d.Folder, d.TableId is { } t ? design.Table(t)?.DisplayName ?? "؟" : "—", d.Version,
                d.UpdatedAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm"), (d.IsDefault ? "⭐ " : "") + (d.Visible ? "" : "مخفي") + (d.Layout.MigratedFrom is not null ? " ↺" : "")))
            .ToList();
        _list.ItemsSource = rows;
        _info.Text = rows.Count == 0 && _items.Count == 0
            ? "لا توجد تصاميم بعد. أنشئ «تقريراً جديداً» من قالب محايد أو «تقريراً سريعاً»، أو حوّل تقريراً كلاسيكياً."
            : $"{rows.Count} تصميم.  المستويات: عام (المنصة) — للنظام — شخصي. تعديلك الشخصي لا يغيّر القالب ولا تصاميم الآخرين.";
    }

    private void With(Action<ReportDesignDoc> act)
    {
        if ((_list.SelectedItem as Row)?.Doc is { } d) act(d);
        else Ui.Info("اختر تصميماً من القائمة أولاً.");
    }

    private void Act(Action a, string ok) => Ui.Run(() => { a(); Load(); _info.Text = ok; }, "مكتبة التقارير");

    private void Open(ReportDesignDoc d, bool design)
    {
        var page = new ReportStudioPage(_rs, d, design);
        _open("rdesign:" + d.Id, (design ? "✎ " : "📄 ") + d.Name, page);
    }

    private void Versions(ReportDesignDoc d) => Ui.Run(() =>
    {
        if (d.Scope == DesignScope.Global) { Ui.Info("القوالب العامة تُستعاد من إدارة المنصة."); return; }
        var list = _rs.Library.Versions(_rs.User, d.Id).Select(v => new VersionItem(v.Version, $"الإصدار {v.Version} — {v.At.ToLocalTime():yyyy/MM/dd HH:mm} — {v.By} {v.Note}")).ToList();
        var pick = Ui.Choose("إصدارات " + d.Name, "اختر إصداراً لاستعادته (تُحفظ الاستعادة كإصدار جديد ولا يُحذف أي إصدار):", list, v => v.Label);
        if (pick is null) return;
        _rs.Library.Restore(_rs.User, d.Id, pick.Version);
        Load(); _info.Text = $"✔ استُعيد الإصدار {pick.Version}.";
    }, "الإصدارات");

    private sealed record VersionItem(int Version, string Label);

    private void Export(ReportDesignDoc d)
    {
        var path = Ui.SaveFile("تصميم تقرير|*.hhreport", d.Name + ".hhreport", "تصدير التصميم");
        if (path is null) return;
        Act(() => _rs.Library.Export(_rs.User, d.Id, path), "✔ صُدّر التصميم إلى: " + path);
    }

    private void Import()
    {
        var path = Ui.OpenFile("تصميم تقرير|*.hhreport|كل الملفات|*.*", "استيراد تصميم");
        if (path is null) return;
        var scope = ReportLibrary.CanManageSystem(_rs.User) && Ui.Confirm("استيراد التصميم على مستوى النظام؟ (لا = تصميم شخصي)", "مستوى الاستيراد", yes: "النظام", no: "شخصي") ? DesignScope.System : DesignScope.Personal;
        Act(() => _rs.Library.Import(_rs.User, path, scope), "✔ استُورد التصميم.");
    }

    private void MigrateLegacy()
    {
        var reports = _rs.S.Sys.Context.Design.Reports.Where(r => _rs.User.CanRunReport(r.Id)).ToList();
        if (reports.Count == 0) { Ui.Info("لا توجد تقارير كلاسيكية متاحة لك."); return; }
        var r = Ui.Choose("تحويل تقرير كلاسيكي", "اختر التقرير:", reports, x => x.ToString());
        if (r is null) return;
        if (ReportStudioPage.Migrate(_rs, r) is { } d) { Load(); Open(d, true); }
    }

    private void TemplateVisibility()
    {
        var hidden = _rs.Library.HiddenTemplates();
        var dlg = new FormDialog("القوالب الظاهرة للمستخدمين", 520);
        var checks = new List<(string Key, CheckBox Box)>();
        foreach (var c in ReportTemplates.Catalogue)
        {
            var cb = new CheckBox { Content = $"{c.Name} — {c.Description}", IsChecked = !hidden.Contains(c.Key), Margin = new Thickness(0, 2, 0, 2) };
            checks.Add((c.Key, cb));
            dlg.AddElement(cb);
        }
        if (dlg.ShowDialog() != true) return;
        Act(() => { foreach (var (k, b) in checks) _rs.Library.SetTemplateVisible(_rs.User, k, b.IsChecked == true); }, "✔ حُفظت القوالب الظاهرة.");
    }

    private void PublishGlobal(ReportDesignDoc d)
    {
        if (d.Scope == DesignScope.Global) { Ui.Info("هذا قالب عام بالفعل."); return; }
        var name = Ui.Prompt("نشر كقالب عام", "اسم القالب العام:", d.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        Act(() =>
        {
            var copy = Core.Common.Json.Deserialize<ReportDesignDoc>(Core.Common.Json.Serialize(d));
            copy.Id = Domain.Ids.New(); copy.Name = name.Trim(); copy.Scope = DesignScope.Global; copy.IsTemplate = true; copy.IsDefault = false; copy.SharedWith = ["*"];
            _rs.Library.SaveGlobal(_rs.User, copy, "نشر من النظام " + _rs.S.Sys.Context.Info.Name);
        }, "✔ نُشر القالب العام لجميع الحسابات (يمكن إخفاؤه لاحقاً).");
    }

    private void ToggleGlobal(ReportDesignDoc d)
    {
        if (d.Scope != DesignScope.Global) { Ui.Info("اختر قالباً عاماً."); return; }
        Act(() => _rs.Library.ShareGlobal(_rs.User, d.Id, d.SharedWith.Count == 0 ? ["*"] : d.SharedWith, !d.Visible), d.Visible ? "✔ أُخفي القالب." : "✔ أُظهر القالب.");
    }
}
