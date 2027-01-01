using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HudHud360.App.Manager;

public partial class ManagerWindow : Window, Infrastructure.Layout.ILayoutScope
{
    private readonly ManagerViewModel _vm;
    private readonly DispatcherTimer _autoBackup = new() { Interval = TimeSpan.FromMinutes(10) };
    public string LayoutScope => "manager";

    public ManagerWindow()
    {
        AppHost.Platform.Security.DemandAdmin(AppHost.S, "فتح مدير المنصة");   // defence in depth: only platform administrators get here
        InitializeComponent();
        _vm = AppHost.Services.GetRequiredService<ManagerViewModel>();
        DataContext = _vm;
        if (AppHost.Session is { } me) SignedInText.Text = $"مدير المنصة: {me.DisplayName} ({me.UserName})";
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        _vm.PropertyChanged += SyncNavigation;
        Loaded += async (_, _) =>
        {
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            if (!IsLoaded) return;
            try { UiGalleryHost.Content = UiGallery.Build(); } catch (Exception ex) { AppHost.Log("Manager").LogWarning(ex, "تعذّر بناء معرض المكونات"); }
            _vm.RefreshAll();
            await _vm.RunAutoBackupsAsync();
        };
        Activated += (_, _) => VerifyCurrentAccess();
        AppHost.Platform.Security.AccessChanged += AccessChanged;
        _autoBackup.Tick += async (_, _) => await _vm.RunAutoBackupsAsync();
        _autoBackup.Start();
        Closing += (_, e) =>
        {
            var open = Application.Current.Windows.OfType<ISystemWindow>().Count();
            if (open > 0 && !Ui.Confirm($"توجد {open} نافذة نظام مفتوحة. سيتم إغلاقها جميعاً. هل تريد الخروج؟", "خروج", yes: "خروج")) e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            _autoBackup.Stop();
            AppHost.Platform.Security.AccessChanged -= AccessChanged;
            _vm.PropertyChanged -= SyncNavigation;
            DataContext = null;
            _vm.EndSession();
            Infrastructure.Layout.LayoutService.Flush();
        };
        SizeChanged += (_, _) => SideColumn.MaxWidth = Math.Clamp(ActualWidth - 492, SideColumn.MinWidth, 420);
        // sidebar width: resizable, remembered (UI state only, {Root}/Layouts/manager.layout.json)
        var store = Infrastructure.Layout.LayoutService.Store;
        if (store.GetValue(LayoutScope, "manager/nav/width") is { } w) SideColumn.Width = new GridLength(Math.Clamp(w, SideColumn.MinWidth, SideColumn.MaxWidth));
        void PersistSide() { store.SetValue(LayoutScope, "manager/nav/width", Math.Round(SideColumn.ActualWidth)); Infrastructure.Layout.LayoutService.MarkDirty(LayoutScope); }
        SideSplitter.DragCompleted += (_, _) => PersistSide();
        SideSplitter.KeyUp += (_, e) => { if (e.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right) PersistSide(); };
        SideSplitter.MouseDoubleClick += (_, _) => { SideColumn.Width = new GridLength(230); PersistSide(); };
    }

    private bool _checkingAccess;
    private void AccessChanged(Engines.Security.AccessChange change)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (IsLoaded && AppHost.Session?.AccountId == change.AccountId) VerifyCurrentAccess();
        });
    }

    private void VerifyCurrentAccess()
    {
        if (_vm.Loading || _checkingAccess) return;
        _checkingAccess = true;
        try
        {
            Ui.Run(() =>
            {
                try { AppHost.Platform.Security.DemandAdmin(AppHost.S, "عرض مدير المنصة"); }
                catch { _vm.EndSession(); throw; }
                _vm.RefreshNotifications();
            }, "تحديث الإشعارات");
        }
        finally { _checkingAccess = false; }
    }

    private void Security_Click(object sender, RoutedEventArgs e)
    {
        var open = Application.Current.Windows.OfType<Security.SecurityCenterWindow>().FirstOrDefault();
        if (open is not null) { open.Activate(); return; }
        Ui.Run(() => new Security.SecurityCenterWindow { Owner = this }.Show(), "مركز الأمان");
    }

    private void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (!Ui.Confirm("تسجيل الخروج من المنصة؟ ستُغلق كل النوافذ المفتوحة.", "تسجيل الخروج", yes: "خروج")) return;
        PlatformShell.SignOut();
    }

    private void Ai_Click(object sender, RoutedEventArgs e)
    {
        var existing = Application.Current.Windows.OfType<Ai.AiAssistantWindow>().FirstOrDefault();
        if (existing is not null) { existing.Activate(); return; }
        Ui.Run(() => new Ai.AiAssistantWindow(systemId: "") { Owner = this }.Show(), "ذكاء هدهد ٣٦٠");
    }

    private void SyncNavigation(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ManagerViewModel.Section)) return;
        foreach (var button in Navigation.Children.OfType<RadioButton>())
            if (button.Tag is string tag && int.TryParse(tag, out var index) && index == _vm.Section)
            {
                button.IsChecked = true;
                button.BringIntoView();
                break;
            }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && int.TryParse(tag, out var i) && _vm is not null) _vm.Section = i;
    }

    private void Template_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is ListBox list && e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list, source) is ListBoxItem
            && _vm.CreateFromTemplateCommand.CanExecute(null)) _vm.CreateFromTemplateCommand.Execute(null);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SystemCardViewModel card } btn) return;
        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft, PlacementTarget = btn };
        void Item(string header, System.Windows.Input.ICommand cmd)
        {
            var mi = new MenuItem { Header = header, Command = cmd, CommandParameter = card };
            menu.Items.Add(mi);
        }
        Item("✎ الاسم والوصف واللون", _vm.EditInfoCommand);
        Item("🖼 الشعار", _vm.SetLogoCommand);
        Item("⧉ نسخ النظام", _vm.CopyCommand);
        menu.Items.Add(new Separator());
        Item("💾 نسخة احتياطية الآن", _vm.BackupNowCommand);
        Item("↺ استعادة من نسخة", _vm.RestoreSystemCommand);
        Item("📤 تصدير حزمة (.hh360)", _vm.ExportPackageCommand);
        Item("★ حفظ كقالب", _vm.SaveAsTemplateCommand);
        menu.Items.Add(new Separator());
        Item("🩺 فحص السلامة", _vm.CheckIntegrityCommand);
        Item("🧹 تنظيف الجداول المتقاعدة", _vm.PurgeRetiredCommand);
        Item("📂 فتح مجلد النظام", _vm.OpenFolderCommand);
        menu.Items.Add(new Separator());
        Item("🗑 حذف النظام", _vm.DeleteCommand);
        menu.IsOpen = true;
    }
}
