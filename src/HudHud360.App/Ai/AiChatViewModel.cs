using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using HudHud360.AI;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;

namespace HudHud360.App.Ai;

/// <summary>
/// AiChatViewModel — the MVVM view-model behind the HudHud AI assistant window.
/// Wraps the AiEngine, exposes the conversation, model info and first-run status,
/// and routes user input through the engine (guard → RAG → inference → tools).
/// </summary>
public sealed class AiChatViewModel : INotifyPropertyChanged
{
    private readonly AiEngine _engine;
    private readonly string _systemId;
    private readonly Func<string, bool> _approver;

    private string _input = "";
    private bool _busy;
    private string _status = "جاهز — الذكاء المحلي يعمل على الجهاز دون اتصال خارجي.";

    public AiChatViewModel(AiEngine engine, string systemId, Func<string, bool> approver)
    {
        _engine = engine;
        _systemId = systemId;
        _approver = approver;
        Messages.Add(new AiChatMessage(AiRole.Assistant,
            "مرحباً! أنا ذكاء هدهد ٣٦٠ المحلي. أستطيع تصميم أنظمة من وصفك، تحليل البيانات، الإجابة من معرفة المنصة، وتشغيل أدوات النظام تحت إذنك. ماذا تود أن تفعل؟"));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<AiChatMessage> Messages { get; } = [];
    public string Input
    {
        get => _input;
        set { _input = value; OnPropertyChanged(); }
    }
    public bool Busy
    {
        get => _busy;
        set { _busy = value; OnPropertyChanged(); }
    }
    public string Status
    {
        get => _status;
        set { _status = value; OnPropertyChanged(); }
    }

    public string ModelName => _engine.Models.Selected.DisplayName;
    public bool LocalOnly => _engine.Config.LocalOnly;
    public bool TelemetryDisabled => _engine.Config.TelemetryDisabled;
    public int ToolCount => _engine.Tools.All.Count;
    public int KnowledgeCount => _engine.Knowledge.Documents.Count;

    /// <summary>Sends the current input through the AI engine and appends the reply.</summary>
    public async Task SendAsync()
    {
        var text = Input.Trim();
        if (string.IsNullOrEmpty(text) || Busy) return;

        Messages.Add(new AiChatMessage(AiRole.User, text));
        Input = "";
        Busy = true;
        Status = "أفكر محلياً…";
        try
        {
            var reply = await _engine.Chat.ChatAsync(text, CancellationToken.None);
            Messages.Add(new AiChatMessage(AiRole.Assistant, reply.Text));
            Status = reply.OnnxUsed ? "تم الرد بنموذج ONNX التجريبي المحلي (ليس المسار الافتراضي)." : "تم الرد بالمحرك المحلي (هيوريستيكي).";
        }
        catch (Exception ex)
        {
            Messages.Add(new AiChatMessage(AiRole.Assistant, "حدث خطأ أثناء المعالجة: " + ex.Message));
            Status = "حدث خطأ.";
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Generates a system plan from the current input and shows it for review.</summary>
    public async Task GenerateSystemAsync()
    {
        var text = Input.Trim();
        if (string.IsNullOrEmpty(text) || Busy) return;

        Messages.Add(new AiChatMessage(AiRole.User, text));
        Input = "";
        Busy = true;
        Status = "أصمم النظام محلياً…";
        try
        {
            var planJson = _engine.GenerateSystemPlan(text);
            Messages.Add(new AiChatMessage(AiRole.Assistant,
                "هذا هو مقترح النظام. راجعته قبل التطبيق — لا يتم إنشاء أي شيء حتى توافق:\n\n" + planJson));
            Status = "تم إنشاء المقترح. راجعته قبل التطبيق.";
        }
        catch (Exception ex)
        {
            Messages.Add(new AiChatMessage(AiRole.Assistant, "حدث خطأ: " + ex.Message));
            Status = "حدث خطأ.";
        }
        finally
        {
            Busy = false;
        }
    }

    public void ClearConversation()
    {
        Messages.Clear();
        Messages.Add(new AiChatMessage(AiRole.Assistant, "تم مسح المحادثة. كيف يمكنني مساعدتك؟"));
        Status = "تم مسح المحادثة.";
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record AiChatMessage(AiRole Role, string Content)
{
    public bool IsUser => Role == AiRole.User;
}
