using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HudHud360.App.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.App.Manager;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Engines.Records;

namespace HudHud360.App.Runtime;

/// <summary>Editor control for one field. Covers all 30 field types; values are exchanged in the formats FieldValues.Normalize accepts.</summary>
public sealed class FieldEditor
{
    public FieldDef Field { get; }
    public FrameworkElement Element { get; private set; } = null!;
    public event Action? Changed;
    /// <summary>Attachment ids uploaded by this editor before the record existed (linked after the first save).</summary>
    public List<string> PendingAttachments { get; } = [];

    private Func<object?> _get = () => null;
    private Func<object?>? _commit;
    private Action<object?> _set = _ => { };
    private Action<bool> _readOnly = _ => { };
    private readonly SystemSession _s;
    private readonly TableDef _table;
    private bool _suspend;

    public object? Value { get => _get(); set { _suspend = true; try { _set(value); } finally { _suspend = false; } } }
    public bool ReadOnly { set => _readOnly(value || Computed); }
    /// <summary>Final value for saving (performs deferred work such as storing a drawn signature as an attachment).</summary>
    public object? CommitAndGet() => (_commit ?? _get)();
    public bool Computed => Field.Type is FieldType.AutoNumber or FieldType.Calculated or FieldType.Formula || Field.ReadOnly;

    private void Raise() { if (!_suspend) Changed?.Invoke(); }

    /// <summary>True when the form/table requires a value: empty placeholders ("", "— بدون —")
    /// are then not offered, so users cannot pick a null the save validation would reject.</summary>
    public bool IsRequired { get; }

    public FieldEditor(SystemSession s, TableDef table, FieldDef f, bool required = false)
    {
        _s = s; _table = table; Field = f;
        IsRequired = required || f.Required;
        Build();
        if (Computed) ReadOnly = true;
        if (f.Settings.HelpText is { } help) Element.ToolTip = help;
    }

    private static string Text(object? v) => Values.Text(v);

    private void Build()
    {
        var f = Field;
        switch (f.Type)
        {
            case FieldType.ShortText or FieldType.Email or FieldType.Phone or FieldType.Url or FieldType.GeoLocation or FieldType.Barcode:
            {
                var tb = new TextBox { MaxLength = f.Settings.MaxLength ?? 0 };
                if (f.Type is FieldType.Email or FieldType.Url or FieldType.Phone or FieldType.GeoLocation) tb.FlowDirection = FlowDirection.LeftToRight;
                if (f.Type == FieldType.GeoLocation) tb.ToolTip = "خط العرض، خط الطول — مثال: 15.3694,44.1910";
                tb.TextChanged += (_, _) => Raise();
                Element = tb; _get = () => tb.Text; _set = v => tb.Text = Text(v); _readOnly = r => tb.IsReadOnly = r;
                break;
            }
            case FieldType.QrCode:
            {
                var tb = new TextBox(); var img = new Image { Width = 72, Height = 72, Margin = new Thickness(6, 0, 0, 0) };
                tb.TextChanged += (_, _) => { img.Source = CodeImage.Render(tb.Text, true, 160); Raise(); };
                var dp = new DockPanel(); DockPanel.SetDock(img, Dock.Left); dp.Children.Add(img); dp.Children.Add(tb);
                Element = dp; _get = () => tb.Text; _set = v => tb.Text = Text(v); _readOnly = r => tb.IsReadOnly = r;
                break;
            }
            case FieldType.LongText:
            {
                var tb = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = f.Settings.MaxLength ?? 0, VerticalContentAlignment = VerticalAlignment.Top };
                if (f.Settings.PresetNumber is 15 or 17 or 18 or >=531 and <=550 or >=553 and <=567 or >=718 and <=720) { tb.FlowDirection=FlowDirection.LeftToRight;tb.FontFamily=new System.Windows.Media.FontFamily("Consolas"); }
                if(f.Settings.PresetNumber is 20 or 21)
                {
                    var counter=new TextBlock{HorizontalAlignment=HorizontalAlignment.Left};
                    void Recount()=>counter.Text=(f.Settings.PresetNumber==20?new System.Globalization.StringInfo(tb.Text).LengthInTextElements:tb.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Length).ToString();
                    tb.TextChanged+=(_,_)=>Recount();Recount();
                    var box=new DockPanel();DockPanel.SetDock(counter,Dock.Bottom);box.Children.Add(counter);box.Children.Add(tb);Element=box;
                }
                else Element=tb;
                tb.TextChanged += (_, _) => Raise();
                _get = () => tb.Text; _set = v => tb.Text = Text(v); _readOnly = r => tb.IsReadOnly = r;
                break;
            }
            case FieldType.RichText: BuildRichText(); break;
            case FieldType.Secret:
            {
                var pb = new PasswordBox();
                pb.PasswordChanged += (_, _) => Raise();
                Element = pb; _get = () => pb.Password; _set = v => pb.Password = Text(v); _readOnly = r => pb.IsEnabled = !r;
                break;
            }
            case FieldType.Integer or FieldType.Decimal or FieldType.Money or FieldType.Percent:
            {
                var tb = new TextBox { FlowDirection = FlowDirection.LeftToRight, HorizontalContentAlignment = HorizontalAlignment.Right };
                var suffix = f.Type == FieldType.Money ? f.Settings.CurrencySymbol ?? "" : f.Type == FieldType.Percent ? "%" : "";
                tb.TextChanged += (_, _) => Raise();
                Element = suffix.Length > 0 ? WithSuffix(tb, suffix) : tb;
                _get = () => string.IsNullOrWhiteSpace(tb.Text) ? null : Lexer_NormalizeDigits(tb.Text.Replace(",", "").Trim());
                _set = v => tb.Text = v is null ? "" : Values.TryNumber(v, out var d) ? d.ToString(CultureInfo.InvariantCulture) : Text(v);
                _readOnly = r => tb.IsReadOnly = r;
                break;
            }
            case FieldType.Duration:
            {
                var tb = new TextBox { FlowDirection = FlowDirection.LeftToRight, ToolTip = "المدة بصيغة س:د:ث (مثال 01:30:00)" };
                tb.TextChanged += (_, _) => Raise();
                Element = WithSuffix(tb, "س:د:ث");
                _get = () => string.IsNullOrWhiteSpace(tb.Text) ? null : tb.Text.Trim();
                _set = v => tb.Text = v is null || Values.IsEmpty(v) ? "" : Values.TryNumber(v, out var secs) ? TimeSpan.FromSeconds((double)secs).ToString(@"hh\:mm\:ss") : Text(v);
                _readOnly = r => tb.IsReadOnly = r;
                break;
            }
            case FieldType.Date:
            {
                var dp = new DatePicker { SelectedDateFormat = DatePickerFormat.Short, MaxWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
                dp.SelectedDateChanged += (_, _) => Raise();
                Element = dp; _get = () => dp.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                _set = v => dp.SelectedDate = Values.TryDate(v, out var d) ? d : null; _readOnly = r => dp.IsEnabled = !r;
                break;
            }
            case FieldType.DateTime:
            {
                var dp = new DatePicker { Width = 150, MaxWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
                var tm = new TextBox { Width = 70, FlowDirection = FlowDirection.LeftToRight, ToolTip = "الوقت HH:mm" };
                dp.SelectedDateChanged += (_, _) => Raise(); tm.TextChanged += (_, _) => Raise();
                Element = new StackPanel { Orientation = Orientation.Horizontal, Children = { dp, tm } };
                _get = () =>
                {
                    if (dp.SelectedDate is not { } d) return null;
                    var t = TimeSpan.TryParse(tm.Text, CultureInfo.InvariantCulture, out var ts) ? ts : TimeSpan.Zero;
                    return d.Date.Add(t).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                };
                _set = v => { if (Values.TryDate(v, out var d)) { dp.SelectedDate = d.Date; tm.Text = d.ToString("HH:mm"); } else { dp.SelectedDate = null; tm.Text = ""; } };
                _readOnly = r => { dp.IsEnabled = !r; tm.IsReadOnly = r; };
                break;
            }
            case FieldType.Time:
            {
                var tb = new TextBox { FlowDirection = FlowDirection.LeftToRight, Width = 90, HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "HH:mm" };
                tb.TextChanged += (_, _) => Raise();
                Element = tb; _get = () => string.IsNullOrWhiteSpace(tb.Text) ? null : tb.Text.Trim();
                _set = v => tb.Text = TimeSpan.TryParse(Text(v), CultureInfo.InvariantCulture, out var t) ? t.ToString(@"hh\:mm") : Text(v);
                _readOnly = r => tb.IsReadOnly = r;
                break;
            }
            case FieldType.Boolean:
            {
                var cb = new CheckBox { Content = "نعم" };
                cb.Checked += (_, _) => Raise(); cb.Unchecked += (_, _) => Raise();
                Element = cb; _get = () => cb.IsChecked == true; _set = v => cb.IsChecked = Values.Truthy(v); _readOnly = r => cb.IsEnabled = !r;
                break;
            }
            case FieldType.SingleChoice:
            {
                var combo = new ComboBox{IsEditable=f.Settings.PresetNumber==102,IsTextSearchEnabled=true,StaysOpenOnEdit=true};
                if (!IsRequired) combo.Items.Add("");
                foreach (var c in f.Settings.Choices) combo.Items.Add(c);
                combo.SelectionChanged += (_, _) => Raise();
                if(combo.IsEditable)combo.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,new TextChangedEventHandler((_,_)=>Raise()));
                Element = combo; _get = () => combo.IsEditable?combo.Text:combo.SelectedItem as string is { Length: > 0 } x ? x : null;
                _set = v => { var t = Text(v); if (t.Length > 0 && !combo.Items.Contains(t)) combo.Items.Add(t); combo.SelectedItem = t; };
                _readOnly = r => combo.IsEnabled = !r;
                break;
            }
            case FieldType.MultiChoice:
            {
                var wrap = new WrapPanel();
                foreach (var c in f.Settings.Choices) { var cb = new CheckBox { Content = c, Margin = new Thickness(0, 2, 12, 2) }; cb.Checked += (_, _) => Raise(); cb.Unchecked += (_, _) => Raise(); wrap.Children.Add(cb); }
                Element = wrap;
                _get = () => { var sel = wrap.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Content).ToList(); return sel.Count == 0 ? null : sel; };
                _set = v =>
                {
                    var items = ParseList(v);
                    foreach (var cb in wrap.Children.OfType<CheckBox>()) cb.IsChecked = items.Contains((string)cb.Content);
                };
                _readOnly = r => wrap.IsEnabled = !r;
                break;
            }
            case FieldType.Rating:
            {
                var max = Math.Clamp(f.Settings.RatingMax, 1, 10); var current = 0;
                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                var stars = new List<Button>();
                void Paint() { for (var i = 0; i < stars.Count; i++) stars[i].Content = i < current ? "★" : "☆"; }
                for (var i = 1; i <= max; i++)
                {
                    var n = i;
                    var b = new Button { Content = "☆", Padding = new Thickness(4, 0, 4, 0), MinHeight = 26, FontSize = 18, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
                    b.SetResourceReference(Control.ForegroundProperty, "Hh.PrimaryText");
                    b.Click += (_, _) => { current = current == n ? 0 : n; Paint(); Raise(); };
                    stars.Add(b); panel.Children.Add(b);
                }
                Element = panel; _get = () => current == 0 ? null : current;
                _set = v => { current = Values.TryNumber(v, out var d) ? (int)d : 0; Paint(); };
                _readOnly = r => panel.IsEnabled = !r;
                break;
            }
            case FieldType.Color:
            {
                var cp = new ColorPicker(null); var has = false;
                cp.Changed += _ => { has = true; Raise(); };
                Element = cp; _get = () => has ? cp.Value : null; _set = v => { var t = Text(v); has = t.Length > 0; if (has) cp.Value = t; };
                _readOnly = r => cp.IsEnabled = !r;
                break;
            }
            case FieldType.Relation: BuildRelation(); break;
            case FieldType.Image or FieldType.File: BuildAttachment(f.Type == FieldType.Image); break;
            case FieldType.Signature: BuildSignature(); break;
            default: // AutoNumber, Calculated, Formula
            {
                var tb = new TextBox { IsReadOnly = true, ToolTip = "تُحسب القيمة تلقائياً عند الحفظ" };
                Element = tb; _get = () => null; _set = v => tb.Text = FieldValues_Display(v); _readOnly = _ => tb.IsReadOnly = true;
                break;
            }
        }
    }

    private string FieldValues_Display(object? v) => Core.Validation.FieldValues.Display(Field, v, _s.Sys.Context.Display);
    private static string Lexer_NormalizeDigits(string s)
    {
        var chars = s.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (chars[i] is >= '\u0660' and <= '\u0669') chars[i] = (char)('0' + chars[i] - '\u0660');
            else if (chars[i] == '٫') chars[i] = '.';
        return new string(chars);
    }

    public static List<string> ParseList(object? v) => v switch
    {
        null => [],
        IEnumerable<string> l => l.ToList(),
        _ when Text(v).StartsWith('[') => System.Text.Json.JsonSerializer.Deserialize<List<string>>(Text(v)) ?? [],
        _ => Text(v).Split([',', '،', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList()
    };

    private static FrameworkElement WithSuffix(FrameworkElement e, string suffix)
    {
        var dp = new DockPanel();
        var t = Ui.Text(suffix, 12, muted: true); t.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(t, Dock.Left);
        dp.Children.Add(t); dp.Children.Add(e);
        return dp;
    }

    private void BuildRichText()
    {
        var rtb = new RichTextBox { MinHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AcceptsTab = true };
        rtb.SetResourceReference(Control.BackgroundProperty, "Hh.Bg"); rtb.SetResourceReference(Control.ForegroundProperty, "Hh.Text");
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, cmd) in new[] { ("B", EditingCommands.ToggleBold), ("I", EditingCommands.ToggleItalic), ("U", EditingCommands.ToggleUnderline), ("•", EditingCommands.ToggleBullets), ("1.", EditingCommands.ToggleNumbering) })
        {
            var b = new Button { Content = label, Command = cmd, CommandTarget = rtb, Padding = new Thickness(8, 0, 8, 0), MinHeight = 24 };
            bar.Children.Add(b);
        }
        rtb.TextChanged += (_, _) => Raise();
        Element = new DockPanel { Children = { bar, rtb } };
        DockPanel.SetDock(bar, Dock.Top);
        _get = () =>
        {
            var range = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            if (string.IsNullOrWhiteSpace(range.Text)) return null;
            using var ms = new MemoryStream(); range.Save(ms, DataFormats.Rtf);
            return System.Text.Encoding.UTF8.GetString(ms.ToArray());
        };
        _set = v =>
        {
            rtb.Document.Blocks.Clear();
            var t = Text(v);
            if (t.Length == 0) return;
            var range = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            if (t.StartsWith(@"{\rtf", StringComparison.Ordinal)) { using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(t)); range.Load(ms, DataFormats.Rtf); }
            else range.Text = t;
        };
        _readOnly = r => rtb.IsReadOnly = r;
    }

    /// <summary>Plain text of an RTF value (used in lists/grids).</summary>
    public static string RtfToPlain(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf) || !rtf.StartsWith(@"{\rtf", StringComparison.Ordinal)) return rtf ?? "";
        var doc = new FlowDocument();
        var range = new TextRange(doc.ContentStart, doc.ContentEnd);
        using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(rtf));
        try { range.Load(ms, DataFormats.Rtf); }
        catch (ArgumentException) { return "(نص منسق)"; }
        return range.Text.Replace("\r\n", " ").Trim();
    }

    private void BuildRelation()
    {
        var target = Field.Settings.RelationTableId is { } tid ? _s.Sys.Context.Design.Table(tid) : null;
        // LookupComboBox (Phase 2): instant Arabic-aware filtering, pinned "+ إضافة جديد", F2/F3/Alt+↓.
        var lookup = new LookupComboBox
        {
            IsRequired = IsRequired,
            EntityName = target?.DisplayName ?? "سجل",
            CanAddNew = target is not null && _s.User.Can(target.Id, Domain.Security.TablePermission.Add),
            ToolTip = "اختيار سريع — اكتب للفلترة الفورية، F2 لفتح البطاقة، F3 للبحث المتقدم، Alt+↓ للقائمة"
        };
        var pick = new Button { ToolTip = "بحث واختيار متقدم (F3)", Width = 32, Height = 32, MinWidth = 32, MinHeight = 32, Padding = new Thickness(6), Content = UiKit.Icon("search", 16) };
        var open = new Button { ToolTip = "فتح السجل المرتبط (F2)", Width = 32, Height = 32, MinWidth = 32, MinHeight = 32, Padding = new Thickness(6), Content = UiKit.Icon("external-link", 16) };
        long? current = null;
        var entries = new List<LookupEntry>();
        var loadedIds = new HashSet<long>();
        void Load()
        {
            entries.Clear();
            loadedIds.Clear();
            if (target is not null && _s.User.Can(target.Id, Domain.Security.TablePermission.View))
            {
                var display = DisplayFieldOf(target);
                var rows = _s.Sys.Records.List(_s.User, new RecordQuery { Table = target, Limit = 500, IncludeLookups = false, Sort = display is null ? [] : [new Domain.Logic.SortSpec { Path = display.Name }] }).Rows;
                foreach (var r in rows)
                {
                    var id = Convert.ToInt64(r[SystemColumns.Id]);
                    entries.Add(new LookupEntry(id, RowTitle(target, r)));
                    loadedIds.Add(id);
                }
            }
            lookup.SetEntries(entries);
            current = lookup.SelectedId;
        }
        void Select(long? id)
        {
            if (id is not null && target is not null && !loadedIds.Contains(id.Value))
            {
                // Id outside the loaded window (e.g. just created): fetch and append, matching prior behaviour.
                var row = _s.Sys.Records.Get(_s.User, target, id.Value);
                if (row is not null)
                {
                    var entry = new LookupEntry(id.Value, RowTitle(target, row));
                    entries.Add(entry);
                    loadedIds.Add(id.Value);
                    lookup.SetEntries(entries, id.Value);
                    current = id;
                    return;
                }
            }
            if (id is null && IsRequired && entries.Count > 0) id = entries[0].Id;
            lookup.SelectedId = id;
            current = lookup.SelectedId;
        }
        void OpenCard() => Ui.Run(() => { if (target is not null && current is { } id) RecordFormWindow.Open(_s, target, id, null); });
        void AdvancedSearch() => Ui.Run(() =>
        {
            if (target is null) return;
            var id = RecordPicker.Pick(_s, target);
            if (id is not null) Select(id);
        });
        Load();
        lookup.ValueChanged += id => { current = id; Raise(); };
        lookup.AddNewRequested += () => Ui.Run(() =>
        {
            if (target is null) return;
            var newId = RecordFormWindow.Open(_s, target, null, null);
            if (newId is not null) { Load(); Select(newId); }
        }, "إضافة سجل جديد");
        lookup.OpenRequested += OpenCard;
        lookup.AdvancedSearchRequested += AdvancedSearch;
        pick.Click += (_, _) => AdvancedSearch();
        open.Click += (_, _) => OpenCard();
        var dp = new DockPanel();
        DockPanel.SetDock(open, Dock.Left); DockPanel.SetDock(pick, Dock.Left);
        dp.Children.Add(open); dp.Children.Add(pick); dp.Children.Add(lookup);
        Element = dp;
        _get = () => current;
        _set = v => Select(Values.TryNumber(v, out var d) ? (long)d : null);
        _readOnly = r => { lookup.IsEnabled = !r; pick.IsEnabled = !r; };
    }

    public static FieldDef? DisplayFieldOf(TableDef t) => t.DisplayField ?? t.OrderedFields.FirstOrDefault(f => f.Type == FieldType.ShortText);

    public static string RowTitle(TableDef t, IReadOnlyDictionary<string, object?> row)
    {
        var f = DisplayFieldOf(t);
        var id = row.TryGetValue(SystemColumns.Id, out var i) ? i : null;
        return f is not null && row.TryGetValue(f.Name, out var v) && !Values.IsEmpty(v) ? Text(v) : $"{t.DisplayName} #{id}";
    }

    private void BuildAttachment(bool image)
    {
        string? id = null;
        var preview = new Image { Height = 90, MaxWidth = 160, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Right, Visibility = image ? Visibility.Visible : Visibility.Collapsed };
        var name = Ui.Text("لا يوجد ملف", 12, muted: true);
        var choose = new Button { Content = image ? "اختيار صورة…" : "اختيار ملف…" };
        var openBtn = new Button { Content = "فتح" };
        var clear = new Button { Content = "إزالة" };
        void Show()
        {
            var info = id is null ? null : _s.Sys.Attachments.Get(id);
            name.Text = info?.FileName ?? (id is null ? "لا يوجد ملف" : "المرفق غير موجود");
            preview.Source = image && info is not null ? Ui.LoadFile(_s.Sys.Attachments.FullPath(info)) : null;
            openBtn.IsEnabled = info is not null;
        }
        choose.Click += (_, _) => Ui.Run(() =>
        {
            var exts = Field.Settings.AllowedExtensions.Count > 0 ? string.Join(";", Field.Settings.AllowedExtensions.Select(e => "*" + (e.StartsWith('.') ? e : "." + e))) : image ? "*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp" : "*.*";
            var path = Ui.OpenFile($"الملفات المسموحة|{exts}");
            if (path is null) return;
            var a = _s.Sys.Attachments.Add(_s.User, path, _table.Id, CurrentRecordId, Field.Id);
            if (CurrentRecordId is null) PendingAttachments.Add(a.Id);
            id = a.Id; Show(); Raise();
        }, "رفع مرفق");
        openBtn.Click += (_, _) => Ui.Run(() => { if (id is not null) Ui.OpenWithShell(_s.Sys.Attachments.Open(_s.User, id)); });
        clear.Click += (_, _) => { id = null; Show(); Raise(); };
        Element = new StackPanel { Children = { preview, Ui.Row(choose, openBtn, clear, name) } };
        _get = () => id; _set = v => { id = Values.IsEmpty(v) ? null : Text(v); Show(); };
        _readOnly = r => { choose.IsEnabled = !r; clear.IsEnabled = !r; };
    }

    /// <summary>Set by the form so uploads can be attached to the record when it already exists.</summary>
    public long? CurrentRecordId { get; set; }

    private void BuildSignature()
    {
        string? id = null; var dirty = false;
        var ink = new InkCanvas { Height = 130, Background = Brushes.White, DefaultDrawingAttributes = new DrawingAttributes { Color = Colors.Black, Width = 2.2, Height = 2.2, FitToCurve = true } };
        var img = new Image { Height = 130, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        var clear = new Button { Content = "مسح التوقيع" };
        ink.StrokeCollected += (_, _) => { dirty = true; Raise(); };
        clear.Click += (_, _) => { ink.Strokes.Clear(); id = null; img.Visibility = Visibility.Collapsed; ink.Visibility = Visibility.Visible; dirty = false; Raise(); };
        var border = new Border { BorderThickness = new Thickness(1), Child = new Grid { Children = { ink, img } } };
        border.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        Element = new StackPanel { Children = { border, clear } };
        _get = () => dirty ? (ink.Strokes.Count == 0 ? null : "(توقيع جديد)") : id;
        _commit = () =>
        {
            if (!dirty) return id;
            if (ink.Strokes.Count == 0) return null;
            var rtb = new RenderTargetBitmap(Math.Max(1, (int)ink.ActualWidth), Math.Max(1, (int)ink.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(ink);
            var tmp = Path.Combine(Path.GetTempPath(), $"signature_{Guid.NewGuid():N}.png");
            using (var fs = File.Create(tmp)) { var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb)); enc.Save(fs); }
            try
            {
                var a = _s.Sys.Attachments.Add(_s.User, tmp, _table.Id, CurrentRecordId, Field.Id);
                if (CurrentRecordId is null) PendingAttachments.Add(a.Id);
                id = a.Id; dirty = false;
            }
            finally { File.Delete(tmp); }
            return id;
        };
        _set = v =>
        {
            id = Values.IsEmpty(v) ? null : Text(v); dirty = false; ink.Strokes.Clear();
            var info = id is null ? null : _s.Sys.Attachments.Get(id);
            img.Source = info is null ? null : Ui.LoadFile(_s.Sys.Attachments.FullPath(info));
            img.Visibility = img.Source is null ? Visibility.Collapsed : Visibility.Visible;
            ink.Visibility = img.Source is null ? Visibility.Visible : Visibility.Collapsed;
        };
        _readOnly = r => { ink.IsEnabled = !r; clear.IsEnabled = !r; };
    }
}
