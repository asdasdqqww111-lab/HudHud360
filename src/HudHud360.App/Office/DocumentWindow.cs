using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using HudHud360.App.Infrastructure;
using HudHud360.Office.Documents;
using HudHud360.Security;
using WList = System.Windows.Documents.List;
using HudHud360.Core.Common;

namespace HudHud360.App.Office;

/// <summary>
/// Rich document editor (WPF RichTextBox): headings, bold/italic/underline, size and color, bullet/numbered lists,
/// alignment, per-paragraph RTL/LTR, tables, page breaks, find &amp; replace, word count, print, DOCX import/export.
/// The content is stored as <see cref="DocModel"/> JSON in the system's Office store.
/// </summary>
public sealed class DocumentWindow : HhWindow
{
    private readonly SystemSession _s;
    private string? _id;
    private string _name;
    private readonly RichTextBox _rtb;
    private readonly TextBlock _status = Ui.Text("", 12, muted: true);
    private readonly bool _canEdit;
    private bool _dirty, _loading;
    private bool _docRtl;
    private DocPageSetup _page = new();

    public DocumentWindow(SystemSession s, string? id, string name, DocModel doc) : base("مستند: " + name, 1100, 840)
    {
        _s = s; _id = id; _name = name;
        _canEdit = s.User.CanRunAction(UserSession.ActionKeys.OfficeEdit);
        _rtb = new RichTextBox
        {
            AcceptsTab = true, IsReadOnly = !_canEdit, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(48, 36, 48, 36), BorderThickness = new Thickness(0), SpellCheck = { IsEnabled = false }
        };
        _rtb.TextChanged += (_, _) => { if (!_loading) MarkDirty(); UpdateStatus(); };
        Load(doc);

        Content = BuildLayout();
        Closing += (_, e) =>
        {
            if (!_dirty || !_canEdit) return;
            var c = Ui.Choose("تغييرات غير محفوظة", $"حفظ التغييرات على «{_name}»؟", ["حفظ", "تجاهل التغييرات", "إلغاء"], x => x);
            if (c == "حفظ") { if (!Save()) e.Cancel = true; }
            else if (c != "تجاهل التغييرات") e.Cancel = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.S) { Ui.Run(() => Save(), "حفظ"); e.Handled = true; }
            else if (e.Key == Key.F || e.Key == Key.H) { Ui.Run(FindReplace, "بحث واستبدال"); e.Handled = true; }
        };
    }

    private FrameworkElement BuildLayout()
    {
        Button B(string t, Action a, string tip, bool edit = true) { var b = Ui.Btn(t, a, tooltip: tip); b.IsEnabled = !edit || _canEdit; b.Padding = new Thickness(8, 3, 8, 3); b.Focusable = false; return b; }
        var strikeBtn = B("S", ToggleStrike, "يتوسطه خط");
        strikeBtn.Content = new TextBlock { Text = "S", TextDecorations = System.Windows.TextDecorations.Strikethrough, VerticalAlignment = VerticalAlignment.Center };
        Button Cmd(string t, RoutedUICommand cmd, string tip) { var b = B(t, () => cmd.Execute(null, _rtb), tip); return b; }
        var style = new ComboBox { Width = 130, ToolTip = "نمط الفقرة", IsEnabled = _canEdit, Focusable = false };
        foreach (var (st, l) in new[] { (ParaStyle.Normal, "نص عادي"), (ParaStyle.Title, "عنوان المستند"), (ParaStyle.Heading1, "عنوان 1"), (ParaStyle.Heading2, "عنوان 2"), (ParaStyle.Heading3, "عنوان 3"), (ParaStyle.Quote, "اقتباس") })
            style.Items.Add(new ComboBoxItem { Content = l, Tag = st });
        style.SelectedIndex = 0;
        style.DropDownClosed += (_, _) => { if (style.SelectedItem is ComboBoxItem { Tag: ParaStyle st }) Ui.Run(() => ApplyStyle(st), "نمط الفقرة"); _rtb.Focus(); };
        var size = new ComboBox { Width = 64, ToolTip = "حجم الخط", IsEnabled = _canEdit, Focusable = false };
        foreach (var sz in new[] { 10, 11, 12, 14, 16, 18, 20, 24, 28, 36 }) size.Items.Add(new ComboBoxItem { Content = sz.ToString(), Tag = (double)sz });
        size.SelectedIndex = 3; // 12pt default
        size.DropDownClosed += (_, _) => { if (size.SelectedItem is ComboBoxItem { Tag: double d }) _rtb.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, d * 96 / 72); _rtb.Focus(); };
        var color = new ComboBox { Width = 90, ToolTip = "لون النص", IsEnabled = _canEdit, Focusable = false };
        foreach (var (hex, l) in new[] { ("#000000", "أسود"), ("#C00000", "أحمر"), ("#1F6F43", "أخضر"), ("#1F4E79", "أزرق"), ("#7F6000", "بني"), ("#7030A0", "بنفسجي") })
            color.Items.Add(new ComboBoxItem { Content = l, Tag = hex });
        color.SelectedIndex = 0; // black ink default
        color.DropDownClosed += (_, _) => { if (color.SelectedItem is ComboBoxItem { Tag: string hex }) _rtb.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex))); _rtb.Focus(); };

        var toolbar = new WrapPanel { Margin = new Thickness(8, 6, 8, 6) };
        foreach (var el in new UIElement[]
        {
            B("💾 حفظ", () => Save(), "حفظ (Ctrl+S)"),
            B("⬇ DOCX", ExportDocx, "تصدير ملف Word", edit: false),
            B("⬇ TXT", ExportTxt, "تصدير نص عادي UTF-8 (بدون تنسيق أو صور)", edit: false),
            B("⬆ DOCX", ImportDocx, "استيراد ملف Word (معاينة وتقرير توافق قبل الاستبدال)"),
            B("🖨 طباعة", Print, "معاينة وطباعة المستند بالرأس والتذييل وترقيم الصفحات", edit: false),
            B("📄 إعداد الصفحة", PageSetupDialog, "حجم الورق والاتجاه والهوامش والرأس والتذييل وترقيم الصفحات"),
            Sep(), style, size, color,
            Cmd("B", EditingCommands.ToggleBold, "عريض (Ctrl+B)"),
            Cmd("I", EditingCommands.ToggleItalic, "مائل (Ctrl+I)"),
            Cmd("U", EditingCommands.ToggleUnderline, "تسطير (Ctrl+U)"),
            strikeBtn,
            Sep(),
            Cmd("• قائمة", EditingCommands.ToggleBullets, "قائمة نقطية"),
            Cmd("1. ترقيم", EditingCommands.ToggleNumbering, "قائمة مرقمة"),
            Cmd("⇤", EditingCommands.AlignLeft, "محاذاة لبداية السطر"),
            Cmd("↔", EditingCommands.AlignCenter, "توسيط"),
            Cmd("⇥", EditingCommands.AlignRight, "محاذاة لنهاية السطر"),
            Cmd("☰", EditingCommands.AlignJustify, "ضبط"),
            B("⇄ اتجاه الفقرة", ToggleParagraphDirection, "تبديل اتجاه الفقرة الحالية (عربي/إنجليزي)"),
            Sep(),
            B("▦ جدول", InsertTable, "إدراج جدول"),
            B("⤓ فاصل صفحة", InsertPageBreak, "بدء صفحة جديدة عند الطباعة/التصدير"),
            B("🖼 صورة", InsertImage, "إدراج صورة من ملف (PNG/JPEG/GIF/BMP)"),
            B("🔗 رابط", InsertLink, "تحويل النص المحدد إلى رابط (لا يُفتح إلا بموافقتك)"),
            B("🔍 بحث واستبدال", FindReplace, "Ctrl+F", edit: false),
        }) toolbar.Children.Add(el);

        var page = new Border { Child = _rtb, MaxWidth = 900, Margin = new Thickness(0, 12, 0, 12), BorderThickness = new Thickness(1), Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, Opacity = 0.15, ShadowDepth = 1 } };
        page.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        page.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        var status = new Border { Child = _status, Padding = new Thickness(10, 4, 10, 4) };
        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top); DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(toolbar); root.Children.Add(status); root.Children.Add(page);
        return root;

        static UIElement Sep() { var b = new Border { Width = 1, Margin = new Thickness(6, 2, 6, 2) }; b.SetResourceReference(Border.BackgroundProperty, "Hh.Border"); return b; }
    }

    // ------------------------------------------------------------------ editing helpers
    private Paragraph? CurrentParagraph => _rtb.CaretPosition.Paragraph;

    private void ApplyStyle(ParaStyle st)
    {
        var paras = SelectedParagraphs().DefaultIfEmpty(CurrentParagraph).OfType<Paragraph>().ToList();
        foreach (var p in paras) DocFlow.ApplyStyle(p, st);
        MarkDirty();
    }

    private IEnumerable<Paragraph> SelectedParagraphs()
    {
        var start = _rtb.Selection.Start.Paragraph; var end = _rtb.Selection.End.Paragraph;
        if (start is null) yield break;
        for (Block? b = start; b is not null; b = b.NextBlock)
        {
            if (b is Paragraph p) yield return p;
            if (b == end) yield break;
        }
    }

    private void ToggleParagraphDirection()
    {
        foreach (var p in SelectedParagraphs().DefaultIfEmpty(CurrentParagraph).OfType<Paragraph>())
            p.FlowDirection = p.FlowDirection == FlowDirection.RightToLeft ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        MarkDirty();
    }

    private void InsertTable()
    {
        var spec = Ui.Prompt("إدراج جدول", "عدد الصفوف × الأعمدة (مثال: 3×4):", "3×3");
        if (spec is null) return;
        var parts = spec.Replace('x', '×').Replace('X', '×').Split('×');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var rows) || !int.TryParse(parts[1], out var cols) || rows is < 1 or > 200 || cols is < 1 or > 20)
        { Ui.Error("اكتب العدد بصيغة صفوف×أعمدة، بحد أقصى 200×20."); return; }
        var block = new DocBlock { Kind = BlockKind.Table, Rows = Enumerable.Range(0, rows).Select(_ => Enumerable.Range(0, cols).Select(_ => new List<DocBlock> { DocBlock.P("") }).ToList()).ToList() };
        var table = DocFlow.ToTable(block, _docRtl);
        var after = CurrentParagraph;
        if (after is not null) _rtb.Document.Blocks.InsertAfter(after, table); else _rtb.Document.Blocks.Add(table);
        _rtb.Document.Blocks.InsertAfter(table, new Paragraph());
        MarkDirty();
    }

    private void InsertPageBreak()
    {
        var p = new Paragraph { BreakPageBefore = true };
        if (CurrentParagraph is { } cur) _rtb.Document.Blocks.InsertAfter(cur, p); else _rtb.Document.Blocks.Add(p);
        _rtb.CaretPosition = p.ContentStart;
        MarkDirty();
    }

    private void FindReplace()
    {
        var d = new FormDialog("بحث واستبدال", 460, "استبدال الكل");
        var find = new TextBox { Text = _rtb.Selection.IsEmpty ? "" : _rtb.Selection.Text };
        var with = new TextBox();
        d.Add("ابحث عن", find);
        d.Add("استبدل بـ", with);
        d.Validate = () => find.Text.Length == 0 ? "اكتب النص المطلوب" : null;
        if (d.ShowDialog() != true) return;
        if (!_canEdit) { var hits = Count(find.Text); _status.Text = $"عدد المطابقات: {hits}"; return; }
        var model = DocFlow.ToModel(_rtb.Document, _docRtl);
        var n = model.Replace(find.Text, with.Text);
        if (n > 0) { Load(model); MarkDirty(); }
        _status.Text = n == 0 ? "لا توجد مطابقات" : $"تم استبدال {n} موضع";
    }

    private int Count(string text)
    {
        var all = new TextRange(_rtb.Document.ContentStart, _rtb.Document.ContentEnd).Text;
        var n = 0; for (var i = all.IndexOf(text, StringComparison.Ordinal); i >= 0; i = all.IndexOf(text, i + text.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    private void Print()
    {
        var model = CurrentModel(out _);
        var (wPt, hPt) = _page.SizePt();
        var flow = DocFlow.ToFlow(model);
        const double px = 96.0 / 72.0, mm = 96 / 25.4;
        flow.PageWidth = wPt * px; flow.PageHeight = hPt * px;
        var hasHeader = !string.IsNullOrWhiteSpace(_page.Header);
        var hasFooter = !string.IsNullOrWhiteSpace(_page.Footer) || _page.PageNumbers;
        var startMm = _docRtl ? _page.MarginEndMm : _page.MarginStartMm; var endMm = _docRtl ? _page.MarginStartMm : _page.MarginEndMm;
        flow.PagePadding = new Thickness(startMm * mm, _page.MarginTopMm * mm + (hasHeader ? 24 : 0), endMm * mm, _page.MarginBottomMm * mm + (hasFooter ? 24 : 0));
        flow.ColumnWidth = double.PositiveInfinity;
        var paginator = new HeaderFooterPaginator(((IDocumentPaginatorSource)flow).DocumentPaginator, _page, _docRtl);
        var fixedDoc = paginator.ToFixedDocument();
        var preview = new HhWindow($"معاينة الطباعة — {_name} ({fixedDoc.Pages.Count} صفحة)", 900, 820) { Owner = this };
        var viewer = new DocumentViewer { Document = fixedDoc, FlowDirection = FlowDirection.LeftToRight };
        var bar = Ui.Row(Ui.Btn("🖨 طباعة…", () =>
        {
            var pd = new PrintDialog();
            if (pd.ShowDialog() != true) return;
            pd.PrintDocument(fixedDoc.DocumentPaginator, _name);
            _s.Sys.Audit.Write(_s.User, "طباعة مستند", newValues: new { _name, pages = fixedDoc.Pages.Count }, source: "المستندات والجداول");
        }, "Hh.PrimaryButton"), Ui.Text("  للحفظ PDF اختر طابعة «Microsoft Print to PDF».", 12, muted: true));
        bar.Margin = new Thickness(10, 8, 10, 6);
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar); dock.Children.Add(viewer);
        preview.Content = dock;
        preview.Show();
    }

    private void PageSetupDialog()
    {
        var p = _page;
        var dlg = new FormDialog("إعداد الصفحة", 460, "حفظ");
        var paper = new ComboBox();
        foreach (var x in new[] { "A4", "A3", "A5", "Letter", "Legal" }) paper.Items.Add(new ComboBoxItem { Content = x, Tag = x, IsSelected = x == p.Paper });
        dlg.Add("حجم الورق", paper);
        var orient = new ComboBox();
        orient.Items.Add(new ComboBoxItem { Content = "عمودي", Tag = false, IsSelected = !p.Landscape });
        orient.Items.Add(new ComboBoxItem { Content = "أفقي", Tag = true, IsSelected = p.Landscape });
        dlg.Add("الاتجاه", orient);
        var margins = dlg.Add("الهوامش بالملم: أعلى، أسفل، بداية السطر، نهاية السطر", new TextBox { FlowDirection = FlowDirection.LeftToRight, Text = string.Join(", ", new[] { p.MarginTopMm, p.MarginBottomMm, p.MarginStartMm, p.MarginEndMm }.Select(v => v.ToString(global::System.Globalization.CultureInfo.InvariantCulture))) });
        var header = dlg.Add("رأس الصفحة", new TextBox { Text = p.Header ?? "" });
        var footer = dlg.Add("تذييل الصفحة", new TextBox { Text = p.Footer ?? "" });
        var nums = dlg.Add("", new CheckBox { Content = "ترقيم الصفحات (صفحة س من ص)", IsChecked = p.PageNumbers });
        double[] m = [];
        dlg.Validate = () =>
        {
            var parts = margins.Text.Split([',', '،'], StringSplitOptions.TrimEntries);
            if (parts.Length != 4 || parts.Any(x => !double.TryParse(x, global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out var v) || v is < 0 or > 80)) return "أدخل أربع هوامش بين 0 و80 ملم.";
            m = parts.Select(x => double.Parse(x, global::System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return null;
        };
        if (dlg.ShowDialog() != true) return;
        p.Paper = (paper.SelectedItem as ComboBoxItem)?.Tag as string ?? "A4";
        p.Landscape = (orient.SelectedItem as ComboBoxItem)?.Tag is true;
        (p.MarginTopMm, p.MarginBottomMm, p.MarginStartMm, p.MarginEndMm) = (m[0], m[1], m[2], m[3]);
        p.Header = string.IsNullOrWhiteSpace(header.Text) ? null : header.Text.Trim();
        p.Footer = string.IsNullOrWhiteSpace(footer.Text) ? null : footer.Text.Trim();
        p.PageNumbers = nums.IsChecked == true;
        MarkDirty();
    }

    private void ToggleStrike()
    {
        var current = _rtb.Selection.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
        var has = current?.Any(d => d.Location == TextDecorationLocation.Strikethrough) == true;
        _rtb.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, has ? new TextDecorationCollection() : TextDecorations.Strikethrough);
        MarkDirty();
    }

    private void InsertImage()
    {
        var path = Ui.OpenFile("الصور (*.png;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp");
        if (path is null) return;
        var bytes = global::System.IO.File.ReadAllBytes(path);
        var probe = DocBlock.Image(bytes, 100, 100);
        var bmp = DocFlow.Decode(probe);
        // initial size: natural size in points, scaled down to fit the text width
        double w = bmp is null ? 300 : bmp.PixelWidth * 72.0 / Math.Max(1, bmp.DpiX > 1 ? bmp.DpiX : 96), h = bmp is null ? 200 : bmp.PixelHeight * 72.0 / Math.Max(1, bmp.DpiY > 1 ? bmp.DpiY : 96);
        var maxW = _page.SizePt().W - (_page.MarginStartMm + _page.MarginEndMm) * 72 / 25.4;
        if (w > maxW) { h *= maxW / w; w = maxW; }
        var alt = Ui.Prompt("نص بديل للصورة", "وصف مختصر (اختياري، يفيد قارئات الشاشة):", global::System.IO.Path.GetFileNameWithoutExtension(path));
        var block = DocBlock.Image(bytes, w, h, string.IsNullOrWhiteSpace(alt) ? null : alt);
        var ui = DocFlow.ToImageBlock(block);
        // insert after the top-level block that holds the caret (lists and tables are not split)
        Block? top = CurrentParagraph;
        while (top is not null && top.Parent is not FlowDocument) top = (top.Parent as DependencyObject) switch { Block bl => bl, ListItem li => li.Parent as Block, TableCell tc => (tc.Parent as TableRow)?.Parent is TableRowGroup g ? g.Parent as Block : null, _ => null };
        if (top is not null) _rtb.Document.Blocks.InsertAfter(top, ui); else _rtb.Document.Blocks.Add(ui);
        MarkDirty();
    }

    private void InsertLink()
    {
        if (_rtb.Selection.IsEmpty) { Ui.Info("حدد النص الذي تريد تحويله إلى رابط أولاً."); return; }
        var url = Ui.Prompt("رابط", "العنوان (http/https/mailto):", "https://");
        if (url is null) return;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto")) { Ui.Error("عنوان غير صالح."); return; }
        var link = new Hyperlink(_rtb.Selection.Start, _rtb.Selection.End) { NavigateUri = uri, Tag = uri.ToString() };
        DocFlow.WireLink(link);
        MarkDirty();
    }

    private DocModel CurrentModel(out int dropped)
    {
        var model = DocFlow.ToModel(_rtb.Document, _docRtl, out dropped);
        model.Title = _name;
        model.Page = _page;
        return model;
    }

    // ------------------------------------------------------------------ load/save
    private void Load(DocModel doc)
    {
        _loading = true;
        try
        {
            _docRtl = doc.RightToLeft;
            _page = doc.Page ?? new DocPageSetup();
            _rtb.Document = DocFlow.ToFlow(doc);
            _rtb.FlowDirection = doc.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }
        finally { _loading = false; }
        UpdateStatus();
    }

    private void MarkDirty() { _dirty = true; Title = "مستند: " + _name + " •"; }

    private void UpdateStatus()
    {
        var text = new TextRange(_rtb.Document.ContentStart, _rtb.Document.ContentEnd).Text;
        var words = text.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
        _status.Text = $"الكلمات: {words:N0}   الأحرف: {text.Replace("\r", "").Replace("\n", "").Length:N0}" + (_canEdit ? "" : "   (قراءة فقط)");
    }

    private bool Save()
    {
        if (!_canEdit) { Ui.Error("ليست لديك صلاحية تعديل المستندات."); return false; }
        if (_id is null)
        {
            var n = Ui.Prompt("حفظ المستند", "اسم المستند:", _name);
            if (n is null) return false;
            _name = n;
        }
        var model = CurrentModel(out var dropped);
        if (dropped > 0 && !Ui.Confirm($"يحتوي المستند على {dropped} عنصر ملصوق غير مدعوم (مثل عناصر تحكم أو صور داخل السطر) لن يُحفظ. استخدم زر «صورة» لإدراج الصور. متابعة الحفظ؟", yes: "حفظ")) return false;
        _id = _s.Sys.Office.SaveDocument(_s.User, _id, _name, model);
        _dirty = false; Title = "مستند: " + _name; _status.Text = "تم الحفظ";
        return true;
    }

    private void ExportDocx()
    {
        var path = Ui.SaveFile("Word (*.docx)|*.docx", _name + ".docx");
        if (path is null) return;
        var model = CurrentModel(out var dropped);
        var report = model.ExportDocx(path);
        if (dropped > 0) report.Warnings.Add($"{dropped} عنصر ملصوق غير مدعوم لم يُصدَّر.");
        var file = global::System.IO.Path.GetFileName(path);
        _s.Sys.Audit.Write(_s.User, "تصدير مستند", newValues: new { _name, path = file, warnings = report.Warnings.Count }, source: "المستندات والجداول");
        _status.Text = "تم التصدير: " + file;
        if (report.HasWarnings) Ui.Info(report.ToText(), "تقرير توافق التصدير");
    }

    private void ExportTxt()
    {
        var path = Ui.SaveFile("نص (*.txt)|*.txt", _name + ".txt");
        if (path is null) return;
        var model = CurrentModel(out _);
        global::System.IO.File.WriteAllText(path, model.PlainText(), new global::System.Text.UTF8Encoding(true));
        var images = model.Blocks.Count(b => b.Kind == BlockKind.Image);
        _status.Text = "تم التصدير: " + global::System.IO.Path.GetFileName(path);
        Ui.Info("صيغة TXT نص عادي: لا تحتفظ بالتنسيق أو الجداول (تُكتب مفصولة بعلامات جدولة)" + (images > 0 ? $" ولم تُصدَّر {images} صورة." : "."), "تقرير توافق التصدير");
    }

    private void ImportDocx()
    {
        var path = Ui.OpenFile("Word (*.docx;*.docm)|*.docx;*.docm");
        if (path is null) return;
        var doc = DocModel.ImportDocx(path, out var report);
        var file = global::System.IO.Path.GetFileName(path);
        if (!Ui.Confirm($"الملف: {file}\n\n{report.ToText()}\nسيُستبدل محتوى المستند الحالي (لن تتغير النسخة المحفوظة حتى تضغط «حفظ»). متابعة؟", "معاينة الاستيراد", yes: "استبدال")) return;
        Load(doc);
        MarkDirty();
    }
}

/// <summary>Conversion between <see cref="DocModel"/> and WPF <see cref="FlowDocument"/> (both directions, lossless for supported features).</summary>
public static class DocFlow
{
    private const double PxPerPt = 96.0 / 72.0;
    private static readonly Dictionary<ParaStyle, (double Pt, bool Bold)> Look = new()
    {
        [ParaStyle.Normal] = (12, false), [ParaStyle.Title] = (24, true), [ParaStyle.Heading1] = (18, true),
        [ParaStyle.Heading2] = (15, true), [ParaStyle.Heading3] = (13, true), [ParaStyle.Quote] = (12, false)
    };

    public static void ApplyStyle(Paragraph p, ParaStyle st)
    {
        var (pt, bold) = Look[st];
        p.Tag = st;
        p.FontSize = pt * PxPerPt;
        p.FontWeight = bold ? FontWeights.Bold : FontWeights.Normal;
        p.FontStyle = st == ParaStyle.Quote ? FontStyles.Italic : FontStyles.Normal;
        p.Margin = st == ParaStyle.Quote ? new Thickness(36, 6, 0, 6) : st == ParaStyle.Normal ? new Thickness(0, 0, 0, 8) : new Thickness(0, 12, 0, 6);
        // clear run-level overrides that would hide the style
        foreach (var r in p.Inlines.OfType<Run>()) { r.ClearValue(TextElement.FontSizeProperty); r.ClearValue(TextElement.FontWeightProperty); }
    }

    /// <summary>Decodes an image block into a frozen bitmap (null if the data cannot be decoded).</summary>
    public static System.Windows.Media.Imaging.BitmapSource? Decode(DocBlock b)
    {
        if (b.ImageBytes is not { } bytes) return null;
        try
        {
            var img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit(); img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; img.StreamSource = new global::System.IO.MemoryStream(bytes); img.EndInit(); img.Freeze();
            return img;
        }
        catch (Exception ex) when (ex is NotSupportedException or global::System.IO.IOException or InvalidOperationException or ArgumentException) { return null; }
    }

    /// <summary>Image block in the editor: a BlockUIContainer whose Tag keeps the original bytes (no re-encoding, lossless).</summary>
    public static BlockUIContainer ToImageBlock(DocBlock b)
    {
        var image = new System.Windows.Controls.Image { Source = Decode(b), Width = b.ImageWidthPt * PxPerPt, Height = b.ImageHeightPt * PxPerPt, Stretch = Stretch.Uniform, ToolTip = b.AltText };
        var container = new BlockUIContainer(image) { Tag = b };
        image.HorizontalAlignment = b.Align switch { ParaAlign.Center => HorizontalAlignment.Center, ParaAlign.End => HorizontalAlignment.Right, _ => HorizontalAlignment.Left };
        return container;
    }

    /// <summary>Links never navigate by themselves: the user confirms, and only then the default handler is started.</summary>
    public static void WireLink(Hyperlink link)
    {
        link.ToolTip = link.NavigateUri?.ToString();
        link.RequestNavigate += (_, e) =>
        {
            e.Handled = true;
            var url = e.Uri?.ToString() ?? "";
            if (Ui.Confirm($"فتح الرابط خارج {Brand.Name}؟\n{url}", yes: "فتح")) Ui.OpenWithShell(url);
        };
    }

    public static FlowDocument ToFlow(DocModel m)
    {
        var fd = new FlowDocument { FlowDirection = m.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, FontSize = 12 * PxPerPt, PagePadding = new Thickness(0) };
        fd.SetResourceReference(FlowDocument.FontFamilyProperty, "Hh.Font");
        WList? list = null; ListKind listKind = ListKind.None;
        var pendingBreak = false;
        foreach (var b in m.Blocks)
        {
            if (b.Kind == BlockKind.PageBreak) { pendingBreak = true; list = null; continue; }
            if (b.Kind == BlockKind.Image) { var ib = ToImageBlock(b); if (pendingBreak) { ib.BreakPageBefore = true; pendingBreak = false; } fd.Blocks.Add(ib); list = null; continue; }
            if (b.Kind == BlockKind.Table) { var t = ToTable(b, m.RightToLeft); if (pendingBreak) { t.BreakPageBefore = true; pendingBreak = false; } fd.Blocks.Add(t); list = null; continue; }
            var p = ToParagraph(b);
            if (pendingBreak) { p.BreakPageBefore = true; pendingBreak = false; }
            if (b.List == ListKind.None) { fd.Blocks.Add(p); list = null; continue; }
            if (list is null || listKind != b.List)
            {
                list = new WList { MarkerStyle = b.List == ListKind.Bullet ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal };
                listKind = b.List;
                fd.Blocks.Add(list);
            }
            list.ListItems.Add(new ListItem(p));
        }
        if (fd.Blocks.Count == 0) fd.Blocks.Add(new Paragraph());
        return fd;
    }

    public static Table ToTable(DocBlock b, bool rtl)
    {
        var t = new Table { CellSpacing = 0, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0.5), FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        var cols = b.Rows?.Max(r => r.Count) ?? 1;
        for (var i = 0; i < cols; i++) t.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        foreach (var row in b.Rows ?? [])
        {
            var tr = new TableRow();
            foreach (var cell in row)
            {
                var tc = new TableCell { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0.5), Padding = new Thickness(4) };
                foreach (var p in cell.DefaultIfEmpty(DocBlock.P(""))) tc.Blocks.Add(p.Kind == BlockKind.Image ? ToImageBlock(p) : ToParagraph(p));
                tr.Cells.Add(tc);
            }
            group.Rows.Add(tr);
        }
        t.RowGroups.Add(group);
        return t;
    }

    private static Paragraph ToParagraph(DocBlock b)
    {
        var p = new Paragraph();
        ApplyStyle(p, b.Style);
        if (b.RightToLeft is { } rtl) p.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        p.TextAlignment = b.Align switch { ParaAlign.Center => TextAlignment.Center, ParaAlign.End => TextAlignment.Right, ParaAlign.Justify => TextAlignment.Justify, _ => TextAlignment.Left };
        foreach (var r in b.Runs)
        {
            var run = new Run(r.Text);
            if (r.Bold) run.FontWeight = FontWeights.Bold;
            if (r.Italic) run.FontStyle = FontStyles.Italic;
            if (r.Underline || r.Strike)
            {
                var deco = new TextDecorationCollection();
                if (r.Underline) foreach (var d in TextDecorations.Underline) deco.Add(d);
                if (r.Strike) foreach (var d in TextDecorations.Strikethrough) deco.Add(d);
                run.TextDecorations = deco;
            }
            if (r.Size is { } sz) run.FontSize = sz * PxPerPt;
            if (r.Color is { Length: 7 } c && TryBrush(c) is { } brush) run.Foreground = brush;
            if (r.Link is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                var link = new Hyperlink(run) { NavigateUri = uri, Tag = url };
                WireLink(link);
                p.Inlines.Add(link);
            }
            else p.Inlines.Add(run);
        }
        return p;
    }

    private static Brush? TryBrush(string hex)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch (FormatException) { return null; }
    }

    public static DocModel ToModel(FlowDocument fd, bool rtl) => ToModel(fd, rtl, out _);

    /// <summary>Converts the editor content to the model. <paramref name="dropped"/> counts pasted elements the model cannot hold.</summary>
    public static DocModel ToModel(FlowDocument fd, bool rtl, out int dropped)
    {
        var m = new DocModel { RightToLeft = rtl };
        var counter = new int[1];
        foreach (var b in fd.Blocks) AddBlock(m.Blocks, b, ListKind.None, counter);
        dropped = counter[0];
        return m;
    }

    private static void AddBlock(List<DocBlock> into, Block b, ListKind list, int[] dropped)
    {
        if (b.BreakPageBefore && into.Count > 0) into.Add(new DocBlock { Kind = BlockKind.PageBreak });
        switch (b)
        {
            case Paragraph p: { var db = FromParagraph(p, dropped); db.List = list; into.Add(db); break; }
            case BlockUIContainer { Tag: DocBlock { Kind: BlockKind.Image } img } ui:
            {
                var copy = new DocBlock { Kind = BlockKind.Image, ImageData = img.ImageData, ImageType = img.ImageType, ImageWidthPt = img.ImageWidthPt, ImageHeightPt = img.ImageHeightPt, AltText = img.AltText, Align = img.Align };
                if (ui.Child is FrameworkElement fe && fe.Width > 0) { copy.ImageWidthPt = fe.Width / PxPerPt; copy.ImageHeightPt = fe.Height / PxPerPt; }
                into.Add(copy);
                break;
            }
            case BlockUIContainer: dropped[0]++; break;
            case WList l:
            {
                var kind = l.MarkerStyle is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin or TextMarkerStyle.UpperLatin or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman ? ListKind.Number : ListKind.Bullet;
                foreach (var item in l.ListItems) foreach (var ib in item.Blocks) AddBlock(into, ib, ib is WList ? ListKind.None : kind, dropped);
                break;
            }
            case Table t:
                into.Add(new DocBlock
                {
                    Kind = BlockKind.Table,
                    Rows = t.RowGroups.SelectMany(g => g.Rows).Select(r => r.Cells.Select(c => CellBlocks(c, dropped)).ToList()).ToList()
                });
                break;
            case Section s: foreach (var sb in s.Blocks) AddBlock(into, sb, list, dropped); break;
        }
    }

    private static List<DocBlock> CellBlocks(TableCell c, int[] dropped)
    {
        var list = new List<DocBlock>();
        foreach (var b in c.Blocks) AddBlock(list, b, ListKind.None, dropped);
        return list.Where(b => b.Kind is BlockKind.Paragraph or BlockKind.Image).ToList();
    }

    private static DocBlock FromParagraph(Paragraph p, int[] dropped)
    {
        var st = p.Tag is ParaStyle ps ? ps : ParaStyle.Normal;
        var look = Look[st];
        var b = new DocBlock
        {
            Style = st,
            RightToLeft = p.ReadLocalValue(Block.FlowDirectionProperty) == DependencyProperty.UnsetValue ? null : p.FlowDirection == FlowDirection.RightToLeft,
            Align = p.TextAlignment switch { TextAlignment.Center => ParaAlign.Center, TextAlignment.Right => ParaAlign.End, TextAlignment.Justify => ParaAlign.Justify, _ => ParaAlign.Start }
        };
        foreach (var (run, link) in Runs(p.Inlines, null, dropped))
        {
            var text = run is Run r ? r.Text : "\n";
            if (text.Length == 0) continue;
            var pt = Math.Round(run.FontSize / PxPerPt * 2) / 2;
            var brush = run.Foreground as SolidColorBrush;
            var hex = brush is null ? null : $"#{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}";
            b.Runs.Add(new DocRun
            {
                Text = text,
                Bold = run.FontWeight >= FontWeights.SemiBold && !look.Bold,
                Italic = run.FontStyle == FontStyles.Italic && st != ParaStyle.Quote,
                Underline = link is null && HasDecoration(run, TextDecorationLocation.Underline),
                Strike = HasDecoration(run, TextDecorationLocation.Strikethrough),
                Link = link,
                Size = Math.Abs(pt - look.Pt) < 0.25 ? null : pt,
                Color = link is not null || hex is "#000000" or null || IsThemeText(brush!) ? null : hex
            });
        }
        // merge adjacent runs with identical formatting
        for (var i = b.Runs.Count - 1; i > 0; i--)
        {
            var (x, y) = (b.Runs[i - 1], b.Runs[i]);
            if (x.Bold == y.Bold && x.Italic == y.Italic && x.Underline == y.Underline && x.Strike == y.Strike && x.Size == y.Size && x.Color == y.Color && x.Link == y.Link) { x.Text += y.Text; b.Runs.RemoveAt(i); }
        }
        return b;
    }

    private static bool IsThemeText(SolidColorBrush b) => Application.Current?.TryFindResource("Hh.Text") is SolidColorBrush t && t.Color == b.Color;

    private static IEnumerable<(Inline Inline, string? Link)> Runs(InlineCollection inlines, string? link, int[] dropped)
    {
        foreach (var i in inlines)
        {
            if (i is Hyperlink h) { foreach (var x in Runs(h.Inlines, h.NavigateUri?.ToString() ?? h.Tag as string, dropped)) yield return x; }
            else if (i is Span s) { foreach (var x in Runs(s.Inlines, link, dropped)) yield return x; }
            else if (i is Run or LineBreak) yield return (i, link);
            else if (i is InlineUIContainer) dropped[0]++;
        }
    }

    private static bool HasDecoration(Inline i, TextDecorationLocation where)
    {
        for (DependencyObject? d = i; d is Inline x; d = x.Parent)
            if (x.TextDecorations is { Count: > 0 } td && td.Any(t => t.Location == where)) return true;
        return false;
    }
}
