using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.App.Studio;

namespace HudHud360.WindowsSmoke;

internal static class Wpf
{
    private static string? _expectedName;
    private static Exception? _dialogFailure;

    public static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Pump()
    {
        var app = Application.Current;
        app.MainWindow?.UpdateLayout();
        app.Dispatcher.Invoke(() => app.MainWindow?.UpdateLayout(), DispatcherPriority.ApplicationIdle);
        if (_dialogFailure != null) throw new InvalidOperationException("Unexpected dialog or prompt failure", _dialogFailure);
    }

    public static IEnumerable<T> Visuals<T>(DependencyObject root) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var item in Visuals<T>(child)) yield return item;
        }
    }

    public static T Find<T>(DependencyObject root, string description, Func<T, bool> predicate) where T : FrameworkElement
    {
        var matches = Visuals<T>(root).Where(x => x.IsVisible && predicate(x)).ToList();
        Require(matches.Count == 1, $"Expected one visible {typeof(T).Name} '{description}', found {matches.Count}");
        return matches[0];
    }

    public static T Named<T>(DependencyObject root, string name) where T : FrameworkElement =>
        Find<T>(root, name, x => AutomationProperties.GetName(x) == name);

    public static Button ActionButton(DependencyObject root, string caption) =>
        Find<Button>(root, caption, b => Equals(b.Content, caption));

    private static void Invoke(Button button)
    {
        Require(button.IsVisible && button.IsEnabled && button.ActualWidth > 0 && button.ActualHeight > 0,
            $"Button unavailable: {button.Content}");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    public static void Click(DependencyObject root, string caption)
    {
        var button = ActionButton(root, caption);
        button.BringIntoView();
        Pump();
        Invoke(button);
        Pump();
    }

    public static void MouseDown(FrameworkElement element)
    {
        element.BringIntoView();
        Pump();
        var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        { RoutedEvent = UIElement.MouseLeftButtonDownEvent };
        element.RaiseEvent(e);
        Require(e.Handled, $"Graph ignored mouse down on {element}");
        Pump();
    }

    public static void CreateDraft(FrameworkElement view, string name)
    {
        _expectedName = name;
        Click(view, "＋ جديدة");
        Require(_expectedName == null, "New did not open the name dialog");
    }

    // Ui.Run converts exceptions into modal error windows. Handle these inside ShowDialog's nested
    // dispatcher loop; never accept an arbitrary dialog, never throw back into Ui.Run.
    public static void WatchDialogs()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().LastOrDefault(w => w is not StudioWindow && w is not ActionEditor && w.IsVisible && w.IsLoaded);
            if (dialog == null) return;
            try
            {
                dialog.UpdateLayout();
                if (_expectedName is not { } name || dialog is not FormDialog { Title: "عملية جديدة" } form)
                    throw new InvalidOperationException($"{dialog.Title}: {Visuals<TextBox>(dialog).FirstOrDefault()?.Text}");
                _expectedName = null;
                var input = Find<TextBox>(form, "اسم العملية", box => !box.IsReadOnly);
                Require(input.FlowDirection == FlowDirection.RightToLeft, "Name prompt is not RTL");
                input.Text = name;
                Invoke(form.OkButton);
                Require(form.DialogResult == true, "Draft name was rejected");
            }
            catch (Exception ex)
            {
                _dialogFailure ??= ex;
                if (dialog.IsVisible) dialog.Close();
            }
        };
        timer.Start();
    }
}
