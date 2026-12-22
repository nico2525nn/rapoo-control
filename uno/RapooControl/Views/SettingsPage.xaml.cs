using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RapooControl.Device;
using RapooControl.Localization;
using RapooControl.Services;
using RapooControl.ViewModels;

namespace RapooControl.Views;

public sealed partial class SettingsPage : Page, IConfigPageActions
{
    private bool _languageReady;
    private bool _trayPrefsReady;
    private bool _udevCopied;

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
        LocalizationService.Instance.ApplyTypography(this);
        Feedback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PageFeedback.IsBusy))
            {
                UpdateControls();
            }
        };
        LanguageCombo.SelectedIndex = LocalizationService.Instance.IsJapanese ? 1 : 0;
        LanguageCombo.DropDownClosed += LanguageCombo_DropDownClosed;
        LocalizationService.Instance.LanguageChanged += (_, _) =>
        {
            UpdateControls();
            RefreshUdevFeedback();
        };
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
        LocalizationService.Instance.ApplyTypography(this);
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
            _udevCopied = true;
        }
        catch (Exception ex) when (ex is COMException or NotSupportedException or NotImplementedException)
        {
            // The clipboard is held by another app (CLIPBRD_E_CANT_OPEN) or absent; the feedback line shows the command instead.
            AppLog.Warn("copy udev command", ex);
            _udevCopied = false;
        }
        RefreshUdevFeedback();
        UdevFeedback.Visibility = Visibility.Visible;
    }

    private void RefreshUdevFeedback() =>
        UdevFeedback.Text = _udevCopied
            ? LocalizationService.Instance.Get(StringKey.UdevCommandCopied)
            : UdevCommandBox.Text;

    private void CloseToTray_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_trayPrefsReady)
        {
            return;
        }
        if (!DesktopPreferences.Current.SetCloseToTray(CloseToTraySwitch.IsOn))
        {
            ApplyPreferencesToControls();
            Feedback.Show(StringKey.TraySettingSaveFailed);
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
            Feedback.Show(StringKey.StartupSettingSaveFailed);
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
            Feedback.Show(StringKey.StartupSettingSaveFailed);
        }
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ApplyLanguageSelection();

    private void LanguageCombo_DropDownClosed(object? sender, object e) =>
        ApplyLanguageSelection();

    private void ApplyLanguageSelection()
    {
        if (!_languageReady || LanguageCombo.SelectedItem is not ComboBoxItem { Tag: string tag } ||
            !AppLanguageExtensions.TryParse(tag, out var language))
        {
            return;
        }
        var localization = LocalizationService.Instance;
        if (localization.Language == language)
        {
            return;
        }
        if (!localization.SetLanguage(language))
        {
            // The UI stayed in the old language; put the picker back to match.
            _languageReady = false;
            LanguageCombo.SelectedIndex = localization.IsJapanese ? 1 : 0;
            _languageReady = true;
            Feedback.Show(StringKey.LanguageSettingSaveFailed);
            return;
        }
        _udevCopied = false;
        UdevFeedback.Visibility = Visibility.Collapsed;
        UpdateControls();
        Feedback.Show(language == AppLanguage.Japanese
            ? StringKey.LanguageChangedToJapanese
            : StringKey.LanguageChangedToEnglish);
    }

    private void DeviceStatusChanged(object? sender, PropertyChangedEventArgs e) => UpdateControls();

    public Task ReloadAsync() => CanReload
        ? Feedback.RunAsync(ViewModel.Device.ReadAsync, StringKey.Reloaded)
        : Task.CompletedTask;

    public Task ApplyAsync() => Task.CompletedTask;

    private async void PollingMode_Click(object sender, RoutedEventArgs e)
    {
        var restore = ViewModel.IsPassive;
        await Feedback.RunAsync(
            () => ViewModel.Device.SetModeAsync(restore ? PollingMode.Normal : PollingMode.Passive),
            restore ? StringKey.NormalModeRestored : StringKey.PassiveModeEnabled);
    }

    private async void DemoMode_Click(object sender, RoutedEventArgs e)
    {
        var enable = !ViewModel.IsDemoMode;
        await Feedback.RunAsync(() => ViewModel.Device.SetDemoAsync(enable), enable ? StringKey.DemoModeStarted : StringKey.DemoModeEnded);
    }

    private void OpenUpdater_Click(object sender, RoutedEventArgs e) => BrowseUpdater_Click(sender, e);

    private async void FactoryReset_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanConfigureDevice)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        var confirmation = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = loc.Get(StringKey.FactoryResetTitle),
            Content = loc.Get(StringKey.ResetMouseDescription),
            PrimaryButtonText = loc.Get(StringKey.Reset),
            CloseButtonText = loc.Get(StringKey.Cancel),
            DefaultButton = ContentDialogButton.Close,
        };
        var generation = ViewModel.DeviceGeneration;
        if (await confirmation.ShowAsync() != ContentDialogResult.Primary ||
            !ViewModel.CanConfigureDevice)
        {
            return;
        }

        await Feedback.RunAsync(() => ViewModel.Device.FactoryResetAsync(generation), StringKey.FactoryResetCompleted);
    }

    private void UpdateControls()
    {
        var idle = !Feedback.IsBusy;
        var loc = LocalizationService.Instance;
        var startupKey = OperatingSystem.IsWindows() ? StringKey.StartWithWindows : StringKey.StartAtSignIn;
        Localize.SetHeaderKey(AutoStartLabel, startupKey);
        Localize.SetAutomationNameKey(AutoStartSwitch, startupKey);
        ModeButton.IsEnabled = idle;
        ModeButton.Content = loc.Get(ViewModel.IsPassive ? StringKey.ReturnToNormal : StringKey.SwitchToPassive);
        DemoButton.IsEnabled = idle;
        DemoButton.Content = loc.Get(ViewModel.IsDemoMode ? StringKey.Stop : StringKey.Start);
        UpdaterButton.IsEnabled = BrowseButton.IsEnabled = idle;
        ResetButton.IsEnabled = idle && ViewModel.CanConfigureDevice;
        MouseFirmware.Text = ViewModel.FirmwareText;
        DongleFirmware.Text = ViewModel.DongleFirmwareText;
        DeviceNotice.Text = ViewModel.ConnectionMessage;
        DeviceNotice.Visibility = DeviceNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionsChanged?.Invoke(this, EventArgs.Empty);
    }
}
