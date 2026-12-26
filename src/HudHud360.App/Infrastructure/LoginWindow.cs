using System.Windows;
using System.Windows.Controls;
using HudHud360.Engines.Security;
using HudHud360.Core.Common;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// Platform sign-in (1.3). One account per person for the whole platform; what it may open is decided by the platform
/// administrator's assignments. On the very first run (no account exists yet) the same window performs the secure first-run
/// setup of the platform administrator: there is no default account and no default password.
/// After sign-in, an account flagged "must change password" changes it before anything else.
/// </summary>
public sealed class LoginWindow : HhWindow
{
    private readonly bool _setup;
    private readonly TextBox _user = new();
    private readonly TextBox _display = new();
    private readonly PasswordBox _pass = new();
    private readonly PasswordBox _confirm = new();
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    public PlatformSession? Session { get; private set; }

    private PlatformSecurityService Sec => AppHost.Platform.Security;

    /// <summary>First-run password hint reflecting the actually enforced composition rules.</summary>
    private string PasswordHint()
    {
        var policy = Sec.Policy;
        var rules = new List<string> { $"الحد الأدنى {policy.MinPasswordLength} أحرف" };
        if (policy.PasswordStrength.RequireUppercase) rules.Add("حرف كبير");
        if (policy.PasswordStrength.RequireLowercase) rules.Add("حرف صغير");
        if (policy.PasswordStrength.RequireDigit) rules.Add("رقم");
        if (policy.PasswordStrength.RequireSymbol) rules.Add("رمز");
        return string.Join(" + ", rules) + "، ولا يطابق اسم المستخدم.";
    }

    private LoginWindow(bool setup) : base(setup ? $"إعداد {Brand.Name} لأول مرة" : $"تسجيل الدخول — {Brand.Name}", 440, 420, false)
    {
        _setup = setup;
        SizeToContent = SizeToContent.Height; MaxHeight = SystemParameters.WorkArea.Height; ResizeMode = ResizeMode.CanResizeWithGrip;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _error.SetResourceReference(TextBlock.StyleProperty, "Hh.TypeError");
        Hint.SetText(_user, "اسم المستخدم");
        Hint.SetText(_display, "الاسم الظاهر (اختياري)");
        var ok = Ui.Btn(setup ? "إنشاء حساب مدير المنصة" : "دخول", setup ? DoSetup : DoLogin, "Hh.PrimaryButton");
        ok.IsDefault = true; ok.Margin = new Thickness(0, 14, 0, 0);
        var panel = new StackPanel { Margin = new Thickness(12, 10, 12, 14) };
        // identity block: the FULL logo (mark + 360 + HudHud + هدهد ٣٦٠ + gold separator) centred above the form
        var mark = Ui.BrandFull(168); mark.HorizontalAlignment = HorizontalAlignment.Center; mark.Margin = new Thickness(0, 0, 0, 10);
        var name = Ui.Text(setup ? "إعداد حساب المدير" : "تسجيل الدخول", 21, true); name.HorizontalAlignment = HorizontalAlignment.Center; name.Margin = new Thickness(0, 0, 0, 14);
        panel.Children.Add(mark);
        panel.Children.Add(name);
        if (setup)
        {
            panel.Children.Add(Ui.Text("لا يوجد أي حساب بعد. أنشئ حساب مدير المنصة الآن؛ لا توجد كلمة مرور افتراضية ولا حساب مخفي. "
                + "مدير المنصة وحده يبني الأنظمة ويدير المستخدمين والصلاحيات. احفظ كلمة المرور في مكان آمن: لا يمكن استرجاعها.", 12, muted: true, wrap: true));
        }
        panel.Children.Add(Label("اسم المستخدم")); panel.Children.Add(_user);
        if (setup) { panel.Children.Add(Label("الاسم الظاهر")); panel.Children.Add(_display); }
        panel.Children.Add(Label("كلمة المرور")); panel.Children.Add(_pass);
        if (setup)
        {
            panel.Children.Add(Label("تأكيد كلمة المرور")); panel.Children.Add(_confirm);
            panel.Children.Add(Ui.Text(PasswordHint(), 11, muted: true));
        }
        panel.Children.Add(_error);
        panel.Children.Add(ok);
        _user.MinHeight = _display.MinHeight = _pass.MinHeight = _confirm.MinHeight = ok.MinHeight = 40;
        System.Windows.Automation.AutomationProperties.SetName(_user, "اسم المستخدم");
        System.Windows.Automation.AutomationProperties.SetName(_pass, "كلمة المرور");
        System.Windows.Automation.AutomationProperties.SetName(_confirm, "تأكيد كلمة المرور");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_error, System.Windows.Automation.AutomationLiveSetting.Assertive);
        Content = new ScrollViewer { Content = Ui.Card(panel, new Thickness(16)), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Loaded += (_, _) => _user.Focus();
        ContentRendered += (_, _) => { var f = FirstRendered; FirstRendered = null; f?.Invoke(); };
    }

    /// <summary>Raised once, when the first sign-in window has rendered (startup metric).</summary>
    public static event Action? FirstRendered;

    private static TextBlock Label(string text)
    {
        var label = new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 2) };
        label.SetResourceReference(StyleProperty, "Hh.TypeLabel");
        return label;
    }

    /// <summary>Shows first-run setup or sign-in. Returns null when the user closed the window.</summary>
    public static PlatformSession? Ask()
    {
        var w = new LoginWindow(AppHost.Platform.Security.NeedsSetup);
        return w.ShowDialog() == true ? w.Session : null;
    }

    private void DoSetup()
    {
        try
        {
            if (_pass.Password != _confirm.Password) { _error.Text = "كلمتا المرور غير متطابقتين."; return; }
            Session = Sec.SetupFirstAdmin(_user.Text.Trim(), _display.Text.Trim(), _pass.Password, Environment.MachineName);
            DialogResult = true;
        }
        catch (Core.Common.HudHudException ex) { _error.Text = ex.Message; }
    }

    private void DoLogin()
    {
        try
        {
            var s = Sec.Login(_user.Text.Trim(), _pass.Password, Environment.MachineName);
            if (s.MustChangePassword && !ForceChange(s, _pass.Password)) { Sec.Logout(s, "لم تُغيَّر كلمة المرور المؤقتة"); _pass.Clear(); return; }
            Session = s;
            DialogResult = true;
        }
        catch (Core.Common.HudHudException ex)
        {
            _error.Text = ex.Message;   // generic for wrong user/password: never reveals which part was wrong
            _pass.Clear(); _pass.Focus();
        }
    }

    /// <summary>First sign-in with a temporary password: the account must choose its own password before continuing.</summary>
    private bool ForceChange(PlatformSession s, string current)
    {
        while (true)
        {
            var np = Ui.PromptPassword("تغيير كلمة المرور", "يجب تغيير كلمة المرور المؤقتة قبل المتابعة. كلمة المرور الجديدة:", true, Sec.Policy.MinPasswordLength);
            if (np is null) return false;
            try { Sec.ChangeOwnPassword(s, current, np); return true; }
            catch (Core.Common.HudHudException ex) when (ex.Category is Core.Common.ErrorCategory.Validation) { Ui.Error(ex.Message, "تغيير كلمة المرور"); }
        }
    }
}
