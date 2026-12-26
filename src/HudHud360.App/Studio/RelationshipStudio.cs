using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

/// <summary>
/// Relationship Studio: the visual ERD of a system. Tables render as cards on a canvas,
/// relation edges connect them, and relations are created / edited / removed with full
/// referential-action control. A health panel runs <see cref="RelationValidator"/> and shows
/// every issue before the design is saved. Saves flow through the StudioWindow's undoable
/// <see cref="StudioWindow.Change"/> mechanism — no direct design mutation.
/// </summary>
public sealed class RelationshipStudio : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent };
    private readonly ScrollViewer _scroller;
    private readonly StackPanel _inspector = new();
    private readonly StackPanel _health = new();
    private readonly ComboBox _fromCombo = new();
    private readonly ComboBox _toCombo = new();
    private readonly ComboBox _typeCombo = new();
    private readonly ComboBox _onDeleteCombo = new();
    private readonly TextBlock _status = new();
    private Dictionary<string, ErdLayout.TablePosition> _pos = new(StringComparer.Ordinal);

    public string Title => "استوديو العلاقات"; public string Icon => "⇄";
    public FrameworkElement View { get; }

    public RelationshipStudio(StudioWindow w)
    {
        _w = w;
        _scroller = new ScrollViewer { Content = _canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        foreach (var (_, lbl) in Kit.EnumItems<RelationType>(r => r switch
        {
            RelationType.OneToOne => "واحد إلى واحد",
            RelationType.OneToMany => "واحد إلى كثير",
            RelationType.ManyToMany => "كثير إلى كثير", _ => r.ToString()
        })) _typeCombo.Items.Add(lbl);
        foreach (var (_, lbl) in Kit.EnumItems<ReferentialAction>(a => a switch
        {
            ReferentialAction.Restrict => "تقييد",
            ReferentialAction.Cascade => "تسلسل",
            ReferentialAction.SetNull => "إبطال",
            ReferentialAction.NoAction => "لا شيء", _ => a.ToString()
        })) _onDeleteCombo.Items.Add(lbl);
        _typeCombo.SelectedIndex = 1;
        _onDeleteCombo.SelectedIndex = 0;

        var addRel = Ui.Btn("＋ علاقة جديدة", AddRelation, "Hh.PrimaryButton", "إضافة علاقة بين الجداول المحددة");
        var zoom = new ScaleTransform(1,1); _canvas.LayoutTransform = zoom;
        void Scale(double factor) => zoom.ScaleX = zoom.ScaleY = Math.Clamp(factor, 0.3, 2.5);
        var refresh = Ui.Btn("ترتيب تلقائي", () => {
            _w.Change("توزيع جداول المخطط", () => { foreach (var t in _w.Design.Tables) t.DiagramX = t.DiagramY = null; });
            Redraw();
        }, tooltip: "الرجوع إلى الشبكة التلقائية؛ يمكن التراجع");
        var topBar = Kit.Tools(addRel, refresh, Ui.Btn("−", () => Scale(zoom.ScaleX - .1), tooltip:"تصغير"), Ui.Btn("100%", () => Scale(1)), Ui.Btn("＋", () => Scale(zoom.ScaleX + .1), tooltip:"تكبير"), _status);
        _status.TextWrapping = TextWrapping.Wrap;
        topBar.Margin = new Thickness(0, 0, 0, 6);

        var form = new StackPanel { Margin = new Thickness(6) };
        form.Children.Add(Kit.Row("الجدول الأصل", _fromCombo));
        form.Children.Add(Kit.Row("الجدول الهدف", _toCombo));
        form.Children.Add(Kit.Row("نوع العلاقة", _typeCombo));
        form.Children.Add(Kit.Row("عند الحذف", _onDeleteCombo));
        form.Children.Add(Ui.Text("اختر الأصل والهدف. اسحب البطاقة لتحريكها، وانقر عليها لعرض الحقول والعلاقات.", 12, muted: true, wrap:true));
        var left = new DockPanel(); DockPanel.SetDock(topBar,Dock.Top); left.Children.Add(topBar); left.Children.Add(Kit.Scroll(_health));
        var center = Kit.Panel(_scroller);
        var right = Kit.Scroll(new StackPanel { Children = { form, _inspector } });
        View = Kit.ThreePane("relations", "صحة المخطط", "خصائص العلاقة", left, center, right, 240, 320);

        Reload();
    }

    public void Reload()
    {
        _health.Children.Clear();
        _inspector.Children.Clear();
        var (errs, warns, _) = RelationValidator.Summary(_w.Design);
        _status.Text = $"{_w.Design.Tables.Count} جدول · {_w.Design.Relations.Count} علاقة · {errs} خطأ · {warns} تحذير";
        _health.Children.Add(Ui.Text($"صحة مخطط العلاقات", 15, bold: true));
        foreach (var issue in RelationValidator.Validate(_w.Design))
        {
            var icon = issue.Level == RelationValidator.IssueLevel.Error ? "✖" : issue.Level == RelationValidator.IssueLevel.Warning ? "⚠" : "ℹ";
            var tb = Ui.Text($"{icon} {issue.Message}", 11, wrap: true);
            tb.Margin = new Thickness(2, 2, 2, 2);
            _health.Children.Add(tb);
        }
        if (_health.Children.Count == 1) _health.Children.Add(Ui.Text("لا توجد مشكلات — المخطط سليم.", 11, muted: true));

        _fromCombo.Items.Clear(); _toCombo.Items.Clear();
        foreach (var (id, label) in Kit.Tables(_w)) { _fromCombo.Items.Add(new ComboBoxItem { Content = label, Tag = id }); _toCombo.Items.Add(new ComboBoxItem { Content = label, Tag = id }); }
        Redraw();
    }

    private void Redraw()
    {
        _canvas.Children.Clear();
        _pos = ErdLayout.Layout(_w.Design).ToDictionary(p => p.Table.Id, StringComparer.Ordinal);
        _canvas.Width = _pos.Values.Select(p => p.X + p.Width + 120).DefaultIfEmpty(360).Max();
        _canvas.Height = _pos.Values.Select(p => p.Y + p.Height + 120).DefaultIfEmpty(240).Max();
        // edges first (under cards)
        foreach (var rel in _w.Design.Relations)
        {
            var edge = ErdLayout.Edge(rel, _pos);
            if (edge is null) continue;
            var line = new System.Windows.Shapes.Line
            {
                X1 = edge.Value.From.X, Y1 = edge.Value.From.Y,
                X2 = edge.Value.To.X, Y2 = edge.Value.To.Y,
                ToolTip = $"{rel.DisplayName} · {rel.Type} · {rel.OnDelete}",
                StrokeThickness = 2.4, Tag = rel.Id
            };
            line.SetResourceReference(Shape.StrokeProperty,"Hh.Accent");
            line.MouseLeftButtonDown += (_, _) => SelectTable(rel.FromTableId);
            _canvas.Children.Add(line);
        }
        foreach (var p in _pos.Values)
        {
            var card = new Border
            {
                Width = p.Width, Height = p.Height,
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                BorderThickness = new Thickness(1.2),
                Tag = p.Table.Id, Cursor = Cursors.Hand,
                ToolTip = $"{p.Table.DisplayName} ({p.Table.Name}) · {p.Table.Fields.Count} حقل"
            };
            card.SetResourceReference(Border.BackgroundProperty,"Hh.Surface");
            card.SetResourceReference(Border.BorderBrushProperty,"Hh.InputBorder");
            Canvas.SetLeft(card,p.X); Canvas.SetTop(card,p.Y);
            Point origin = default;
            card.MouseLeftButtonDown += (_, e) => { SelectTable(p.Table.Id); origin=e.GetPosition(_canvas); card.CaptureMouse(); e.Handled=true; };
            card.MouseMove += (_, e) => {
                if (!card.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
                var delta=e.GetPosition(_canvas)-origin;
                Canvas.SetLeft(card, Math.Clamp(p.X+delta.X, 0, 50000)); Canvas.SetTop(card, Math.Clamp(p.Y+delta.Y, 0, 50000));
            };
            card.MouseLeftButtonUp += (_, _) => {
                if (!card.IsMouseCaptured) return;
                var x=Canvas.GetLeft(card); var y=Canvas.GetTop(card); card.ReleaseMouseCapture();
                if (Math.Abs(x-p.X)+Math.Abs(y-p.Y) < 4) { Canvas.SetLeft(card,p.X); Canvas.SetTop(card,p.Y); return; }
                Ui.Run(() => { _w.Change("تحريك جدول", () => { p.Table.DiagramX=x; p.Table.DiagramY=y; }); Redraw(); });
            };
            card.LostMouseCapture += (_,_) => { Canvas.SetLeft(card,p.X); Canvas.SetTop(card,p.Y); };
            var tb = Ui.Text($"{p.Table.Icon ?? "▦"}  {p.Table}", 14, bold:true); tb.TextWrapping=TextWrapping.Wrap; tb.Margin=new Thickness(8,8,8,2);
            var sub = Ui.Text($"{p.Table.Fields.Count} حقل · {p.Table.Name}",12,muted:true); sub.TextWrapping=TextWrapping.Wrap; sub.Margin=new Thickness(8,0,8,4);
            card.Child = Kit.Scroll(Ui.Col(tb, sub));
            _canvas.Children.Add(card);
        }
    }

    private void SelectTable(string tableId)
    {
        var t = _w.Design.Table(tableId);
        if (t is null) return;
        _inspector.Children.Clear();
        _inspector.Children.Add(Ui.Text($"تفاصيل الجدول: {t.DisplayName}", 14, bold: true));
        foreach (var rel in _w.Design.Relations.Where(r => r.FromTableId == t.Id || r.ToTableId == t.Id))
        {
            var otherId = rel.FromTableId == t.Id ? rel.ToTableId : rel.FromTableId;
            var other = _w.Design.Table(otherId);
            var line = Ui.Text($"• علاقة «{rel.DisplayName}» → {other?.DisplayName} ({rel.Type})", 11);
            line.Margin = new Thickness(0, 3, 0, 3);
            _inspector.Children.Add(line);
        }
        if (_inspector.Children.Count == 1) _inspector.Children.Add(Ui.Text("لا توجد علاقات لهذا الجدول.", 12, muted: true));
        _inspector.Children.Add(Ui.Btn("فتح في البيانات", () => _w.Show<DataDesigner>().Open(t.Id)));
        foreach (var f in t.OrderedFields) _inspector.Children.Add(Ui.Text($"{f} · {FieldTypeInfo.ArabicNames[f.Type]} · {f.Name}", 12, wrap:true));
    }

    private void AddRelation()
    {
        if (_fromCombo.SelectedItem is not ComboBoxItem { Tag: string from } ||
            _toCombo.SelectedItem is not ComboBoxItem { Tag: string to })
        { Ui.Error("اختر جداول الأصل والهدف أولاً."); return; }
        if (from == to) { Ui.Error("لا يمكن إنشاء علاقة بين الجدول ونفسه بهذه الطريقة."); return; }
        var fromT = _w.Design.Table(from)!;
        var toT = _w.Design.Table(to)!;
        var type = (RelationType)Enum.Parse(typeof(RelationType), _typeCombo.SelectedIndex switch { 0 => "OneToOne", 1 => "OneToMany", _ => "ManyToMany" });
        var onDelete = (ReferentialAction)Enum.Parse(typeof(ReferentialAction), _onDeleteCombo.SelectedIndex switch { 0 => "Restrict", 1 => "Cascade", 2 => "SetNull", _ => "NoAction" });
        RelationDef rel = null!;
        _w.Change("إضافة علاقة", () => rel = DesignOps.AddRelation(_w.Design, fromT, toT, type, onDelete, displayName: null));
        Ui.Info($"تم إضافة العلاقة «{rel.DisplayName}» من «{fromT}» إلى «{toT}».");
        Reload();
    }
}
