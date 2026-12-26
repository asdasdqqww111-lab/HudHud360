using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps;
using System.Windows.Xps.Serialization;
using System.Windows.Documents.Serialization;
using PageRange = HudHud360.Reporting.Layout.PageRange;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Layouts;
using HudHud360.Reporting.Layout;
using LayoutOrientation = HudHud360.Domain.Layouts.PageOrientation;
using PrintOrientation = System.Printing.PageOrientation;

namespace HudHud360.App.ReportStudio;

/// <summary>
/// Print center (spec §18). Opened only from the preview; nothing is sent to a printer before the user confirms here.
/// Pages are rasterized from the same layout result as the preview/PDF (QuestPDF raster at the chosen DPI), spooled through
/// the Windows print system (XPS print path) with a print ticket built from the user's choices, and validated against
/// the driver's capabilities. Driver limits (unsupported paper, duplex, colour, unprintable margins) are explained, not hidden.
/// </summary>
public sealed class PrintCenterWindow : HhWindow
{
    private readonly ReportServices _rs;
    private readonly ReportDesignDoc _doc;
    private readonly LayoutResult _result;
    private readonly int _currentPage;
    private readonly PrintPreferences _p;
    private readonly ComboBox _printers = new() { MinWidth = 260 };
    private readonly ComboBox _paper = new() { MinWidth = 200 };
    private readonly ComboBox _source = new() { MinWidth = 200 };
    private readonly ComboBox _duplex = new() { MinWidth = 200 };
    private readonly ComboBox _dpi = new() { MinWidth = 120 };
    private readonly ComboBox _orientation = new() { MinWidth = 200 };
    private readonly TextBox _range = new() { MinWidth = 160, FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBox _copies = new() { Width = 60, FlowDirection = FlowDirection.LeftToRight };
    private readonly CheckBox _collate = new() { Content = "ترتيب النسخ (Collate)" };
    private readonly CheckBox _color = new() { Content = "طباعة ملونة" };
    private readonly CheckBox _fit = new() { Content = "ملاءمة للمساحة القابلة للطباعة (تصغير عند الحاجة)" };
    private readonly TextBox _offX = new() { Width = 50, FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBox _offY = new() { Width = 50, FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBlock _summary = Ui.Text("", 13, wrap: true);
    private readonly StackPanel _notes = new();
    private readonly TextBlock _status = Ui.Text("", 12, muted: true, wrap: true);
    private readonly ProgressBar _progress = new() { Height = 10, Margin = new Thickness(0, 6, 0, 6), Visibility = Visibility.Collapsed };
    private readonly Button _print, _cancel, _retry;
    private readonly Image _thumb = new() { MaxHeight = 260, Margin = new Thickness(0, 6, 0, 6) };
    private CancellationTokenSource? _cts;
    private XpsDocumentWriter? _writer;
    private string? _spool;
    private bool _busy;

    public PrintCenterWindow(ReportServices rs, ReportDesignDoc doc, LayoutResult result, int currentPage) : base("مركز الطباعة — " + doc.Name, 900, 640, true)
    {
        _rs = rs; _doc = doc; _result = result; _currentPage = currentPage;
        _p = rs.Library.PrintPrefs(rs.User, doc.Id);
        _print = Ui.Btn("🖨 طباعة", () => _ = Print(), "Hh.PrimaryButton");
        _cancel = Ui.Btn("⏹ إلغاء الطباعة", Cancel);
        _retry = Ui.Btn("↻ إعادة المحاولة", () => _ = Print());
        _cancel.Visibility = _retry.Visibility = Visibility.Collapsed;

        LoadPrinters();
        _printers.SelectionChanged += (_, _) => LoadCapabilities();
        _range.Text = _p.Range;
        _copies.Text = Math.Clamp(_p.Copies, 1, 999).ToString(global::System.Globalization.CultureInfo.InvariantCulture);
        _collate.IsChecked = _p.Collate; _color.IsChecked = _p.Color; _fit.IsChecked = _p.FitToPrintableArea;
        _offX.Text = _p.OffsetXMm.ToString("0.#", global::System.Globalization.CultureInfo.InvariantCulture);
        _offY.Text = _p.OffsetYMm.ToString("0.#", global::System.Globalization.CultureInfo.InvariantCulture);
        foreach (var d in new[] { 150, 200, 300, 600 }) _dpi.Items.Add(new ComboBoxItem { Content = $"{d} نقطة/بوصة" + (d == 300 ? " (موصى به)" : ""), Tag = d });
        _dpi.SelectedItem = _dpi.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == _p.Dpi) ?? _dpi.Items[2];
        _orientation.Items.Add(new ComboBoxItem { Content = "حسب التصميم (لكل صفحة)", Tag = null });
        _orientation.Items.Add(new ComboBoxItem { Content = "عمودي", Tag = LayoutOrientation.Portrait });
        _orientation.Items.Add(new ComboBoxItem { Content = "أفقي", Tag = LayoutOrientation.Landscape });
        _orientation.SelectedIndex = _p.Orientation switch { LayoutOrientation.Portrait => 1, LayoutOrientation.Landscape => 2, _ => 0 };
        foreach (var c in new Control[] { _range, _copies, _offX, _offY }) ((TextBox)c).TextChanged += (_, _) => Validate();
        foreach (var c in new ComboBox[] { _paper, _source, _duplex, _dpi, _orientation }) c.SelectionChanged += (_, _) => Validate();
        foreach (var c in new CheckBox[] { _collate, _color, _fit }) c.Click += (_, _) => Validate();

        var form = new StackPanel { Margin = new Thickness(16) };
        form.Children.Add(ReportUi.Section("الطابعة"));
        form.Children.Add(ReportUi.Field("الطابعة", Ui.Row(_printers, Ui.Btn("خصائص الطابعة…", PrinterProperties), Ui.Btn("الحالة", ShowQueueStatus)), 110));
        form.Children.Add(ReportUi.Section("الصفحات والنسخ"));
        form.Children.Add(ReportUi.Field("النطاق", Ui.Row(_range, Ui.Muted(Ui.Text($"  الكل • الحالية ({currentPage + 1}) • مثال: 1-3, 5", 11))), 110));
        form.Children.Add(ReportUi.Field("عدد النسخ", Ui.Row(_copies, _collate), 110));
        form.Children.Add(ReportUi.Section("الورق والجودة"));
        form.Children.Add(ReportUi.Field("مقاس الورق", _paper, 110));
        form.Children.Add(ReportUi.Field("مصدر الورق", _source, 110));
        form.Children.Add(ReportUi.Field("الاتجاه", _orientation, 110));
        form.Children.Add(ReportUi.Field("الوجهان", _duplex, 110));
        form.Children.Add(ReportUi.Field("الجودة", _dpi, 110));
        form.Children.Add(_color);
        form.Children.Add(_fit);
        form.Children.Add(ReportUi.Field("إزاحة (مم)", Ui.Row(Ui.Text("أفقي ", 12), _offX, Ui.Text("  رأسي ", 12), _offY, Ui.Muted(Ui.Text("  لتعويض انحراف الطابعة", 11))), 110));

        var side = new StackPanel { Margin = new Thickness(16) };
        side.Children.Add(ReportUi.Section("ملخص المهمة"));
        side.Children.Add(_summary);
        side.Children.Add(_thumb);
        side.Children.Add(ReportUi.Section("ملاحظات وحدود الطابعة"));
        side.Children.Add(_notes);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var right = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left); grid.Children.Add(right);

        var saveReport = Ui.Btn("حفظ الإعدادات لهذا التقرير", () => SavePrefs(_doc.Id), tooltip: "تُحفظ لك وحدك (لا تؤثر على المستخدمين الآخرين)");
        var saveAll = Ui.Btn("افتراضي لكل تقاريري", () => SavePrefs("*"));
        var close = Ui.Btn("إغلاق", () => { if (!_busy || Ui.Confirm("الطباعة جارية. إلغاؤها والإغلاق؟", danger: true)) { Cancel(); Close(); } });
        var bottom = new StackPanel { Margin = new Thickness(16, 0, 16, 12) };
        bottom.Children.Add(_progress);
        bottom.Children.Add(_status);
        bottom.Children.Add(Ui.Row(_print, _cancel, _retry, saveReport, saveAll, close));
        var dock = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom); dock.Children.Add(grid);
        Content = dock;
        Closed += (_, _) => { _cts?.Cancel(); if (_spool is not null && !_busy) PrintRaster.Cleanup(_spool); };
        Loaded += (_, _) => { LoadCapabilities(); _ = Thumb(); };
    }

    private PrintQueue? Queue => (_printers.SelectedItem as ComboBoxItem)?.Tag as PrintQueue;
    private int Dpi => (_dpi.SelectedItem as ComboBoxItem)?.Tag is int d ? d : 300;

    // ------------------------------------------------------------------ printers & capabilities
    private void LoadPrinters()
    {
        try
        {
            using var server = new LocalPrintServer();
            var queues = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]).OrderBy(q => q.FullName).ToList();
            string? def = null;
            try { def = LocalPrintServer.GetDefaultPrintQueue()?.FullName; } catch (PrintQueueException) { /* no default printer */ }
            foreach (var q in queues) _printers.Items.Add(new ComboBoxItem { Content = q.FullName + (q.FullName == def ? "  (الافتراضية)" : ""), Tag = q });
            var wanted = _p.PrinterName ?? def;
            _printers.SelectedItem = _printers.Items.OfType<ComboBoxItem>().FirstOrDefault(i => ((PrintQueue)i.Tag).FullName == wanted) ?? _printers.Items.OfType<ComboBoxItem>().FirstOrDefault();
        }
        catch (Exception ex) when (ex is PrintSystemException or InvalidOperationException or UnauthorizedAccessException)
        {
            _status.Text = "تعذر قراءة الطابعات المثبتة: " + ex.Message;
        }
        if (_printers.Items.Count == 0) { _print.IsEnabled = false; _status.Text = "لا توجد طابعة مثبتة على هذا الجهاز. يمكنك حفظ التقرير PDF من المعاينة."; }
    }

    private void LoadCapabilities()
    {
        _paper.Items.Clear(); _source.Items.Clear(); _duplex.Items.Clear();
        var q = Queue;
        if (q is null) { Validate(); return; }
        try
        {
            var caps = q.GetPrintCapabilities();
            _paper.Items.Add(new ComboBoxItem { Content = "حسب التصميم (" + DesignPaperLabel() + ")", Tag = null });
            foreach (var m in caps.PageMediaSizeCapability.Where(m => m.Width is > 0 && m.Height is > 0))
                _paper.Items.Add(new ComboBoxItem { Content = $"{MediaName(m)} — {m.Width!.Value * 25.4 / 96:0}×{m.Height!.Value * 25.4 / 96:0} مم", Tag = m });
            _paper.SelectedItem = _paper.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is PageMediaSize m && MediaName(m) == _p.PaperSize) ?? _paper.Items[0];
            _source.Items.Add(new ComboBoxItem { Content = "تلقائي (حسب الطابعة)", Tag = null });
            foreach (var b in caps.InputBinCapability) _source.Items.Add(new ComboBoxItem { Content = Bin(b), Tag = b });
            _source.SelectedItem = _source.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is InputBin b && b.ToString() == _p.PaperSource) ?? _source.Items[0];
            _duplex.Items.Add(new ComboBoxItem { Content = "وجه واحد", Tag = Duplexing.OneSided });
            if (caps.DuplexingCapability.Contains(Duplexing.TwoSidedLongEdge)) _duplex.Items.Add(new ComboBoxItem { Content = "وجهان — الحافة الطويلة", Tag = Duplexing.TwoSidedLongEdge });
            if (caps.DuplexingCapability.Contains(Duplexing.TwoSidedShortEdge)) _duplex.Items.Add(new ComboBoxItem { Content = "وجهان — الحافة القصيرة", Tag = Duplexing.TwoSidedShortEdge });
            _duplex.SelectedItem = _duplex.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag?.ToString() == _p.Duplex) ?? _duplex.Items[0];
            _color.IsEnabled = caps.OutputColorCapability.Contains(OutputColor.Color);
            if (!_color.IsEnabled) _color.IsChecked = false;
            _collate.IsEnabled = caps.CollationCapability.Contains(Collation.Collated);
        }
        catch (Exception ex) when (ex is PrintQueueException or PrintSystemException or InvalidOperationException)
        {
            _status.Text = "تعذر قراءة إمكانات الطابعة (قد تكون غير متصلة): " + ex.Message;
        }
        Validate();
    }

    private string DesignPaperLabel()
    {
        var p = _result.Pages.Count > 0 ? _result.Pages[0] : null;
        return p is null ? "-" : $"{_doc.Layout.Page.Paper} {Units.Mm(p.WidthPt):0}×{Units.Mm(p.HeightPt):0} مم";
    }

    private static string MediaName(PageMediaSize m) => m.PageMediaSizeName?.ToString() ?? $"{m.Width:0}x{m.Height:0}";

    private static string Bin(InputBin b) => b switch
    {
        InputBin.AutoSelect => "اختيار تلقائي", InputBin.Cassette => "درج (Cassette)", InputBin.Manual => "تغذية يدوية", InputBin.Tractor => "تغذية مستمرة", _ => b.ToString()
    };

    private void PrinterProperties()
    {
        if (Queue is not { } q) return;
        // the standard dialog hosts the driver's own "Preferences" UI; its ticket becomes the base of our ticket
        var dlg = new PrintDialog { PrintQueue = q, PrintTicket = BuildTicket(q, null).Ticket, UserPageRangeEnabled = false };
        if (dlg.ShowDialog() == true) { _driverTicket = dlg.PrintTicket; _status.Text = "طُبّقت خصائص الطابعة المختارة من نافذة التشغيل."; Validate(); }
    }

    private PrintTicket? _driverTicket;

    private void ShowQueueStatus()
    {
        if (Queue is not { } q) return;
        Ui.Run(() =>
        {
            q.Refresh();
            var flags = new List<string>();
            if (q.IsOffline) flags.Add("غير متصلة");
            if (q.IsInError) flags.Add("في حالة خطأ");
            if (q.IsPaperJammed) flags.Add("انحشار ورق");
            if (q.IsOutOfPaper) flags.Add("نفد الورق");
            if (q.IsTonerLow) flags.Add("الحبر منخفض");
            if (q.IsDoorOpened) flags.Add("الغطاء مفتوح");
            if (q.IsPaused) flags.Add("متوقفة مؤقتاً");
            if (q.NeedUserIntervention) flags.Add("تحتاج تدخلاً");
            var me = Environment.UserName;
            var failed = q.GetPrintJobInfoCollection().Where(j => j.IsInError && string.Equals(j.Submitter, me, StringComparison.OrdinalIgnoreCase)).ToList();
            var msg = $"الطابعة: {q.FullName}\nالحالة: {(flags.Count == 0 ? "جاهزة" : string.Join("، ", flags))}\nالمهام في الطابور: {q.NumberOfJobs}";
            if (failed.Count > 0 && Ui.Confirm(msg + $"\n\nلديك {failed.Count} مهمة متعثرة. حذفها من الطابور؟", "حالة الطابعة", yes: "حذف المهام المتعثرة", no: "إغلاق"))
            {
                foreach (var j in failed) { try { j.Cancel(); } catch (PrintJobException) { /* already gone */ } }
                _status.Text = "حُذفت المهام المتعثرة الخاصة بك.";
            }
            else if (failed.Count == 0) Ui.Info(msg, "حالة الطابعة");
        }, "حالة الطابعة");
    }

    // ------------------------------------------------------------------ ticket & validation
    private (PrintTicket Ticket, List<string> Notes) BuildTicket(PrintQueue q, LayoutOrientation? pageOrientation)
    {
        var notes = new List<string>();
        var t = (_driverTicket ?? q.DefaultPrintTicket ?? new PrintTicket()).Clone();
        t.CopyCount = Math.Clamp(int.TryParse(_copies.Text, out var c) ? c : 1, 1, 999);
        t.Collation = _collate.IsChecked == true ? Collation.Collated : Collation.Uncollated;
        t.OutputColor = _color.IsChecked == true ? OutputColor.Color : OutputColor.Grayscale;
        t.Duplexing = (_duplex.SelectedItem as ComboBoxItem)?.Tag as Duplexing? ?? Duplexing.OneSided;
        if ((_source.SelectedItem as ComboBoxItem)?.Tag is InputBin bin) t.InputBin = bin;
        t.PageResolution = new PageResolution(Dpi, Dpi);
        var forced = (_orientation.SelectedItem as ComboBoxItem)?.Tag as LayoutOrientation?;
        var o = forced ?? pageOrientation ?? (_result.Pages.Count > 0 ? _result.Pages[0].Orientation : LayoutOrientation.Portrait);
        t.PageOrientation = o == LayoutOrientation.Landscape ? PrintOrientation.Landscape : PrintOrientation.Portrait;
        if ((_paper.SelectedItem as ComboBoxItem)?.Tag is PageMediaSize chosen) t.PageMediaSize = chosen;
        else if (_result.Pages.Count > 0)
        {
            var p = _result.Pages[0];
            // media size is always given portrait (short edge first); orientation rotates it
            var w = Math.Min(p.WidthPt, p.HeightPt) * ReportUi.DipPerPt;
            var h = Math.Max(p.WidthPt, p.HeightPt) * ReportUi.DipPerPt;
            var match = SafeCaps(q)?.PageMediaSizeCapability.FirstOrDefault(m => m.Width is { } mw && m.Height is { } mh && Math.Abs(mw - w) < 4 && Math.Abs(mh - h) < 4);
            t.PageMediaSize = match ?? new PageMediaSize(w, h);
            if (match is null) notes.Add("مقاس ورق التصميم غير موجود في قائمة الطابعة؛ أُرسل كمقاس مخصص وقد يستبدله برنامج التشغيل بأقرب مقاس.");
        }
        try
        {
            var merged = q.MergeAndValidatePrintTicket(q.UserPrintTicket ?? q.DefaultPrintTicket, t);
            var v = merged.ValidatedPrintTicket;
            if (v.Duplexing != t.Duplexing) notes.Add("الطابعة لا تدعم الطباعة على الوجهين بالإعداد المختار؛ ستُطبع على وجه واحد.");
            if (v.OutputColor != t.OutputColor && t.OutputColor == OutputColor.Color) notes.Add("الطابعة لا تطبع بالألوان؛ ستُطبع بتدرج الرمادي.");
            if (v.CopyCount != t.CopyCount) notes.Add($"برنامج التشغيل حدّ عدد النسخ إلى {v.CopyCount}.");
            if (v.PageMediaSize?.Width is { } vw && t.PageMediaSize?.Width is { } tw && Math.Abs(vw - tw) > 4) notes.Add($"برنامج التشغيل استبدل مقاس الورق بـ {MediaName(v.PageMediaSize)}؛ فعّل «ملاءمة للمساحة» لتجنب القص.");
            if (v.PageResolution?.X is { } rx && rx != Dpi) notes.Add($"دقة الطابعة الفعلية {rx} نقطة/بوصة.");
            return (v, notes);
        }
        catch (PrintQueueException ex)
        {
            notes.Add("تعذر التحقق من الإعدادات مع برنامج التشغيل: " + ex.Message);
            return (t, notes);
        }
    }

    private static PrintCapabilities? SafeCaps(PrintQueue q, PrintTicket? t = null)
    {
        try { return t is null ? q.GetPrintCapabilities() : q.GetPrintCapabilities(t); }
        catch (Exception ex) when (ex is PrintQueueException or PrintSystemException or InvalidOperationException) { return null; }
    }

    private List<int>? Pages(out string? error)
    {
        error = null;
        try { return PageRange.Parse(_range.Text, _result.Pages.Count, _currentPage); }
        catch (Core.Common.HudHudException ex) { error = ex.UserMessage; return null; }
    }

    private void Validate()
    {
        _notes.Children.Clear();
        var pages = Pages(out var err);
        var copies = int.TryParse(_copies.Text, out var c) && c is >= 1 and <= 999 ? c : 0;
        var q = Queue;
        var ok = pages is { Count: > 0 } && copies > 0 && q is not null && !_busy;
        _summary.Text = q is null ? "اختر طابعة." : err is not null ? "⚠ " + err : copies == 0 ? "⚠ عدد النسخ بين 1 و999."
            : $"{pages!.Count} صفحة × {copies} نسخة = {pages.Count * copies} ورقة{(_duplex.SelectedItem is ComboBoxItem { Tag: Duplexing d } && d != Duplexing.OneSided ? " (على الوجهين)" : "")}\nالطابعة: {q.FullName}\nالجودة: {Dpi} نقطة/بوصة • {(_color.IsChecked == true ? "ملون" : "رمادي")}";
        _print.IsEnabled = ok;
        _print.Content = ok ? $"🖨 طباعة {pages!.Count} صفحة" : "🖨 طباعة";
        if (q is null) return;
        var (ticket, notes) = BuildTicket(q, null);
        // unprintable hardware margins vs. design margins
        var caps = SafeCaps(q, ticket);
        if (caps?.PageImageableArea is { } area && _result.Pages.Count > 0)
        {
            var p = _result.Pages[0];
            var hw = Math.Max(Math.Max(area.OriginWidth, area.OriginHeight), 0) * 25.4 / 96;
            var design = Math.Min(Math.Min(Units.Mm(p.Left), Units.Mm(p.Top)), Math.Min(Units.Mm(p.WidthPt - p.Right), Units.Mm(p.HeightPt - p.Bottom)));
            if (hw > design + 0.2 && _fit.IsChecked != true) notes.Add($"هامش الطابعة غير القابل للطباعة ≈ {hw:0.#} مم أكبر من أصغر هامش في التصميم ({design:0.#} مم): قد يُقص جزء من الحواف. فعّل «ملاءمة للمساحة» أو كبّر الهوامش.");
        }
        if (_result.Pages.Select(x => x.Orientation).Distinct().Count() > 1 && (_orientation.SelectedItem as ComboBoxItem)?.Tag is null)
            notes.Add("التقرير يحتوي صفحات عمودية وأفقية؛ يُرسل اتجاه كل صفحة على حدة (بعض برامج التشغيل تتجاهل ذلك).");
        if (_result.Truncated) notes.Add("البيانات مقتطعة عند الحد الأقصى للسجلات (انظر تنبيهات المعاينة).");
        notes.Add("الطباعة تُرسل صوراً نقطية عالية الدقة مطابقة للمعاينة وملف PDF.");
        foreach (var n in notes) _notes.Children.Add(Ui.Text("• " + n, 12, wrap: true));
    }

    private async Task Thumb()
    {
        if (_result.Pages.Count == 0) return;
        try
        {
            var png = await Task.Run(() => PageRenderer.Images(_result, [Math.Clamp(_currentPage, 0, _result.Pages.Count - 1)], 40).First());
            _thumb.Source = ReportUi.Png(png);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { _thumb.Source = null; }
    }

    private void SavePrefs(string designId)
    {
        Ui.Run(() =>
        {
            _p.PrinterName = Queue?.FullName;
            _p.Copies = int.TryParse(_copies.Text, out var c) ? Math.Clamp(c, 1, 999) : 1;
            _p.Collate = _collate.IsChecked == true; _p.Color = _color.IsChecked == true; _p.FitToPrintableArea = _fit.IsChecked == true;
            _p.Range = string.IsNullOrWhiteSpace(_range.Text) ? "all" : _range.Text.Trim();
            _p.Duplex = (_duplex.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "OneSided";
            _p.PaperSize = (_paper.SelectedItem as ComboBoxItem)?.Tag is PageMediaSize m ? MediaName(m) : null;
            _p.PaperSource = (_source.SelectedItem as ComboBoxItem)?.Tag?.ToString();
            _p.Dpi = Dpi;
            _p.Orientation = (_orientation.SelectedItem as ComboBoxItem)?.Tag as LayoutOrientation?;
            _p.OffsetXMm = double.TryParse(_offX.Text, global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out var ox) ? Math.Clamp(ox, -20, 20) : 0;
            _p.OffsetYMm = double.TryParse(_offY.Text, global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out var oy) ? Math.Clamp(oy, -20, 20) : 0;
            _rs.Library.SavePrintPrefs(_rs.User, designId, _p);
            _status.Text = designId == "*" ? "حُفظت كإعدادات افتراضية لكل تقاريرك." : "حُفظت إعدادات الطباعة لهذا التقرير (لك وحدك).";
        }, "حفظ إعدادات الطباعة");
    }

    // ------------------------------------------------------------------ printing
    private async Task Print()
    {
        if (_busy || Queue is not { } q) return;
        var pages = Pages(out var err);
        if (pages is null || pages.Count == 0) { _status.Text = err ?? "لا توجد صفحات للطباعة."; return; }
        try { _rs.Generator.Authorize(_rs.User, _doc, OutputPurpose.Print); }
        catch (Exception ex) { ErrorHandler.Handle(ex, "الطباعة"); return; }
        _busy = true; _cts = new CancellationTokenSource();
        _print.IsEnabled = false; _retry.Visibility = Visibility.Collapsed; _cancel.Visibility = Visibility.Visible;
        _progress.Visibility = Visibility.Visible; _progress.Value = 0; _progress.Maximum = pages.Count * 2;
        var dpi = Dpi; var ct = _cts.Token;
        _spool = global::System.IO.Path.Combine(AppHost.Paths?.Temp ?? global::System.IO.Path.GetTempPath(), "print-" + Guid.NewGuid().ToString("N"));
        var spool = _spool;
        try
        {
            _status.Text = "تجهيز الصفحات للطباعة…";
            var files = await Task.Run(() => PrintRaster.RenderToFiles(_result, pages, dpi, spool, ct,
                (i, n) => Dispatcher.BeginInvoke(() => { _progress.Value = i; _status.Text = $"تجهيز الصفحة {i} من {n}…"; })), ct);
            var (jobTicket, _) = BuildTicket(q, null);
            var caps = SafeCaps(q, jobTicket);
            var paginator = new RasterPaginator(files, pages.Select(i => _result.Pages[i]).ToList(), _color.IsChecked != true, _fit.IsChecked == true ? caps?.PageImageableArea : null,
                ParseMm(_offX.Text), ParseMm(_offY.Text));
            _writer = PrintQueue.CreateXpsDocumentWriter(q);
            var pageList = pages;
            _writer.WritingPrintTicketRequired += (_, e) =>
            {
                if (e.CurrentPrintTicketLevel == PrintTicketLevel.FixedDocumentSequencePrintTicket) e.CurrentPrintTicket = jobTicket;
                else if (e.CurrentPrintTicketLevel == PrintTicketLevel.FixedPagePrintTicket && e.Sequence >= 1 && e.Sequence <= pageList.Count)
                {
                    var o = _result.Pages[pageList[e.Sequence - 1]].Orientation;
                    var pt = jobTicket.Clone();
                    var forced = (_orientation.SelectedItem as ComboBoxItem)?.Tag as LayoutOrientation?;
                    pt.PageOrientation = (forced ?? o) == LayoutOrientation.Landscape ? PrintOrientation.Landscape : PrintOrientation.Portrait;
                    e.CurrentPrintTicket = pt;
                }
            };
            _writer.WritingProgressChanged += (_, e) => { _progress.Value = pageList.Count + e.Number; _status.Text = $"إرسال الصفحة {e.Number} من {pageList.Count} إلى الطابعة…"; };
            var done = new TaskCompletionSource<System.Windows.Documents.Serialization.WritingCompletedEventArgs>();
            _writer.WritingCompleted += (_, e) => done.TrySetResult(e);
            _writer.WriteAsync(paginator, jobTicket);
            var result = await done.Task;
            if (result.Cancelled) { _status.Text = "أُلغيت الطباعة."; return; }
            if (result.Error is { } wex) throw wex;
            _rs.Generator.AuditOutput(_rs.User, _doc, OutputPurpose.Print, _result.RowCount, $"{q.FullName}; pages {pages.Count}; copies {jobTicket.CopyCount}");
            _status.Text = $"✔ أُرسلت {pages.Count} صفحة إلى «{q.FullName}». تابع حالة الطابعة للتأكد من خروج الورق.";
        }
        catch (OperationCanceledException) { _status.Text = "أُلغيت الطباعة قبل الإرسال."; }
        catch (Exception ex) when (ex is PrintSystemException or PrintQueueException or PrintJobException or InvalidOperationException or global::System.IO.IOException or UnauthorizedAccessException or Core.Common.HudHudException)
        {
            _status.Text = "⚠ فشلت الطباعة: " + ex.Message + " — تحقق من حالة الطابعة ثم أعد المحاولة.";
            _retry.Visibility = Visibility.Visible;
        }
        finally
        {
            _busy = false; _writer = null;
            _cancel.Visibility = Visibility.Collapsed; _progress.Visibility = Visibility.Collapsed;
            // the spooler has its own copy once WriteAsync completes; our temporary rasters are removed
            PrintRaster.Cleanup(spool);
            Validate();
        }
    }

    private static double ParseMm(string s) => double.TryParse(s, global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, -20, 20) : 0;

    private void Cancel()
    {
        _cts?.Cancel();
        try { _writer?.CancelAsync(); }
        catch (InvalidOperationException) { /* nothing in progress */ }
    }
}

/// <summary>Feeds rasterized pages (from temporary files) to the XPS print path, one page in memory at a time.</summary>
internal sealed class RasterPaginator(IReadOnlyList<string> files, IReadOnlyList<PageOut> pages, bool gray, PageImageableArea? fitArea, double offsetXmm, double offsetYmm) : DocumentPaginator
{
    public override bool IsPageCountValid => true;
    public override int PageCount => files.Count;
    public override Size PageSize { get; set; } = new(816, 1056);
    public override IDocumentPaginatorSource Source => null!;

    public override DocumentPage GetPage(int pageNumber)
    {
        var p = pages[pageNumber];
        var size = new Size(p.WidthPt * ReportUi.DipPerPt, p.HeightPt * ReportUi.DipPerPt);
        var bmp = new BitmapImage();
        bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.UriSource = new Uri(files[pageNumber]); bmp.EndInit(); bmp.Freeze();
        BitmapSource src = bmp;
        if (gray) { var g = new FormatConvertedBitmap(bmp, PixelFormats.Gray8, null, 0); g.Freeze(); src = g; }
        var rect = new Rect(new Point(offsetXmm * 96 / 25.4, offsetYmm * 96 / 25.4), size);
        if (fitArea is { } a && a.ExtentWidth > 0 && a.ExtentHeight > 0)
        {
            // scale the whole page into the printable area, keeping the aspect ratio
            var landscape = size.Width > size.Height;
            var ew = landscape ? Math.Max(a.ExtentWidth, a.ExtentHeight) : Math.Min(a.ExtentWidth, a.ExtentHeight);
            var eh = landscape ? Math.Min(a.ExtentWidth, a.ExtentHeight) : Math.Max(a.ExtentWidth, a.ExtentHeight);
            var k = Math.Min(1, Math.Min(ew / size.Width, eh / size.Height));
            var ox = landscape ? a.OriginHeight : a.OriginWidth; var oy = landscape ? a.OriginWidth : a.OriginHeight;
            rect = new Rect(ox + (ew - size.Width * k) / 2 + rect.X, oy + (eh - size.Height * k) / 2 + rect.Y, size.Width * k, size.Height * k);
        }
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) dc.DrawImage(src, rect);
        return new DocumentPage(v, size, new Rect(size), new Rect(size));
    }
}
