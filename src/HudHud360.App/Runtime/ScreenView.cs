using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using HudHud360.App.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Actions;

namespace HudHud360.App.Runtime;

/// <summary>Record selection published by a data component (grid, list, tree, kanban, calendar...).</summary>
public sealed class SelectionSource(TableDef table)
{
    public TableDef Table { get; } = table;
    public long? Id { get; private set; }
    public List<long> Ids { get; private set; } = [];
    public event Action<long?>? Changed;
    public void Set(long? id, IEnumerable<long>? ids = null)
    {
        Id = id; Ids = ids?.ToList() ?? (id is { } i ? [i] : []);
        Changed?.Invoke(id);
    }
}

/// <summary>Renders a ScreenDef into live WPF controls bound to real data. Hosts the screen's variables,
/// named components, selection sources and the "current form" used by actions.</summary>
public sealed partial class ScreenView : Grid
{
    private readonly SystemSession _s;
    private readonly IActionHost _host;
    public ScreenDef Def { get; }
    public Dictionary<string, object?> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<Task>> _refreshers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Action<ConditionNode?, string?>> _filters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SelectionSource> _selections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _componentTables = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Action> _bindings = [];
    private SelectionSource? _lastSelection;
    public RecordFormPanel? CurrentForm { get; private set; }
    public string Caption => Def.ToString();
    private bool _loaded;

    public ScreenView(SystemSession s, ScreenDef def, IActionHost host, ActionContext? openedWith = null)
    {
        _s = s; Def = def; _host = host;
        if (openedWith is not null)
        {
            foreach (var (k, v) in openedWith.Variables) Variables[k] = v;
            if (openedWith.RecordId is { } rid) Variables["RecordId"] = rid;
            foreach (var (k, v) in openedWith.Record) Variables.TryAdd("Record_" + k, v);
        }
        Variables["UserName"] = s.User.UserName;
        Variables["UserDisplayName"] = s.User.User.DisplayName;
        if (def.Background is { } bg) Background = ThemeService.Brush(bg, Colors.Transparent);
        Children.Add(RenderChildren(def.Components, def.Layout, def.Width, def.Height, null, isScreenRoot: true));
        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            Evaluate();
            if (def.OnLoad.Count > 0) await RunActions(def.OnLoad, "عند فتح الشاشة", null);
        };
    }

    // ------------------------------------------------------------------ public API used by the action host
    public async Task RefreshAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) { foreach (var r in _refreshers.Values.Distinct().ToList()) await r(); }
        else if (_refreshers.TryGetValue(name, out var one)) await one();
        Evaluate();
    }

    /// <summary>Refreshes components showing the given table (after data changed elsewhere).</summary>
    public async Task RefreshTableAsync(string tableId)
    {
        var done = new HashSet<Func<Task>>();
        foreach (var (name, tid) in _componentTables.ToList())
            if (tid == tableId && _refreshers.TryGetValue(name, out var r) && done.Add(r)) await r();
        Evaluate();
    }

    public void ApplyFilter(string? name, ConditionNode? filter, string? search)
    {
        // typed search needs the Search right on the target table (1.3); the engine refuses it anyway, this avoids the error
        string? Allowed(string key) => string.IsNullOrEmpty(search) || !_componentTables.TryGetValue(key, out var tid) || _s.User.Can(tid, TablePermission.Search) ? search : null;
        if (!string.IsNullOrWhiteSpace(name) && _filters.TryGetValue(name, out var f)) { f(filter, Allowed(name)); return; }
        foreach (var (key, x) in _filters.GroupBy(kv => kv.Value).Select(g => (g.First().Key, g.Key)).ToList()) x(filter, Allowed(key));
    }

    // ------------------------------------------------------------------ expressions & bindings
    private DictionaryScope Scope()
    {
        var sc = new DictionaryScope(Variables, userName: _s.User.UserName, roles: _s.User.RoleNames);
        if (_lastSelection is { Id: { } id }) sc.Set("SelectedId", id);
        return sc;
    }

    private object? Eval(string? text)
    {
        if (string.IsNullOrEmpty(text) || text[0] != '=') return text;
        try { return ExpressionEvaluator.Evaluate(text[1..], Scope()); }
        catch (Exception ex) when (ex is Core.Common.HudHudException or FormatException or InvalidOperationException) { return "⚠ " + ex.Message; }
    }

    private bool EvalBool(string? expr, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(expr)) return fallback;
        try { return ExpressionEvaluator.EvaluateBool(expr.TrimStart('='), Scope()); }
        catch (Exception ex) when (ex is Core.Common.HudHudException or FormatException or InvalidOperationException) { return fallback; }
    }

    /// <summary>Re-evaluates all expression bindings (labels, visibility, enabled state).</summary>
    public void Evaluate() { foreach (var b in _bindings) b(); }

    private void SetVariable(string name, object? value)
    {
        Variables[name] = value;
        Evaluate();
    }

    // ------------------------------------------------------------------ actions
    private async Task RunActions(List<ActionStep> steps, string source, ComponentDef? c)
    {
        if (steps.Count == 0 || PreviewMode) return;
        var sel = c?.Prop(PropKeys.SourceComponent) is { } src && _selections.TryGetValue(src, out var named) ? named : _lastSelection;
        var table = c?.Prop(PropKeys.TableId) is { } tid ? _s.Sys.Context.Design.Table(tid) : sel?.Table;
        var sameTable = sel is not null && (table is null || sel.Table.Id == table.Id);
        var record = sameTable && sel!.Id is { } id ? _s.Sys.Records.Get(_s.User, sel.Table, id) ?? [] : new Dictionary<string, object?>();
        var ctx = new ActionContext
        {
            Session = _s.User, Host = _host, Table = table ?? sel?.Table,
            RecordId = sameTable ? sel!.Id : null,
            Record = record, SelectedIds = sameTable ? sel!.Ids : [], Variables = Variables,
            Source = $"{Def}: {source}",
            ComponentKey = c is null ? null : HudHud360.Security.UserSession.ActionKeys.Component(Def.Id, c.Name)
        };
        var res = await _s.Sys.Actions.ExecuteAsync(steps, ctx);
        Evaluate();
        if (!res.Success && !res.Cancelled)
            Ui.Error((res.Error ?? "فشل تنفيذ الإجراء.") + "\n\nسجل التنفيذ:\n" + string.Join("\n", res.Log.Select(l => $"{(l.Success ? "✔" : "✖")} {l.Step}: {l.Message}")), "فشل تنفيذ الإجراء");
    }

    private void Fire(ComponentDef c, string evt)
    {
        if (c.Events.TryGetValue(evt, out var steps) && steps.Count > 0)
            _ = RunActions(steps, $"{c.Name} ← {evt}", c);
    }

    // ------------------------------------------------------------------ layout
    private Panel RenderChildren(IEnumerable<ComponentDef> items, LayoutMode layout, double w, double h, ComponentDef? owner, bool isScreenRoot = false)
    {
        var list = items.OrderBy(c => c.ZIndex).ToList();
        Panel panel;
        switch (layout)
        {
            case LayoutMode.Grid:
            {
                var g = new Grid();
                foreach (var def in Split(owner?.Prop(PropKeys.GridRows) ?? (isScreenRoot ? Def.GridRows : null) ?? "*")) g.RowDefinitions.Add(new RowDefinition { Height = Length(def) });
                foreach (var def in Split(owner?.Prop(PropKeys.GridColumns) ?? (isScreenRoot ? Def.GridColumns : null) ?? "*")) g.ColumnDefinitions.Add(new ColumnDefinition { Width = Length(def) });
                foreach (var c in list)
                {
                    var e = Render(c);
                    Grid.SetRow(e, Math.Clamp((int)c.PropDouble(PropKeys.GridRow, 0), 0, g.RowDefinitions.Count - 1));
                    Grid.SetColumn(e, Math.Clamp((int)c.PropDouble(PropKeys.GridColumn, 0), 0, g.ColumnDefinitions.Count - 1));
                    Grid.SetRowSpan(e, Math.Max(1, (int)c.PropDouble(PropKeys.RowSpan, 1)));
                    Grid.SetColumnSpan(e, Math.Max(1, (int)c.PropDouble(PropKeys.ColumnSpan, 1)));
                    e.Margin = new Thickness(4);
                    g.Children.Add(e);
                }
                if (owner?.PropBool("Resizable") == true)
                    for (var i = 0; i < g.ColumnDefinitions.Count - 1; i++)
                    {
                        var sp = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndCurrent, Background = Brushes.Transparent, Cursor = Cursors.SizeWE };
                        Grid.SetColumn(sp, i + 1); Grid.SetRowSpan(sp, Math.Max(1, g.RowDefinitions.Count));
                        g.Children.Add(sp);
                    }
                panel = g;
                break;
            }
            case LayoutMode.Stack:
            {
                var sp = new StackPanel { Orientation = owner?.Prop(PropKeys.Orientation) == "Horizontal" ? Orientation.Horizontal : Orientation.Vertical };
                foreach (var c in list)
                {
                    var e = Render(c);
                    if (sp.Orientation == Orientation.Vertical) SizeFlowItem(c, e); else e.Width = c.Width;
                    e.Margin = new Thickness(4);
                    sp.Children.Add(e);
                }
                panel = sp;
                break;
            }
            case LayoutMode.Dock:
            {
                var dp = new DockPanel { LastChildFill = true };
                var fill = list.Where(c => (c.Prop(PropKeys.Dock) ?? "Fill") == "Fill").ToList();
                foreach (var c in list.Except(fill).Concat(fill))
                {
                    var e = Render(c);
                    var d = c.Prop(PropKeys.Dock) ?? "Fill";
                    if (d != "Fill" && Enum.TryParse<Dock>(d, out var dock))
                    {
                        DockPanel.SetDock(e, dock);
                        if (dock is Dock.Top or Dock.Bottom) SizeFlowItem(c, e); else e.Width = c.Width;
                    }
                    e.Margin = new Thickness(4);
                    dp.Children.Add(e);
                }
                panel = dp;
                break;
            }
            case LayoutMode.Wrap:
            {
                var wp = new WrapPanel();
                foreach (var c in list) { var e = Render(c); e.Width = c.Width; SizeFlowItem(c, e); e.Margin = new Thickness(4); wp.Children.Add(e); }
                panel = wp;
                break;
            }
            default:
            {
                var ap = new AnchorPanel { DesignSize = new Size(Math.Max(10, w), Math.Max(10, h)), Responsive = true };
                foreach (var c in list)
                {
                    var e = Render(c);
                    AnchorPanel.SetBounds(e, new Rect(c.X, c.Y, Math.Max(1, c.Width), Math.Max(1, c.Height)));
                    if (c.Prop("Anchor") is { } anc) AnchorPanel.SetAnchor(e, anc);
                    ap.Children.Add(e);
                }
                if (isScreenRoot)
                {
                    var host = new Grid();
                    var sv = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = ap };
                    sv.SizeChanged += (_, _) => ap.Viewport = new Size(sv.ViewportWidth > 0 ? sv.ViewportWidth : sv.ActualWidth, sv.ViewportHeight > 0 ? sv.ViewportHeight : sv.ActualHeight);
                    host.Children.Add(sv);
                    return host;
                }
                panel = ap;
                break;
            }
        }
        if (isScreenRoot)
        {
            var host = new Grid { Margin = new Thickness(8) };
            if (layout is LayoutMode.Stack or LayoutMode.Wrap) host.Children.Add(new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            else host.Children.Add(panel);
            return host;
        }
        return panel;
    }

    /// <summary>Parses grid track definitions ("auto,*,2*,200") exactly as the runtime does (used by the designer).</summary>
    public static IEnumerable<GridLength> ParseTracks(string s) => Split(s).Select(Length);

    /// <summary>Designer preview: actions are never executed (no data changes from a preview).</summary>
    public bool PreviewMode { get; init; }

    private static IEnumerable<string> Split(string s) => s.Split([',', '،', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static GridLength Length(string s)
    {
        if (s.Equals("auto", StringComparison.OrdinalIgnoreCase)) return GridLength.Auto;
        if (s.EndsWith('*')) return new GridLength(double.TryParse(s.TrimEnd('*'), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 1, GridUnitType.Star);
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var px) ? new GridLength(px) : new GridLength(1, GridUnitType.Star);
    }

    // ------------------------------------------------------------------ components
    // Only flowing layouts can move their siblings. Preserve explicit fixed sizes,
    // canvas anchors, grid tracks, chart dimensions and virtualized viewports.
    private static void SizeFlowItem(ComponentDef component, FrameworkElement item)
    {
        if (!component.PropBool("FixedSize") && component.Type is ComponentType.Label or ComponentType.Button or
            ComponentType.CheckBox or ComponentType.RadioButton or ComponentType.ToggleSwitch or ComponentType.ComboBox or
            ComponentType.TextBox or ComponentType.SearchBox or ComponentType.Kpi or ComponentType.NumberBox or ComponentType.DatePicker)
            item.MinHeight = Math.Max(0, component.Height);
        else item.Height = component.Height;
    }

    private FrameworkElement Render(ComponentDef c)
    {
        FrameworkElement inner;
        try { inner = Create(c); }
        catch (Core.Common.HudHudException ex) { inner = Problem(c, ex.Message); }
        var border = new Border { Child = inner, ToolTip = c.Prop(PropKeys.Tooltip) };
        ApplyStyle(c, border, inner);
        System.Windows.Automation.AutomationProperties.SetName(border,c.Prop(PropKeys.Tooltip)??c.Text??c.Name);
        if(c.Type is ComponentType.Shape or ComponentType.Label or ComponentType.Image or ComponentType.Card or ComponentType.Gauge or ComponentType.Profile && c.Events.TryGetValue("Click",out var click) && click.Count>0)
        {
            border.Focusable=true;border.Cursor=Cursors.Hand;border.Background??=Brushes.Transparent;
            border.MouseLeftButtonUp+=(_,e)=>{
                if(e.Handled)return;
                // A nested control must never trigger a second action on its enclosing card.
                if(c.Type==ComponentType.Card && e.OriginalSource is DependencyObject source)
                {
                    for(var cur=source;cur!=null && cur!=border;cur=cur is Visual?VisualTreeHelper.GetParent(cur):LogicalTreeHelper.GetParent(cur))
                        if(cur is Control || cur is Border child && child!=border && System.Windows.Automation.AutomationProperties.GetName(child).Length>0)return;
                }
                e.Handled=true;Fire(c,"Click");
            };
            border.KeyDown+=(_,e)=>{if(e.OriginalSource==border && e.Key is Key.Enter or Key.Space){e.Handled=true;Fire(c,"Click");}};
        }
        var roleOk = (c.RequiredRole is null || _s.User.IsAdmin || _s.User.RoleNames.Contains(c.RequiredRole, StringComparer.OrdinalIgnoreCase))
            && (c.Events.Count == 0 || _s.User.CanRunAction(HudHud360.Security.UserSession.ActionKeys.Component(Def.Id, c.Name)));
        if (!roleOk || !c.Visible) border.Visibility = Visibility.Collapsed;
        else if (c.VisibleWhen is { Length: > 0 } vw) _bindings.Add(() => border.Visibility = EvalBool(vw, true) ? Visibility.Visible : Visibility.Collapsed);
        border.IsEnabled = c.Enabled;
        if (c.EnabledWhen is { Length: > 0 } ew) _bindings.Add(() => border.IsEnabled = c.Enabled && EvalBool(ew, true));
        return border;
    }

    private static FrameworkElement Problem(ComponentDef c, string msg)
    {
        var t = Ui.Text($"⚠ {c.Name}: {msg}", 12, wrap: true);
        t.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Danger");
        return t;
    }

    private static void ApplyStyle(ComponentDef c, Border b, FrameworkElement inner)
    {
        if (c.Prop(PropKeys.Background) is { } bg) b.Background = ThemeService.Brush(bg, Colors.Transparent);
        if (c.Prop(PropKeys.BorderColor) is { } bc) { b.BorderBrush = ThemeService.Brush(bc, Colors.Gray); b.BorderThickness = new Thickness(c.PropDouble(PropKeys.BorderThickness, 1)); }
        b.CornerRadius = new CornerRadius(c.PropDouble(PropKeys.CornerRadius, 0));
        b.Padding = new Thickness(c.PropDouble(PropKeys.Padding, 0));
        if (c.Prop(PropKeys.Margin) is not null) b.Margin = new Thickness(c.PropDouble(PropKeys.Margin, 0));
        if (c.PropBool(PropKeys.Shadow)) b.Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.25 };
        var fg = ThemeService.TryBrush(c.Prop(PropKeys.Foreground));
        if (inner is TextBlock) fg = ThemeService.Readable(fg, b.Background);
        var size = c.Prop(PropKeys.FontSize) is not null ? Math.Clamp(c.PropDouble(PropKeys.FontSize, 14), Ui.MinFontSize, 96) : (double?)null;
        var bold = c.Prop(PropKeys.FontWeight) == "Bold";
        var family = c.Prop(PropKeys.FontFamily) is { } ff ? Ui.InterfaceFont(ff) : null;
        if (inner is Control ctl)
        {
            if (fg is not null) ctl.Foreground = fg;
            if (size is not null) ctl.FontSize = size.Value;
            if (bold) ctl.FontWeight = FontWeights.Bold;
            if (family is not null) ctl.FontFamily = family;
        }
        else if (inner is TextBlock tb)
        {
            if (fg is not null) tb.Foreground = fg;
            if (size is not null) tb.FontSize = size.Value;
            if (bold) tb.FontWeight = FontWeights.Bold;
            if (family is not null) tb.FontFamily = family;
            tb.TextAlignment = c.Prop(PropKeys.TextAlign) switch { "Center" => TextAlignment.Center, "Left" => TextAlignment.Left, "Justify" => TextAlignment.Justify, _ => TextAlignment.Right };
        }
    }

    private TableDef? TableOf(ComponentDef c) => c.Prop(PropKeys.TableId) is { } id ? _s.Sys.Context.Design.Table(id) : null;
    private TableDef RequireTable(ComponentDef c)
    {
        var t = TableOf(c) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Validation, "لم يُحدد جدول البيانات لهذا المكوّن.");
        if (!_s.User.Can(t.Id, TablePermission.View)) throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Permission, $"لا تملك صلاحية عرض «{t.DisplayName}».");
        return t;
    }
    private static string VarName(ComponentDef c) => c.Prop(PropKeys.Variable) ?? c.Name;

    private void Register(ComponentDef c, string? tableId, Func<Task>? refresh, Action<ConditionNode?, string?>? filter = null, SelectionSource? sel = null)
    {
        foreach (var key in new[] { c.Name, c.Id }.Where(k => !string.IsNullOrWhiteSpace(k)))
        {
            if (refresh is not null) _refreshers[key] = refresh;
            if (filter is not null) _filters[key] = filter;
            if (sel is not null) _selections[key] = sel;
            if (tableId is not null) _componentTables[key] = tableId;
        }
        if (sel is not null) sel.Changed += id =>
        {
            _lastSelection = sel;
            Variables[c.Name + "_SelectedId"] = id;
            Evaluate();
            Fire(c, "SelectionChanged");
        };
    }

    private SelectionSource? SourceOf(ComponentDef c) => c.Prop(PropKeys.SourceComponent) is { } n && _selections.TryGetValue(n, out var s) ? s : null;

    /// <summary>Components that depend on another component's selection are wired after all components exist.</summary>
    private void AfterBuild(Action a) => Dispatcher.BeginInvoke(a, DispatcherPriority.Loaded);

    private FrameworkElement Create(ComponentDef c)
    {
        switch (c.Type)
        {
            case ComponentType.Shape or ComponentType.Slider or ComponentType.Rating or ComponentType.Stepper or ComponentType.ColorInput or ComponentType.Gauge or ComponentType.Clock or ComponentType.Timer or ComponentType.Calculator or ComponentType.Profile or ComponentType.TextViewer or ComponentType.DateRange:
                return CreateWidget(c);
            case ComponentType.Label:
            {
                var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                tb.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Text");
                var icon = c.Prop(PropKeys.Icon);
                tb.Text = (icon is null ? "" : icon + " ") + (c.Text?.StartsWith('=') == true ? "" : c.Text);
                if (c.Text?.StartsWith('=') == true) _bindings.Add(() => tb.Text = (icon is null ? "" : icon + " ") + Values.Text(Eval(c.Text)));
                return tb;
            }
            case ComponentType.Button:
            {
                var b = new Button { Content = (c.Prop(PropKeys.Icon) is { } i ? i + " " : "") + (c.Text ?? c.Name), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
                if (c.Prop("Style") is { } st) b.SetResourceReference(StyleProperty, st == "Primary" ? "Hh.PrimaryButton" : st == "Danger" ? "Hh.DangerButton" : st);
                else if (c.Events.TryGetValue("Click", out var steps) && steps.Count > 0 && steps[0].Type is ActionType.Add or ActionType.Save) b.SetResourceReference(StyleProperty, "Hh.PrimaryButton");
                b.Click += (_, _) => Fire(c, "Click");
                return b;
            }
            case ComponentType.TextBox or ComponentType.NumberBox or ComponentType.SearchBox:
            {
                var tb = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, Text = Values.Text(Eval(c.Prop(PropKeys.Value))) };
                if (c.Type == ComponentType.NumberBox) tb.FlowDirection = FlowDirection.LeftToRight;
                if(c.Type==ComponentType.TextBox){tb.IsReadOnly=c.PropBool("ReadOnly");tb.MaxLength=(int)Engines.Design.WidgetMath.Finite(c,"MaxLength",0,0,1000000);
                    if(c.PropBool("Multiline")){tb.AcceptsReturn=true;tb.TextWrapping=TextWrapping.Wrap;tb.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;tb.VerticalContentAlignment=VerticalAlignment.Top;}}
                var ph = c.Prop(PropKeys.Placeholder) ?? (c.Type == ComponentType.SearchBox ? "🔍 بحث..." : null);
                var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(c.Type == ComponentType.SearchBox ? 350 : 250) };
                debounce.Tick += (_, _) =>
                {
                    debounce.Stop();
                    object? v = c.Type == ComponentType.NumberBox && Values.TryNumber(tb.Text, out var d) ? d : tb.Text;
                    SetVariable(VarName(c), v);
                    if (c.Type == ComponentType.SearchBox) ApplyFilter(c.Prop(PropKeys.TargetComponent), null, tb.Text);
                    Fire(c, "Changed");
                };
                tb.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
                if (c.Type == ComponentType.SearchBox) tb.Loaded += (_, _) =>
                {
                    var keys = c.Prop(PropKeys.TargetComponent) is { Length: > 0 } tc ? [tc] : _componentTables.Keys.ToList();
                    var tables = keys.Select(k => _componentTables.GetValueOrDefault(k)).OfType<string>().Distinct().ToList();
                    if (tables.Count > 0 && tables.All(tid => !_s.User.Can(tid, TablePermission.Search)))
                    {
                        tb.IsEnabled = false;
                        tb.ToolTip = "ليست لديك صلاحية البحث في هذه البيانات.";
                    }
                };
                tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) Fire(c, "Enter"); };
                Variables.TryAdd(VarName(c), tb.Text);
                tb.Unloaded+=(_,_)=>debounce.Stop();
                if(c.Type==ComponentType.TextBox && c.PropBool("Counter"))
                {
                    var host=new DockPanel();var count=Ui.Text("",11,muted:true);DockPanel.SetDock(count,Dock.Bottom);host.Children.Add(count);host.Children.Add(WithPlaceholder(tb,ph));
                    void Count(){var n=0;bool word=false;foreach(var ch in tb.Text){if(char.IsWhiteSpace(ch))word=false;else if(!word){word=true;n++;}}count.Text=$"{tb.Text.Length} حرف · {n} كلمة";}
                    tb.TextChanged+=(_,_)=>Count();Count();return host;
                }
                return WithPlaceholder(tb, ph);
            }
            case ComponentType.RichTextBox:
            {
                var rtb = new RichTextBox { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                rtb.TextChanged += (_, _) => Variables[VarName(c)] = new System.Windows.Documents.TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Text.Trim();
                rtb.LostFocus += (_, _) => { Evaluate(); Fire(c, "Changed"); };
                return rtb;
            }
            case ComponentType.DatePicker:
            {
                var dp = new DatePicker();
                if (Values.TryDate(Eval(c.Prop(PropKeys.Value)), out var init)) dp.SelectedDate = init;
                Variables.TryAdd(VarName(c), dp.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                dp.SelectedDateChanged += (_, _) => { SetVariable(VarName(c), dp.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); Fire(c, "Changed"); };
                return dp;
            }
            case ComponentType.TimePicker:
            {
                var tb = new TextBox { FlowDirection = FlowDirection.LeftToRight, ToolTip = "HH:mm", Text = Values.Text(Eval(c.Prop(PropKeys.Value))) };
                tb.LostFocus += (_, _) =>
                {
                    if (tb.Text.Length > 0 && !TimeSpan.TryParse(tb.Text, CultureInfo.InvariantCulture, out _)) { tb.SetResourceReference(Control.BorderBrushProperty, "Hh.Danger"); return; }
                    tb.ClearValue(Control.BorderBrushProperty);
                    SetVariable(VarName(c), tb.Text); Fire(c, "Changed");
                };
                return tb;
            }
            case ComponentType.ComboBox or ComponentType.MultiSelect or ComponentType.RadioButton:
                return CreateChoice(c);
            case ComponentType.CheckBox or ComponentType.ToggleSwitch:
            {
                var cb = new CheckBox { Content = c.Text ?? c.Name, IsChecked = Values.Truthy(Eval(c.Prop(PropKeys.Value))), VerticalAlignment = VerticalAlignment.Center };
                if (c.Type == ComponentType.ToggleSwitch && TryFindResource("Hh.Toggle") is Style ts) cb.Style = ts;
                Variables.TryAdd(VarName(c), cb.IsChecked == true);
                cb.Checked += (_, _) => { SetVariable(VarName(c), true); Fire(c, "Changed"); };
                cb.Unchecked += (_, _) => { SetVariable(VarName(c), false); Fire(c, "Changed"); };
                return cb;
            }
            case ComponentType.DataGrid: return c.Prop(PropKeys.QueryId) is {} qid ? CreateQueryGrid(c,qid) : CreateGrid(c);
            case ComponentType.ListView: return CreateList(c);
            case ComponentType.TreeView: return CreateTree(c);
            case ComponentType.Image:
            {
                var img = new Image { Stretch = c.Prop("Stretch") == "Fill" ? Stretch.UniformToFill : Stretch.Uniform };
                void Load()
                {
                    var src = Values.Text(Eval(c.Prop(PropKeys.ImagePath)));
                    if (src.Length == 0) { img.Source = null; return; }
                    if (src.StartsWith("attachment:", StringComparison.Ordinal)) img.Source = _s.Sys.Attachments.Get(src[11..]) is { } a ? Ui.LoadFile(_s.Sys.Attachments.FullPath(a)) : null;
                    else img.Source = Ui.LoadFile(System.IO.Path.IsPathRooted(src) ? src : System.IO.Path.Combine(_s.Sys.Context.Paths.Root, src));
                }
                Load();
                if (c.Prop(PropKeys.ImagePath)?.StartsWith('=') == true) _bindings.Add(Load);
                return img;
            }
            case ComponentType.FilePicker:
            {
                var name = Ui.Text("لم يتم اختيار ملف", 12, muted: true);
                var btn = Ui.Btn(c.Text ?? "اختيار ملف…", () =>
                {
                    var p = Ui.OpenFile(c.Prop("Filter") ?? "كل الملفات|*.*");
                    if (p is null) return;
                    name.Text = System.IO.Path.GetFileName(p);
                    SetVariable(VarName(c), p); Fire(c, "Changed");
                });
                return Ui.Row(btn, name);
            }
            case ComponentType.FilterPanel: return CreateFilterPanel(c);
            case ComponentType.TabControl:
            {
                var tabs = new TabControl();
                var names = (c.Prop(PropKeys.Tabs) ?? "عام").Split(['|',',','،'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                for (var i = 0; i < names.Length; i++)
                {
                    var idx = i;
                    var kids = c.Children.Where(k => k.Prop(PropKeys.Tab) is not { } t ? idx == 0 : t == idx.ToString(CultureInfo.InvariantCulture) || t == names[idx]);
                    tabs.Items.Add(new TabItem { Header = names[i], Content = RenderChildren(kids, c.Layout, c.Width - 8, c.Height - 40, c) });
                }
                return tabs;
            }
            case ComponentType.Card or ComponentType.Panel or ComponentType.Container:
            {
                var content = RenderChildren(c.Children, c.Layout, c.Width, c.Height, c);
                var b = new Border { Child = content };
                if (c.Type == ComponentType.Card)
                {
                    if (c.Prop(PropKeys.Background) is null) b.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
                    b.CornerRadius = new CornerRadius(Math.Clamp(c.PropDouble(PropKeys.CornerRadius, 10),0,100)); b.Padding = new Thickness(c.Prop(PropKeys.Padding)==null?10:0);
                    if(c.PropBool("Collapsible"))
                    {
                        b.Child=null;
                        b.Child=new Expander{Header=c.Text??c.Name,IsExpanded=!c.PropBool("Collapsed"),Content=content,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
                    }
                    else if (!string.IsNullOrWhiteSpace(c.Text))
                    {
                        var dp = new DockPanel();
                        var head = Ui.Text(c.Text!, 15, bold: true, wrap:true); head.Margin = new Thickness(0, 0, 0, 8);
                        if(ThemeService.TryBrush(c.Prop(PropKeys.Background)) is {} fill) head.Foreground=ThemeService.OnColor(fill);
                        b.Child = null;
                        DockPanel.SetDock(head, Dock.Top); dp.Children.Add(head); dp.Children.Add(content);
                        b.Child = dp;
                    }
                }
                else if (c.Type == ComponentType.Panel)
                {
                    b.SetResourceReference(Border.BorderBrushProperty, "Hh.Border"); b.BorderThickness = new Thickness(1);
                    b.CornerRadius = new CornerRadius(c.PropDouble(PropKeys.CornerRadius, 6)); b.Padding = new Thickness(6);
                }
                return b;
            }
            case ComponentType.Chart: return CreateChart(c);
            case ComponentType.Kpi: return CreateKpi(c);
            case ComponentType.ProgressBar:
            {
                var pb = new ProgressBar { Minimum = c.PropDouble(PropKeys.Minimum, 0), Maximum = c.PropDouble(PropKeys.Maximum, 100) };
                var label = Ui.Text("", 11); label.HorizontalAlignment = HorizontalAlignment.Center; label.VerticalAlignment = VerticalAlignment.Center;
                void Update()
                {
                    var v = Values.TryNumber(Eval(c.Prop(PropKeys.Value)), out var d) ? (double)d : 0;
                    pb.Value = Math.Clamp(v, pb.Minimum, pb.Maximum);
                    label.Text = pb.Maximum > pb.Minimum ? $"{(pb.Value - pb.Minimum) / (pb.Maximum - pb.Minimum) * 100:0}%" : "";
                }
                Update(); _bindings.Add(Update);
                return new Grid { Children = { pb, label } };
            }
            case ComponentType.Navigation:
            {
                var horizontal = c.Prop(PropKeys.Orientation) == "Horizontal";
                var panel = new StackPanel { Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical };
                foreach (var item in _s.Sys.Context.Design.Navigation.SelectMany(n => n.TargetType == NavTargetType.Group ? n.Children : [n]).Where(n => !n.Hidden))
                {
                    var it = item;
                    var b = new Button { Content = $"{it.Icon} {it.Title}", HorizontalContentAlignment = HorizontalAlignment.Right, Margin = new Thickness(2) };
                    b.Click += (_, _) => (_host as RuntimeWindow)?.Navigate(it);
                    panel.Children.Add(b);
                }
                return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto };
            }
            case ComponentType.Signature: return CreateSignature(c);
            case ComponentType.QrCode or ComponentType.Barcode:
            {
                var img = new Image { Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                var qr = c.Type == ComponentType.QrCode;
                void Update() => img.Source = CodeImage.Render(Values.Text(Eval(c.Prop(PropKeys.Value) ?? c.Text)), qr, qr ? 300 : 600, qr ? 300 : 160);
                Update(); _bindings.Add(Update);
                return img;
            }
            case ComponentType.Calendar: return CreateCalendar(c);
            case ComponentType.Timeline: return CreateTimeline(c);
            case ComponentType.Kanban: return CreateKanban(c);
            case ComponentType.Gantt: return CreateGantt(c);
            case ComponentType.Notification:
            {
                var v = new NotificationsView(_s);
                v.OpenRecord += (tid, rid) => { if (_s.Sys.Context.Design.Table(tid) is { } t) RecordFormWindow.Open(_s, t, rid, null, null, _host); };
                Register(c, null, () => { v.Reload(); return Task.CompletedTask; });
                return v;
            }
            case ComponentType.AttachmentGallery: return CreateGallery(c);
            case ComponentType.RecordDetails: return CreateDetails(c);
            case ComponentType.Form: return CreateForm(c);
            default: return Problem(c, "نوع مكوّن غير مدعوم.");
        }
    }

    private static FrameworkElement WithPlaceholder(TextBox tb, string? placeholder)
    {
        if (!string.IsNullOrWhiteSpace(placeholder)) Hint.SetText(tb, placeholder);
        return tb;
    }
}
