using System.Windows;
using System.Windows.Threading;
using HudHud360.AI;
using HudHud360.App.Infrastructure;
using HudHud360.Engines.Security;

namespace HudHud360.App.Ai;

/// <summary>
/// AiAssistantWindow — the HudHud AI (Local Intelligence Engine) chat window.
/// Opens for both platform administrators and system users. Constructs a scoped AiEngine
/// bound to the current session/system and respects the platform's permissions.
/// </summary>
public partial class AiAssistantWindow : Window
{
    private readonly AiChatViewModel _vm;
    private readonly AiEngine _engine;
    private readonly SystemSession? _systemSession;

    public AiAssistantWindow(string? systemId = null)
    {
        Width = 860; Height = 660; MinWidth = 680; MinHeight = 520;
        FlowDirection = System.Windows.FlowDirection.RightToLeft;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "Hh.Bg");
        SetResourceReference(ForegroundProperty, "Hh.Text");
        SetResourceReference(FontFamilyProperty, "Hh.Font");
        FontSize = 14;
        var owner = Ui.ActiveWindow;
        if (owner is not null && owner != this && owner.IsLoaded) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        InitializeComponent();
        var dataRoot = AppHost.Paths.Root;
        _systemSession = !string.IsNullOrWhiteSpace(systemId) ? SystemSessions.Acquire(systemId, this) : null;
        var backend = _systemSession is null ? null : new SystemAiToolBackend(_systemSession.Sys, _systemSession.User);
        _engine = new AiEngine(
            AiConfiguration.Default,
            dataRoot,
            security: AppHost.Platform.Security,
            session: AppHost.Session,
            systemId: systemId ?? AppHost.Session?.AccountId ?? "",
            approver: name => ConfirmApproval(name),
            toolBackend: backend);
        _vm = new AiChatViewModel(_engine, systemId ?? "", name => ConfirmApproval(name));
        DataContext = _vm;

        // Converters are declared in XAML through x:Static and are available during
        // InitializeComponent; no post-load StaticResource mutation is required.
        Loaded += (_, _) => ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        Dispatcher.BeginInvoke(new Action(() =>
            MessagesScroll.ScrollToVerticalOffset(MessagesScroll.ExtentHeight)));
    }

    // XAML Click handlers must return void; the async work runs in a Task whose exceptions are handled
    // centrally here instead of escaping a fire-and-forget handler (HH-009).
    private void Suggest_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button b && b.Content is string text)
        {
            InputBox.Text = text;
            InputBox.Focus();
            InputBox.CaretIndex = InputBox.Text.Length;
        }
    }

    private void Send_Click(object sender, RoutedEventArgs e) => _ = SendAsync();

    private async Task SendAsync()
    {
        try { await _vm.SendAsync(); ScrollToEnd(); }
        catch (Exception ex) { ErrorHandler.Handle(ex, "ذكاء هدهد ٣٦٠"); }
    }

    private void GenerateSystem_Click(object sender, RoutedEventArgs e) => _ = GenerateSystemAsync();

    private async Task GenerateSystemAsync()
    {
        try { await _vm.GenerateSystemAsync(); ScrollToEnd(); }
        catch (Exception ex) { ErrorHandler.Handle(ex, "ذكاء هدهد ٣٦٠"); }
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => _vm.ClearConversation();

    /// <summary>Asks the user to approve a sensitive tool before the engine runs it.</summary>
    private bool ConfirmApproval(string toolName) =>
        Ui.Confirm($"الأداة «{toolName}» إجراء مؤثّر. هل توافق على تنفيذها؟", "الموافقة على الأداة", yes: "موافقة");

    protected override void OnClosed(EventArgs e)
    {
        _engine.Dispose();
        base.OnClosed(e);
    }
}
