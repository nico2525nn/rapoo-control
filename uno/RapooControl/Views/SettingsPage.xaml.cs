using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RapooControl.Device;
using RapooControl.Services;
using RapooControl.ViewModels;

namespace RapooControl.Views;

public sealed partial class SettingsPage : Page, IConfigPageActions
{
    private bool _languageReady;
    private bool _trayPrefsReady;

    /// <summary>Only the mice the app can configure, so keyboards and other Rapoo devices stay root-only.</summary>
    private static readonly string UdevInstallCommand =
        $"echo 'SUBSYSTEM==\"hidraw\", ATTRS{{idVendor}}==\"24ae\", ATTRS{{idProduct}}==\"{Catalog.UdevProducts}\", MODE=\"0660\", TAG+=\"uaccess\"' | " +
        "sudo tee /etc/udev/rules.d/70-rapoo-vt9pro.rules && sudo udevadm control --reload-rules && sudo udevadm trigger";

    private MainViewModel ViewModel => App.Instance.ViewModel;
    public PageFeedback Feedback { get; } = new();

    public bool CanReload => !Feedback.IsBusy && ViewModel.CanConfigureDevice;
    public bool CanApply => false;

    public bool HasApply => false;
    public event EventHandler? ActionsChanged;

    public SettingsPage()
    {
        InitializeComponent();
        LocalizationService.Instance.Apply(this);
        Feedback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PageFeedback.IsBusy))
            {
                UpdateControls();
            }
        };
        LanguageCombo.SelectedIndex = LocalizationService.Instance.IsJapanese ? 1 : 0;
        LanguageCombo.DropDownClosed += LanguageCombo_DropDownClosed;
        _languageReady = true;
        DesktopPreferences.Current.Load();
        ApplyPreferencesToControls();
        DesktopPreferences.Current.Changed += OnPreferencesChanged;
    }

    private void ApplyPreferencesToControls()
    {
        _trayPrefsReady = false;
        CloseToTraySwitch.IsOn = DesktopPreferences.Current.CloseToTray;
        AutoStartSwitch.IsOn = DesktopPreferences.Current.AutoStart;
        StartHiddenSwitch.IsOn = DesktopPreferences.Current.StartHidden;
        _trayPrefsReady = true;
    }

    private void OnPreferencesChanged(object? sender, EventArgs e) => ApplyPreferencesToControls();

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.Instance.Apply(this);
        // Firmware support is a Windows capability, independent of the tray.
        FirmwareUpdateRow.Visibility = OperatingSystem.IsWindows()
            ? Visibility.Visible
            : Visibility.Collapsed;
        CloseToTrayRow.Visibility = AutoStartService.SupportsTray
            ? Visibility.Visible
            : Visibility.Collapsed;
        StartHiddenRow.Visibility = AutoStartService.SupportsStartHidden
            ? Visibility.Visible
            : Visibility.Collapsed;
        LanguageCombo.SelectedIndex = LocalizationService.Instance.IsJapanese ? 1 : 0;
        DesktopPreferences.Current.Load();
        ApplyPreferencesToControls();
        ViewModel.PropertyChanged += DeviceStatusChanged;
        UdevCommandBox.Text = UdevInstallCommand;
        UdevCard.Visibility = OperatingSystem.IsLinux() ? Visibility.Visible : Visibility.Collapsed;
        UpdateControls();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => ViewModel.PropertyChanged -= DeviceStatusChanged;

    private void CopyUdev_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(UdevCommandBox.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            UdevFeedback.Text = LocalizationService.Instance.T("udev 設定コマンドをコピーしました。");
            UdevFeedback.Visibility = Visibility.Visible;
        }
        catch
        {
            UdevFeedback.Text = UdevCommandBox.Text;
            UdevFeedback.Visibility = Visibility.Visible;
        }
    }

    private void CloseToTray_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_trayPrefsReady)
        {
            return;
        }
        if (!DesktopPreferences.Current.SetCloseToTray(CloseToTraySwitch.IsOn))
        {
            ApplyPreferencesToControls();
            Feedback.Message = LocalizationService.Instance.T("トレイ設定を保存できませんでした。");
        }
    }

    private void AutoStart_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_trayPrefsReady)
        {
            return;
        }
        if (!DesktopPreferences.Current.SetAutoStart(AutoStartSwitch.IsOn))
        {
            ApplyPreferencesToControls();
            Feedback.Message = LocalizationService.Instance.T("スタートアップ設定を保存できませんでした。");
        }
    }

    private void StartHidden_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_trayPrefsReady)
        {
            return;
        }
        if (!DesktopPreferences.Current.SetStartHidden(StartHiddenSwitch.IsOn))
        {
            ApplyPreferencesToControls();
            Feedback.Message = LocalizationService.Instance.T("スタートアップ設定を保存できませんでした。");
        }
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ApplyLanguageSelection();

    private void LanguageCombo_DropDownClosed(object? sender, object e) =>
        ApplyLanguageSelection();

    private void ApplyLanguageSelection()
    {
        if (!_languageReady || LanguageCombo.SelectedItem is not ComboBoxItem { Tag: string language })
        {
            return;
        }
        var localization = LocalizationService.Instance;
        if (localization.Language == language)
        {
            return;
        }
        var saved = localization.SetLanguage(language);
        UdevFeedback.Visibility = Visibility.Collapsed;
        localization.Apply(App.Instance.MainWindow?.Content);
        ViewModel.RefreshLocalization();
        UpdateControls();
        Feedback.Message = saved
            ? language == "ja" ? "言語を日本語に変更しました。" : "Language changed to English."
            : localization.T("言語設定を保存できませんでした。");
    }

    private void DeviceStatusChanged(object? sender, PropertyChangedEventArgs e) => UpdateControls();

    public Task ReloadAsync() => CanReload
        ? Feedback.RunAsync(ViewModel.Device.ReadAsync, PageFeedback.Reloaded)
        : Task.CompletedTask;

    public Task ApplyAsync() => Task.CompletedTask;

    private async void PollingMode_Click(object sender, RoutedEventArgs e)
    {
        var restore = ViewModel.IsPassive;
        await Feedback.RunAsync(
            () => ViewModel.Device.SetModeAsync(restore ? PollingMode.Normal : PollingMode.Passive),
            restore ? "通常モードに戻しました。" : "0-TX モードに切り替えました。");
    }

    private async void DemoMode_Click(object sender, RoutedEventArgs e)
    {
        var enable = !ViewModel.IsDemoMode;
        await Feedback.RunAsync(() => ViewModel.Device.SetDemoAsync(enable), enable ? "デモモードを開始しました。" : "デモモードを終了しました。");
    }

    private void OpenUpdater_Click(object sender, RoutedEventArgs e) => BrowseUpdater_Click(sender, e);

    private async void FactoryReset_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanConfigureDevice)
        {
            return;
        }

        var confirmation = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "マウスを初期化しますか？",
            Content = "DPI、センサー、ボタンなど、マウス本体の設定が工場出荷時の状態に戻ります。",
            PrimaryButtonText = "初期化",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close,
        };
        LocalizationService.Instance.ApplyDialog(confirmation);
        var generation = ViewModel.DeviceGeneration;
        if (await confirmation.ShowAsync() != ContentDialogResult.Primary ||
            !ViewModel.CanConfigureDevice)
        {
            return;
        }

        await Feedback.RunAsync(() => ViewModel.Device.FactoryResetAsync(generation), "工場出荷時設定に戻しました。");
    }

    private void UpdateControls()
    {
        var idle = !Feedback.IsBusy;
        var loc = LocalizationService.Instance;
        var startupLabel = loc.T(OperatingSystem.IsWindows() ? "Windows スタートアップ" : "サインイン時に起動");
        AutoStartLabel.Header = startupLabel;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AutoStartSwitch, startupLabel);
        ModeButton.IsEnabled = idle;
        ModeButton.Content = loc.T(ViewModel.IsPassive ? "通常に戻す" : "0-TX に切り替え");
        DemoButton.IsEnabled = idle;
        DemoButton.Content = LocalizationService.Instance.T(ViewModel.IsDemoMode ? "終了" : "開始");
        UpdaterButton.IsEnabled = BrowseButton.IsEnabled = idle;
        ResetButton.IsEnabled = idle && ViewModel.CanConfigureDevice;
        MouseFirmware.Text = ViewModel.FirmwareText;
        DongleFirmware.Text = ViewModel.DongleFirmwareText;
        DeviceNotice.Text = ViewModel.ConnectionMessage;
        DeviceNotice.Visibility = DeviceNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionsChanged?.Invoke(this, EventArgs.Empty);
    }
}
