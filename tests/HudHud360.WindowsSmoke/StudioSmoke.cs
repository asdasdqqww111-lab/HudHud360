using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using HudHud360.App.Infrastructure;
using HudHud360.App.Studio;
using HudHud360.Domain.Logic;
using static HudHud360.WindowsSmoke.Wpf;

namespace HudHud360.WindowsSmoke;

internal sealed class StudioSmoke
{
    private const string Name = "فحص المبلغ";
    private const string Condition = "2 > 1";
    private readonly StudioWindow _window;
    private readonly FrameworkElement _view;
    private readonly Canvas _graph;
    private readonly ListBox _library;
    private ComplexOperation Draft => _window.Design.ComplexOperations.Single();
    private OperationNode Node(OperationKind kind) => Draft.Nodes.Single(n => n.Kind == kind);
    private TextBox Editor(string label) => Find<TextBox>(_view, label,
        box => AutomationProperties.GetLabeledBy(box) is TextBlock t && t.Text == label);

    public StudioSmoke(StudioWindow window)
    {
        _window = window;
        var nav = Named<ListBox>(window, "أقسام الاستوديو");
        var search = Named<TextBox>(window, "بحث في أقسام الاستوديو");
        search.Text = "العمليات المعقدة";
        Pump();
        var item = nav.Items.Cast<ListBoxItem>().Single(i => i.Visibility == Visibility.Visible);
        Require(AutomationProperties.GetName(item) == ComplexOperationsStudio.Caption && nav.SelectedItem != item,
            "Arabic search did not isolate the operations designer");
        nav.SelectedItem = item;
        search.Clear();
        Pump();
        _view = Find<FrameworkElement>(window, ComplexOperationsStudio.Id,
            el => AutomationProperties.GetAutomationId(el) == ComplexOperationsStudio.Id);
        Require(Window.GetWindow(_view) == window && _view == window.Show<ComplexOperationsStudio>().View,
            "Navigation did not mount the actual ComplexOperationsStudio");
        _graph = Named<Canvas>(_view, "مخطط مسارات العملية");
        _library = Named<ListBox>(_view, "العمليات");
        Require(window.FlowDirection == FlowDirection.RightToLeft && _view.FlowDirection == FlowDirection.RightToLeft
            && _library.FlowDirection == FlowDirection.RightToLeft && _graph.FlowDirection == FlowDirection.LeftToRight,
            "Expected RTL Studio/library with an LTR graph coordinate space");
    }

    public string CreateAndSave(ThemeService theme)
    {
        Require(!_window.IsDirty && _window.Design.ComplexOperations.Count == 0 && !ActionButton(_view, "＋ عقدة").IsEnabled,
            "Blank system must have no editable graph");
        CreateDraft(_view, Name);
        var id = Draft.OperationId;
        Require(_window.IsDirty && Draft.Name == Name && Draft.Status == OperationStatus.Draft && Draft.SystemId == _window.SystemId
            && Draft.CreatedBy == _window.S.User.UserName && (_library.SelectedItem as ListBoxItem)?.Tag as string == id,
            "New draft identity, ownership or library selection is wrong");
        Require(!ActionButton(_view, "▶ تشغيل").IsEnabled && ActionButton(_view, "اختبار").IsEnabled,
            "Draft should permit testing, not live execution");
        Require(Draft.Nodes.Count == 2 && Node(OperationKind.Start).Next == Node(OperationKind.End).Id,
            "New draft did not create Start → End");
        CheckGraph(2);
        CheckLayoutAndTheme(theme);

        var kinds = Named<ComboBox>(_view, "نوع العقدة الجديدة");
        kinds.SelectedItem = kinds.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, OperationKind.Validate));
        Click(_view, "＋ عقدة");
        CheckChain();
        var condition = Editor("شرط منطقي");
        Require(condition.FlowDirection == FlowDirection.LeftToRight && Editor("اسم العقدة").FlowDirection == FlowDirection.RightToLeft,
            "Node inspector must keep formulas LTR and Arabic labels/values RTL");
        condition.BringIntoView();
        Pump();
        Require(condition.Focus(), "Could not focus the condition editor");
        condition.Text = Condition;
        Require(ActionButton(_view, "✓ تحقق").Focus(), "Could not move focus out of the condition editor");
        Pump();
        Require(Node(OperationKind.Validate).Expression == Condition, "Inspector did not commit on focus loss");
        Click(_view, "●");
        Require(Node(OperationKind.Validate).Breakpoint, "Breakpoint did not affect the selected node");
        Click(_view, "↶");
        Require(!Node(OperationKind.Validate).Breakpoint && Editor("شرط منطقي").Text == Condition, "Undo lost the edited expression");
        Click(_view, "↷");
        Require(Node(OperationKind.Validate).Breakpoint, "Redo did not restore the breakpoint");

        // Temporarily bypass the middle node using actual graph port and destination handlers.
        var start = Card(OperationKind.Start);
        MouseDown(Find<TextBlock>(start, "next port", text => text.Text == "◉ التالي"));
        MouseDown(Card(OperationKind.End));
        Require(Node(OperationKind.Start).Next == Node(OperationKind.End).Id, "Graph port did not change the route");
        Click(_view, "↶");
        CheckChain();
        Click(_view, "＋");
        Require(_graph.LayoutTransform is ScaleTransform { ScaleX: > 1, ScaleY: > 1 }, "Zoom did not enlarge graph");
        Click(_view, "✓ تحقق");
        Require(Visuals<TextBlock>(_view).Any(t => t.IsVisible && t.Text.Contains($"✓ تعريف «{Name}»")), "Validation did not report success");
        Require(_window.S.Sys.Context.Design.ComplexOperations.Count == 0, "Unsaved draft leaked into the live design");
        Click(_view, "حفظ");
        Require(!_window.IsDirty && _window.S.Sys.Context.Design.ComplexOperations.Single().OperationId == id,
            "Save did not apply the draft to the system");
        return id;
    }

    public void CheckReopened(string id)
    {
        Require(Draft.OperationId == id && Draft.Name == Name && Draft.Status == OperationStatus.Draft,
            "Reopened system did not retain the saved draft");
        CheckChain();
        Require(Node(OperationKind.Validate) is { Breakpoint: true, Expression: Condition }, "Saved node settings missing");
        Require(Editor("الاسم العربي").Text == Name && Editor("الاسم الإنجليزي").FlowDirection == FlowDirection.LeftToRight,
            "Reopened operation inspector is wrong");
        var filter = Named<ComboBox>(_view, "عرض العمليات");
        filter.SelectedItem = "المنشورة";
        Pump();
        Require(_library.Items.Count == 1 && _library.Items[0] is ListBoxItem { IsEnabled: false }, "Published filter included a draft");
        filter.SelectedItem = "المحفوظة";
        Pump();
        Require((_library.SelectedItem as ListBoxItem)?.Tag as string == id, "Saved filter did not restore selection");
    }

    private Border Card(OperationKind kind) => _graph.Children.OfType<Border>().Single(b =>
        Visuals<TextBlock>(b).Any(t => t.Text.EndsWith(Node(kind).Name, StringComparison.Ordinal)));

    private void CheckChain()
    {
        var middle = Node(OperationKind.Validate);
        Require(Draft.Nodes.Count == 3 && Node(OperationKind.Start).Next == middle.Id && middle.Next == Node(OperationKind.End).Id,
            "Expected Start → Validate → End");
        CheckGraph(3);
    }

    private void CheckGraph(int count)
    {
        Require(_graph.Children.OfType<Border>().Count() == count && _graph.Children.OfType<Polyline>().Count() == count - 1
            && _graph.Children.OfType<Polygon>().Count() == count - 1, "Rendered card or edge count mismatch");
        foreach (var node in Draft.Nodes)
        {
            var card = Card(node.Kind);
            Require(card.IsVisible && card.FlowDirection == FlowDirection.RightToLeft && card.ActualHeight > 0
                && Canvas.GetLeft(card) == node.X && Canvas.GetTop(card) == node.Y, $"Invalid RTL card layout for {node.Kind}");
        }
    }

    private void CheckLayoutAndTheme(ThemeService theme)
    {
        var viewport = Find<ScrollViewer>(_view, "graph viewport", s => s.Content == _graph);
        static double Center(FrameworkElement el) => el.PointToScreen(new Point(el.ActualWidth / 2, el.ActualHeight / 2)).X;
        var wide = viewport.ViewportWidth;
        foreach (var (width, height) in new[] { (960, 720), (1440, 900) })
        {
            _window.Width = width;
            _window.Height = height;
            Pump();
            var editor = Editor("اسم العقدة");
            Require(viewport.ViewportWidth > 100 && viewport.ViewportHeight > 60 && editor.ActualWidth > 0 && _library.ActualWidth > 0
                && Center(editor) < Center(viewport) && Center(viewport) < Center(_library), $"Unusable or reversed panes at {width}×{height}");
            if (width == 960) Require(viewport.ViewportWidth < wide, "Viewport did not respond to resize");
        }
        var start = Card(OperationKind.Start);
        var dark = ((SolidColorBrush)start.Background).Color;
        theme.ApplyPlatform(dark: false);
        Pump();
        Require(start.Background is SolidColorBrush light && light.Color != dark && light.Color == ((SolidColorBrush)start.FindResource("Hh.Surface")).Color,
            "Card background did not follow the live light theme");
        theme.ApplyPlatform(dark: true);
        Pump();
        Require(((SolidColorBrush)start.Background).Color == dark, "Card did not return to the dark theme");
    }
}
