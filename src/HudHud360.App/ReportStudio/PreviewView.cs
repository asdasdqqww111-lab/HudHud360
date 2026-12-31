using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Data;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Reporting.Layout;

namespace HudHud360.App.ReportStudio;

public enum PreviewMode { Single, Two, Continuous }

/// <summary>
/// Report preview. Every page shown is a raster of the very same layout result that is written to PDF and sent to the printer
/// (preview = output). Generation runs in the background with progress and cancellation; pages are rasterized lazily.
/// </summary>
public sealed class PreviewView : DockPanel
{
    private readonly ReportServices _rs;
    private ReportDesignDoc _doc;
    private readonly Action<ReportDesignDoc>? _backToDesigner;
    private readonly Dictionary<string, string?> _params;
    private ConditionNode? _extraFilter;
    private LayoutResult? _result;
    private CancellationTokenSource? _cts;
    private int _page;
    private double _zoom = 1.0;
    private PreviewMode _mode = PreviewMode.Single;
    private bool _showMargins, _showBounds;
    private (int Page, Rect Box)? _highlight;
    private readonly Dictionary<(int Page, int Dpi), BitmapSource> _cache = [];
    private readonly SemaphoreSlim _renderGate = new(1, 1);

    private readonly StackPanel _pagesPanel = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(16) };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = new SolidColorBrush(Color.FromRgb(0x5A, 0x5C, 0x60)) };
    private readonly TextBox _pageBox = new() { Width = 46, FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _pageCount = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
    private readonly TextBlock _status = Ui.Text("", 12, muted: true);
    private readonly ProgressBar _progress = new() { Width = 160, Height = 8, IsIndeterminate = true, Visibility = Visibility.Collapsed, Margin = new Thickness(6, 0, 6, 0) };
    private readonly Button _cancel;
    private readonly ListBox _warnings = new() { MaxHeight = 140 };
    private readonly Expander _warningsBox;
    private readonly TextBox _search = new() { Width = 150, ToolTip = "بحث في نص التقرير (Enter للتالي)" };
    private readonly Slider _zoomSlider = new() { Minimum = 0.25, Maximum = 4, Width = 110, Value = 1, VerticalAlignment = VerticalAlignment.Center };
    private int _searchHit = -1;
    private List<(int Page, TextPrim Prim)> _hits = [];

    public PreviewView(ReportServices rs, ReportDesignDoc doc, Action<ReportDesignDoc>? backToDesigner = null, Dictionary<string, string?>? parameters = null, ConditionNode? extraFilter = null)
    {
        _rs = rs; _doc = doc; _backToDesigner = backToDesigner; _extraFilter = extraFilter;
        _params = parameters ?? new(StringComparer.OrdinalIgnoreCase);
        _cancel = Ui.Btn("⏹ إيقاف", () => _cts?.Cancel(), tooltip: "إلغاء إنشاء التقرير");
        _cancel.Visibility = Visibility.Collapsed;
        var table = doc.Layout.Data.TableId is { } tid ? rs.S.Sys.Context.Design.Table(tid) : null;
        var canPrint = table is null || rs.User.Can(table.Id, TablePermission.Print);
        var canExport = table is null || rs.User.Can(table.Id, TablePermission.Export);

        var nav = Ui.Row(
            Ui.Btn("⏮", () => Go(0), tooltip: "الصفحة الأولى"), Ui.Btn("◀", () => Go(_page - 1), tooltip: "السابقة"),
            _pageBox, _pageCount,
            Ui.Btn("▶", () => Go(_page + 1), tooltip: "التالية"), Ui.Btn("⏭", () => Go(int.MaxValue), tooltip: "الأخيرة"));
        _pageBox.KeyDown += (_, e) => { if (e.Key == Key.Enter && int.TryParse(_pageBox.Text, out var p)) Go(p - 1); };
        var modes = ReportUi.Combo([PreviewMode.Single, PreviewMode.Two, PreviewMode.Continuous], _mode,
            m => m switch { PreviewMode.Single => "صفحة واحدة", PreviewMode.Two => "صفحتان", _ => "متصل" }, m => { _mode = m; Show(); });
        _zoomSlider.ValueChanged += (_, e) => { _zoom = Math.Round(e.NewValue, 2); Show(); };
        var zoom = Ui.Row(Ui.Btn("－", () => _zoomSlider.Value = Math.Max(0.25, _zoom - 0.25)), _zoomSlider, Ui.Btn("＋", () => _zoomSlider.Value = Math.Min(4, _zoom + 0.25)),
            Ui.Btn("ملاءمة العرض", FitWidth), Ui.Btn("100%", () => _zoomSlider.Value = 1));
        var overlays = Ui.Row(
            ReportUi.Check("الهوامش", false, v => { _showMargins = v; Show(); }),
            ReportUi.Check("حدود العناصر", false, v => { _showBounds = v; Show(); }));
        _search.KeyDown += (_, e) => { if (e.Key == Key.Enter) Search(); };

        var actions = Ui.Row();
        if (_backToDesigner is not null) actions.Children.Add(Ui.Btn("✎ العودة للمصمم", () => _backToDesigner(_doc), tooltip: "تعديل التصميم ثم معاينته من جديد"));
        actions.Children.Add(Ui.Btn("⟳ تحديث", Generate, tooltip: "إعادة إنشاء التقرير من البيانات الحالية"));
        if (table is not null) actions.Children.Add(Ui.Btn("⏷ تصفية", EditFilter, tooltip: "تصفية إضافية مؤقتة (تتطلب صلاحية التصفية)"));
        if (doc.Layout.Data.Parameters.Count > 0) actions.Children.Add(Ui.Btn("⚙ المعاملات", EditParameters));
        var print = Ui.Btn("🖨 طباعة…", OpenPrintCenter, "Hh.PrimaryButton", "مركز الطباعة: اختيار الطابعة والإعدادات ثم التأكيد");
        print.IsEnabled = canPrint;
        var pdf = Ui.Btn("PDF", ExportPdf, tooltip: "حفظ ملف PDF مطابق للمعاينة");
        var xlsx = Ui.Btn("Excel", () => ExportTabular(OutputPurpose.Xlsx), tooltip: "البيانات والتنسيق الأساسي (لا يطابق التصميم الحر حرفياً)");
        var csv = Ui.Btn("CSV", () => ExportTabular(OutputPurpose.Csv), tooltip: "بيانات فقط مع اختيار الترميز والفاصل");
        pdf.IsEnabled = xlsx.IsEnabled = csv.IsEnabled = canExport;
        if (table is null) xlsx.IsEnabled = csv.IsEnabled = false;
        actions.Children.Add(print); actions.Children.Add(pdf); actions.Children.Add(xlsx); actions.Children.Add(csv);

        var bar1 = new WrapPanel { Margin = new Thickness(8, 6, 8, 2) };
        foreach (var x in new UIElement[] { actions, Sep(), nav, Sep(), modes, Sep(), zoom }) bar1.Children.Add(x);
        var bar2 = new WrapPanel { Margin = new Thickness(8, 0, 8, 6) };
        foreach (var x in new UIElement[] { overlays, Sep(), new TextBlock { Text = "🔍", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) }, _search, Ui.Btn("بحث", Search), Sep(), _progress, _cancel, _status })
            bar2.Children.Add(x);
        _warningsBox = new Expander { Header = "تنبيهات التخطيط", Content = _warnings, Margin = new Thickness(8, 0, 8, 4), Visibility = Visibility.Collapsed };
        _warnings.MouseDoubleClick += (_, _) => { if (_warnings.SelectedItem is ListBoxItem { Tag: int p }) Go(p - 1); };
        var top = new StackPanel { Children = { bar1, bar2, _warningsBox } };
        DockPanel.SetDock(top, Dock.Top);
        Children.Add(top);
        _scroll.Content = _pagesPanel;
        _scroll.ScrollChanged += (_, e) => { if (_mode == PreviewMode.Continuous && Math.Abs(e.VerticalChange) > 0.1) LoadVisible(); };
        Children.Add(_scroll);
        PreviewKeyDown += OnKey;
        Focusable = true;
        Loaded += (_, _) => { if (_result is null) Generate(); };
        Unloaded += (_, _) => _cts?.Cancel();
    }

    private static FrameworkElement Sep() => new Border { Width = 1, Margin = new Thickness(8, 4, 8, 4), Background = Brushes.Gray, Opacity = 0.4 };

    public void Reload(ReportDesignDoc doc) { _doc = doc; _cache.Clear(); Generate(); }

    // ------------------------------------------------------------------ generation
    private void Generate()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _progress.Visibility = _cancel.Visibility = Visibility.Visible;
        _status.Text = "جارٍ إنشاء التقرير…";
        var doc = _doc; var user = _rs.User; var parameters = new Dictionary<string, string?>(_params, StringComparer.OrdinalIgnoreCase); var filter = _extraFilter;
        var dispatcher = Dispatcher;
        _ = Ui.RunAsync(async () =>
        {
            try
            {
                var r = await Task.Run(() => _rs.Generator.Layout(user, new GenerateRequest { Design = doc, Purpose = OutputPurpose.Preview, Parameters = parameters, ExtraFilter = filter }, cts.Token,
                    p => dispatcher.BeginInvoke(() => { if (!cts.IsCancellationRequested) _status.Text = $"{p.Stage}: {p.Rows:N0} سجل" + (p.Pages > 0 ? $" • {p.Pages:N0} صفحة" : ""); })), cts.Token);
                if (cts.IsCancellationRequested) return;
                _result = r; _cache.Clear(); _hits = []; _searchHit = -1; _highlight = null;
                _page = Math.Clamp(_page, 0, Math.Max(0, r.Pages.Count - 1));
                _status.Text = $"{r.Pages.Count:N0} صفحة • {r.RowCount:N0} سجل • {r.Elapsed.TotalSeconds:0.0} ث" + (r.Truncated ? " • ⚠ مقتطع" : "") + (r.Run.FilterDescription is { Length: > 0 } fd ? $" • {fd}" : "");
                ShowWarnings(r);
                Show();
            }
            catch (OperationCanceledException) { _status.Text = "أُلغي إنشاء التقرير."; }
            finally
            {
                if (_cts == cts) _progress.Visibility = _cancel.Visibility = Visibility.Collapsed;
            }
        }, "إنشاء التقرير");
    }

    private void ShowWarnings(LayoutResult r)
    {
        _warnings.Items.Clear();
        foreach (var w in r.Warnings.DistinctBy(w => (w.Kind, w.Message, w.Page)).Take(300))
        {
            var t = new TextBlock { Text = $"{ReportUi.Label(w.Kind)}{(w.Page is { } p ? $" • ص {p}" : "")}: {w.Message}", TextWrapping = TextWrapping.Wrap };
            _warnings.Items.Add(new ListBoxItem { Content = t, Tag = w.Page ?? 0 });
        }
        _warningsBox.Visibility = _warnings.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _warningsBox.Header = $"تنبيهات التخطيط ({_warnings.Items.Count})";
        _warningsBox.IsExpanded = r.Warnings.Any(w => w.Kind is WarningKind.Overflow or WarningKind.Limit or WarningKind.Permission);
    }

    // ------------------------------------------------------------------ display
    private int Dpi => (int)Math.Clamp(Math.Round(96 * _zoom * (PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0) / 12) * 12, 36, 400);

    private void Go(int page)
    {
        if (_result is null || _result.Pages.Count == 0) return;
        _page = Math.Clamp(page, 0, _result.Pages.Count - 1);
        if (_mode == PreviewMode.Continuous && _pagesPanel.Children.Count > _page && _pagesPanel.Children[_page] is FrameworkElement fe)
        {
            fe.BringIntoView();
            UpdatePageBox();
        }
        else Show();
    }

    private void UpdatePageBox()
    {
        _pageBox.Text = (_page + 1).ToString(global::System.Globalization.CultureInfo.InvariantCulture);
        _pageCount.Text = $"/ {_result?.Pages.Count ?? 0}";
    }

    private void Show()
    {
        _pagesPanel.Children.Clear();
        UpdatePageBox();
        if (_result is null) return;
        if (_result.Pages.Count == 0) { _pagesPanel.Children.Add(Ui.Text("لا توجد صفحات.", 14)); return; }
        IEnumerable<int> pages = _mode switch
        {
            PreviewMode.Single => [_page],
            PreviewMode.Two => Enumerable.Range(_page - _page % 2, 2).Where(i => i < _result.Pages.Count),
            _ => Enumerable.Range(0, _result.Pages.Count)
        };
        _pagesPanel.Orientation = _mode == PreviewMode.Two ? Orientation.Horizontal : Orientation.Vertical;
        foreach (var i in pages) _pagesPanel.Children.Add(PageHost(i));
        if (_mode != PreviewMode.Continuous) foreach (var host in _pagesPanel.Children.OfType<Grid>()) _ = Render(host);
        else Dispatcher.BeginInvoke(LoadVisible, global::System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private Grid PageHost(int index)
    {
        var p = _result!.Pages[index];
        var w = p.WidthPt * ReportUi.DipPerPt * _zoom;
        var h = p.HeightPt * ReportUi.DipPerPt * _zoom;
        var g = new Grid { Width = w, Height = h, Margin = new Thickness(10), Background = Brushes.White, Tag = index, FlowDirection = FlowDirection.LeftToRight };
        g.Effect = new global::System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 };
        g.Children.Add(new Image { Stretch = Stretch.Fill });
        var overlay = new Canvas { IsHitTestVisible = false };
        var k = ReportUi.DipPerPt * _zoom;
        if (_showMargins)
            overlay.Children.Add(At(new Rectangle { Width = (p.Right - p.Left) * k, Height = (p.Bottom - p.Top) * k, Stroke = Brushes.DeepSkyBlue, StrokeDashArray = [4, 3], StrokeThickness = 1 }, p.Left * k, p.Top * k));
        if (_showBounds)
            foreach (var grp in p.Items.Where(x => x.ElementId is not null).GroupBy(x => x.ElementId))
            {
                var x0 = grp.Min(x => x.X); var y0 = grp.Min(x => x.Y); var x1 = grp.Max(x => x.X + x.W); var y1 = grp.Max(x => x.Y + x.H);
                var overflow = grp.OfType<TextPrim>().Any(t => t.Overflow);
                overlay.Children.Add(At(new Rectangle { Width = Math.Max(1, (x1 - x0) * k), Height = Math.Max(1, (y1 - y0) * k), Stroke = overflow ? Brushes.Red : Brushes.Orange, StrokeThickness = overflow ? 1.5 : 0.7, Opacity = 0.8 }, x0 * k, y0 * k));
            }
        if (_highlight is { } hl && hl.Page == index)
            overlay.Children.Add(At(new Rectangle { Width = hl.Box.Width * k, Height = hl.Box.Height * k, Fill = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xD7, 0x00)), Stroke = Brushes.Goldenrod }, hl.Box.X * k, hl.Box.Y * k));
        g.Children.Add(overlay);
        g.Children.Add(new TextBlock { Text = $"{index + 1}", Foreground = Brushes.Gray, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -22, 0) });
        return g;
    }

    private static UIElement At(FrameworkElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); return e; }

    private void LoadVisible()
    {
        if (_result is null) return;
        var viewport = new Rect(0, 0, _scroll.ViewportWidth, _scroll.ViewportHeight);
        var first = -1;
        var pendingArrange = false;
        foreach (var host in _pagesPanel.Children.OfType<Grid>())
        {
            if (!host.IsLoaded) continue;
            // Not arranged yet: ActualWidth/Height are still 0, so the Rect below would be
            // Empty and TransformBounds throws "Cannot call this method on the Empty Rect".
            // (LoadVisible is queued at DispatcherPriority.Loaded, before the arrange pass.)
            // Skip now and retry once at Render priority, after layout has run.
            if (host.ActualWidth <= 0 || host.ActualHeight <= 0) { pendingArrange = true; continue; }
            var transform = host.TransformToAncestor(_scroll);
            if (transform is null) continue;
            var r = transform.TransformBounds(new Rect(0, 0, host.ActualWidth, host.ActualHeight));
            var visible = r.IntersectsWith(new Rect(viewport.X, viewport.Y - viewport.Height, viewport.Width, viewport.Height * 3));
            var img = (Image)host.Children[0];
            if (visible) { if (first < 0 && r.Bottom > 0) first = (int)host.Tag; if (img.Source is null) _ = Render(host); }
            else if (img.Source is not null && Math.Abs(r.Top) > viewport.Height * 6) img.Source = null;   // release far pages
        }
        if (pendingArrange) Dispatcher.BeginInvoke(LoadVisible, global::System.Windows.Threading.DispatcherPriority.Render);
        if (first >= 0 && first != _page) { _page = first; UpdatePageBox(); }
    }

    private async Task Render(Grid host)
    {
        var r = _result;
        if (r is null) return;
        var index = (int)host.Tag;
        var dpi = Dpi;
        if (!_cache.TryGetValue((index, dpi), out var bmp))
        {
            await _renderGate.WaitAsync();
            try
            {
                if (!_cache.TryGetValue((index, dpi), out bmp))
                {
                    var png = await Task.Run(() => PageRenderer.Images(r, [index], dpi).First());
                    bmp = ReportUi.Png(png);
                    if (_cache.Count > 40) _cache.Remove(_cache.Keys.First());
                    _cache[(index, dpi)] = bmp;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or global::System.IO.IOException)
            {
                _status.Text = "تعذر رسم الصفحة: " + ex.Message;
                return;
            }
            finally { _renderGate.Release(); }
        }
        if (ReferenceEquals(r, _result)) ((Image)host.Children[0]).Source = bmp;
    }

    private void FitWidth()
    {
        if (_result is not { Pages.Count: > 0 } r) return;
        var w = r.Pages[_page].WidthPt * ReportUi.DipPerPt * (_mode == PreviewMode.Two ? 2 : 1) + 80;
        _zoomSlider.Value = Math.Clamp((_scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : ActualWidth) / w, 0.25, 4);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        switch (e.Key)
        {
            case Key.PageDown: Go(_page + 1); e.Handled = true; break;
            case Key.PageUp: Go(_page - 1); e.Handled = true; break;
            case Key.Home when Keyboard.Modifiers == ModifierKeys.Control: Go(0); e.Handled = true; break;
            case Key.End when Keyboard.Modifiers == ModifierKeys.Control: Go(int.MaxValue); e.Handled = true; break;
            case Key.P when Keyboard.Modifiers == ModifierKeys.Control: OpenPrintCenter(); e.Handled = true; break;
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control: _search.Focus(); e.Handled = true; break;
            case Key.Add when Keyboard.Modifiers == ModifierKeys.Control: _zoomSlider.Value = Math.Min(4, _zoom + 0.25); e.Handled = true; break;
            case Key.Subtract when Keyboard.Modifiers == ModifierKeys.Control: _zoomSlider.Value = Math.Max(0.25, _zoom - 0.25); e.Handled = true; break;
        }
    }

    // ------------------------------------------------------------------ search
    private void Search()
    {
        if (_result is null) return;
        var q = _search.Text.Trim();
        if (q.Length == 0) { _highlight = null; Show(); return; }
        if (_hits.Count == 0 || _searchHit < 0 || _search.Tag as string != q)
        {
            _hits = _result.Pages.SelectMany(p => p.Texts.Where(t => t.Text.Contains(q, StringComparison.OrdinalIgnoreCase)).Select(t => (p.Index, t))).ToList();
            _search.Tag = q; _searchHit = -1;
        }
        if (_hits.Count == 0) { _status.Text = $"لا نتائج لـ «{q}»."; _highlight = null; Show(); return; }
        _searchHit = (_searchHit + 1) % _hits.Count;
        var (page, prim) = _hits[_searchHit];
        _highlight = (page, new Rect(prim.X, prim.Y, prim.W, prim.H));
        _status.Text = $"نتيجة {_searchHit + 1} من {_hits.Count} • صفحة {page + 1}";
        _page = page;
        Show();
        if (_mode == PreviewMode.Continuous && _pagesPanel.Children.Count > page) ((FrameworkElement)_pagesPanel.Children[page]).BringIntoView();
    }

    // ------------------------------------------------------------------ filter / parameters
    private void EditFilter()
    {
        var t = _doc.Layout.Data.TableId is { } tid ? _rs.S.Sys.Context.Design.Table(tid) : null;
        if (t is null) return;
        var res = Runtime.FilterDialog.Edit(_rs.S, t, _extraFilter, "تصفية إضافية للتقرير");
        if (!res.Accepted) return;
        _extraFilter = res.Filter;
        Generate();
    }

    private void EditParameters()
    {
        if (ParametersDialog.Ask(_doc.Layout, _params)) Generate();
    }

    // ------------------------------------------------------------------ outputs
    private void OpenPrintCenter()
    {
        if (_result is null) { Ui.Info("انتظر اكتمال إنشاء المعاينة أولاً."); return; }
        var w = new PrintCenterWindow(_rs, _doc, _result, _page) { Owner = Window.GetWindow(this) };
        w.ShowDialog();
    }

    private void ExportPdf()
    {
        if (_result is null) return;
        var name = ReportGenerator.FileName(_rs.Library.PrintPrefs(_rs.User, _doc.Id).FileNamePattern, _doc, _rs.User.UserName, "pdf");
        var path = Ui.SaveFile("PDF|*.pdf", name, "حفظ التقرير PDF");
        if (path is null) return;
        var r = _result; var doc = _doc; var user = _rs.User;
        _ = Ui.RunAsync(async () =>
        {
            var done = await Ui.Busy(() => _rs.Generator.ExportPdf(user, doc, r, path), "تصدير PDF");
            if (done is not null && Ui.Confirm($"حُفظ الملف في:\n{done}\n\nفتح الملف؟", "تم التصدير", yes: "فتح", no: "إغلاق")) Ui.OpenWithShell(done);
        });
    }

    private void ExportTabular(OutputPurpose purpose)
    {
        CsvOptions? csv = null;
        if (purpose == OutputPurpose.Csv && (csv = CsvDialog.Ask()) is null) return;
        var ext = purpose == OutputPurpose.Xlsx ? "xlsx" : "csv";
        var name = ReportGenerator.FileName(_rs.Library.PrintPrefs(_rs.User, _doc.Id).FileNamePattern, _doc, _rs.User.UserName, ext);
        var path = Ui.SaveFile(purpose == OutputPurpose.Xlsx ? "Excel|*.xlsx" : "CSV|*.csv", name, "تصدير التقرير");
        if (path is null) return;
        var doc = _doc; var user = _rs.User; var parameters = new Dictionary<string, string?>(_params, StringComparer.OrdinalIgnoreCase); var filter = _extraFilter;
        _ = Ui.RunAsync(async () =>
        {
            var done = await Ui.Busy(() => _rs.Generator.Export(user, new GenerateRequest { Design = doc, Purpose = purpose, Parameters = parameters, ExtraFilter = filter }, path, csv), "تصدير التقرير");
            if (done is null) return;
            var note = purpose == OutputPurpose.Xlsx ? "\n\nملاحظة: Excel يحفظ البيانات والتنسيق الأساسي، ولا يطابق التصميم الحر حرفياً (استخدم PDF للمطابقة)." : "";
            if (Ui.Confirm($"حُفظ الملف في:\n{done}{note}\n\nفتح الملف؟", "تم التصدير", yes: "فتح", no: "إغلاق")) Ui.OpenWithShell(done);
        });
    }
}

/// <summary>Run-time parameters of a report (validated by the engine; never SQL).</summary>
internal static class ParametersDialog
{
    public static bool Ask(ReportLayout l, Dictionary<string, string?> values)
    {
        if (l.Data.Parameters.Count == 0) return true;
        var dlg = new FormDialog("معاملات التقرير", 460, "تشغيل");
        var editors = new Dictionary<string, Func<string?>>();
        foreach (var p in l.Data.Parameters.Where(p => p.Kind != ParameterKind.CurrentUser))
        {
            var current = values.GetValueOrDefault(p.Name) ?? p.Default;
            var label = p.Label + (p.Required ? " *" : "");
            switch (p.Kind)
            {
                case ParameterKind.Choice:
                {
                    var c = new ComboBox { IsEditable = false };
                    c.Items.Add("");
                    foreach (var ch in p.Choices) c.Items.Add(ch);
                    c.SelectedItem = current ?? "";
                    dlg.Add(label, c);
                    editors[p.Name] = () => c.SelectedItem as string;
                    break;
                }
                case ParameterKind.Date:
                {
                    var d = new DatePicker { SelectedDate = DateTime.TryParse(current, out var dt) ? dt : null };
                    dlg.Add(label, d);
                    editors[p.Name] = () => d.SelectedDate?.ToString("yyyy-MM-dd", global::System.Globalization.CultureInfo.InvariantCulture);
                    break;
                }
                case ParameterKind.DateRange:
                {
                    var parts = (current ?? "").Split("..", 2);
                    var a = new DatePicker { SelectedDate = DateTime.TryParse(parts[0], out var d1) ? d1 : null };
                    var b = new DatePicker { SelectedDate = parts.Length > 1 && DateTime.TryParse(parts[1], out var d2) ? d2 : null };
                    dlg.Add(label + " — من", a); dlg.Add("إلى", b);
                    editors[p.Name] = () =>
                    {
                        var s1 = a.SelectedDate?.ToString("yyyy-MM-dd", global::System.Globalization.CultureInfo.InvariantCulture) ?? "";
                        var s2 = b.SelectedDate?.ToString("yyyy-MM-dd", global::System.Globalization.CultureInfo.InvariantCulture) ?? "";
                        return s1.Length == 0 && s2.Length == 0 ? null : $"{s1}..{s2}";
                    };
                    break;
                }
                default:
                {
                    var tb = new TextBox { Text = current ?? "" };
                    dlg.Add(label, tb);
                    editors[p.Name] = () => tb.Text.Trim().Length == 0 ? null : tb.Text.Trim();
                    break;
                }
            }
        }
        dlg.Validate = () =>
        {
            foreach (var p in l.Data.Parameters.Where(p => p.Required && p.Kind != ParameterKind.CurrentUser))
                if (editors.TryGetValue(p.Name, out var get) && string.IsNullOrWhiteSpace(get())) return $"المعامل «{p.Label}» مطلوب.";
            foreach (var p in l.Data.Parameters.Where(p => p.Kind == ParameterKind.Number))
                if (editors.TryGetValue(p.Name, out var get) && get() is { } v && !decimal.TryParse(v, global::System.Globalization.NumberStyles.Number, global::System.Globalization.CultureInfo.InvariantCulture, out _)) return $"«{p.Label}» يجب أن يكون رقماً.";
            return null;
        };
        if (dlg.ShowDialog() != true) return false;
        foreach (var (k, get) in editors) values[k] = get();
        return true;
    }
}

/// <summary>Explicit CSV encoding and delimiter (spec §19).</summary>
internal static class CsvDialog
{
    public static CsvOptions? Ask()
    {
        var o = new CsvOptions();
        var dlg = new FormDialog("خيارات CSV", 420, "تصدير");
        dlg.Add("الترميز", ReportUi.Combo(["utf-8-bom", "utf-8", "utf-16", "windows-1256"], o.Encoding,
            e => e switch { "utf-8-bom" => "UTF-8 مع BOM (مناسب لـ Excel)", "utf-8" => "UTF-8 بدون BOM", "utf-16" => "UTF-16 LE", _ => "Windows-1256 (عربي ANSI)" }, e => o.Encoding = e));
        dlg.Add("الفاصل", ReportUi.Combo([',', ';', '\t', '|'], o.Delimiter, d => d switch { ',' => "فاصلة ,", ';' => "فاصلة منقوطة ;", '\t' => "جدولة (Tab)", _ => "خط عمودي |" }, d => o.Delimiter = d));
        dlg.Add("", ReportUi.Check("تضمين صف العناوين", true, v => o.IncludeHeader = v));
        dlg.AddElement(Ui.Text("CSV يحفظ البيانات فقط: لا تنسيق ولا صور ولا إجماليات. القيم التي تبدأ بـ = + - @ تُسبق بعلامة ' لمنع تنفيذها كصيغ.", 11, muted: true, wrap: true));
        return dlg.ShowDialog() == true ? o : null;
    }
}
