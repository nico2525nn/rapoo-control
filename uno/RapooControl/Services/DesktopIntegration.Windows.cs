#if WINDOWS
using System.Drawing;
using System.Runtime.InteropServices;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RapooControl.Device;
using RapooControl.Localization;
using RapooControl.ViewModels;
using WinRT.Interop;

namespace RapooControl.Services;

/// <summary>Windows notification-area, close-to-tray, and window integration.</summary>
public sealed partial class DesktopIntegration : IDisposable
{
    public static DesktopIntegration Current { get; } = new();

    /// <summary>A tray menu item with what it shows; texts and check marks are refreshed together.</summary>
    private sealed record MenuEntry(MenuFlyoutItem Item, Func<string> Text, Func<bool>? IsChecked);

    private readonly List<MenuEntry> _entries = [];
    private Window? _window;
    private DispatcherQueue? _dispatcher;
    private MainViewModel? _viewModel;
    private TaskbarIcon? _tray;
    private bool _shutdown;
    private bool _trayHintShown;
    private Icon? _icon;
    private (int Size, TrayIconSpec Spec)? _drawn;

    public bool IsTrayReady => _tray?.IsCreated == true;

    public void Initialize(Window window, MainViewModel viewModel)
    {
        _window = window;
        _dispatcher = window.DispatcherQueue;
        _viewModel = viewModel;
        try
        {
            _tray = new TaskbarIcon
            {
                ContextFlyout = BuildMenu(viewModel),
                ContextMenuMode = ContextMenuMode.PopupMenu,
                NoLeftClickDelay = true,
                LeftClickCommand = new RelayCommand(ShowWindow),
            };
            UpdateTray();
            _tray.ForceCreate(enablesEfficiencyMode: false);
        }
        catch (Exception ex)
        {
            // Explorer may reject registration during startup. Keep the app
            // usable: the window is shown and close-to-tray stays disabled.
            AppLog.Error("create tray", ex);
            DisposeTray();
        }

        viewModel.StatusChanged += OnStatusChanged;
        DesktopPreferences.Current.Changed += OnStatusChanged;
        window.AppWindow.Closing += OnClosing;
        if (!App.IsSmokeCheck)
        {
            _ = PromoteAsync();
        }
    }

    private MenuFlyout BuildMenu(MainViewModel viewModel)
    {
        var loc = LocalizationService.Instance;
        var preferences = DesktopPreferences.Current;
        var menu = new MenuFlyout();

        MenuFlyoutItem Add(MenuFlyoutItem item, Func<string> text, Func<bool>? isChecked = null)
        {
            _entries.Add(new MenuEntry(item, text, isChecked));
            menu.Items.Add(item);
            return item;
        }
        void Command(StringKey text, Action action) =>
            Add(new MenuFlyoutItem(), () => loc.Get(text)).Command = new RelayCommand(action);
        void Toggle(StringKey text, Func<bool> isChecked, Func<Task> action) =>
            Add(new ToggleMenuFlyoutItem(), () => loc.Get(text), isChecked).Command = new RelayCommand(() => _ = RunAsync(action));
        void Mode(StringKey text, PollingMode mode) =>
            Toggle(text, () => viewModel.Mode == mode, () => viewModel.Device.SetModeAsync(mode));

        Add(new MenuFlyoutItem { IsEnabled = false }, () => loc.Format(StringKey.TrayBattery, viewModel.BatteryText));
        menu.Items.Add(new MenuFlyoutSeparator());
        Command(StringKey.OpenRapooControl, ShowWindow);
        Command(StringKey.Reload, () => _ = RunAsync(() => viewModel.Device.ReadAsync()));
        menu.Items.Add(new MenuFlyoutSeparator());
        Mode(StringKey.NormalMode, PollingMode.Normal);
        Mode(StringKey.LowFrequencyMode, PollingMode.LowFrequency);
        Mode(StringKey.PassiveMode, PollingMode.Passive);
        Toggle(StringKey.DemoMode, () => viewModel.IsDemoMode, () => viewModel.Device.SetDemoAsync(!viewModel.IsDemoMode));
        menu.Items.Add(new MenuFlyoutSeparator());
        Toggle(StringKey.StartWithWindows, () => preferences.AutoStart, () => preferences.SetAutoStart(!preferences.AutoStart)
            ? Task.CompletedTask
            : throw new LocalizedException(StringKey.StartupSettingSaveFailed));
        Command(StringKey.Quit, Quit);
        return menu;
    }

    public void HideWindow()
    {
        try
        {
            _window?.AppWindow.Hide();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            AppLog.Warn("hide window", ex);
        }
    }

    public void ShowWindow()
    {
        if (_window is null)
        {
            return;
        }
        try
        {
            var presenter = _window.AppWindow.Presenter as OverlappedPresenter;
            if (presenter?.State == OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }
            _window.AppWindow.Show();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            AppLog.Warn("show window", ex);
        }

        try
        {
            _window.Activate();
            var handle = WindowNative.GetWindowHandle(_window);
            if (handle != IntPtr.Zero)
            {
                ForceForeground(handle);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            AppLog.Warn("activate window", ex);
        }
    }

    public void Dispose() => Shutdown();

    public void Shutdown()
    {
        if (_shutdown)
        {
            return;
        }
        _shutdown = true;
        if (_viewModel is not null)
        {
            _viewModel.StatusChanged -= OnStatusChanged;
        }
        DesktopPreferences.Current.Changed -= OnStatusChanged;

        // On the ProcessExit thread the OS reclaims the icon; touching the
        // WinRT window/dispatcher there can throw RPC_E_WRONG_THREAD.
        if (_dispatcher?.HasThreadAccess == true)
        {
            DisposeTray();
        }
        _tray = null;
    }

    private void DisposeTray()
    {
        try
        {
            _tray?.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Warn("dispose tray", ex);
        }
        _tray = null;
        _icon?.Dispose();
        _icon = null;
        _drawn = null;
    }

    private void OnStatusChanged(object? sender, EventArgs e) => RunOnUiThread(UpdateTray);

    private void RunOnUiThread(Action action)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            action();
            return;
        }
        _dispatcher.TryEnqueue(() => action());
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_shutdown || !DesktopPreferences.Current.CloseToTray || !IsTrayReady)
        {
            // Normal close: release the tray while the UI dispatcher is alive.
            Shutdown();
            return;
        }
        args.Cancel = true;
        try
        {
            sender.Hide();
        }
        catch (Exception ex)
        {
            // Hiding failed (Explorer restart, lost registration). Let the
            // close proceed so the user is not left with an invisible window.
            AppLog.Warn("tray hide", ex);
            args.Cancel = false;
            Shutdown();
            return;
        }
        if (_trayHintShown)
        {
            return;
        }

        _trayHintShown = true;
        Notify(LocalizationService.Instance.Get(StringKey.TrayHint), NotificationIcon.Info);
    }

    private void Notify(string text, NotificationIcon icon)
    {
        try
        {
            _tray?.ShowNotification("Rapoo Control", text, icon);
        }
        catch (Exception ex)
        {
            AppLog.Warn("tray notification", ex);
        }
    }

    private void Quit()
    {
        Shutdown(); // first, so closing the window is not turned into hiding it
        _window?.Close();
    }

    private void UpdateTray()
    {
        if (_tray is null || _viewModel is null)
        {
            return;
        }

        try
        {
            DrawIcon(_tray, new TrayIconSpec(
                Connected: _viewModel.IsDeviceConnected,
                HasBattery: _viewModel.HasBattery,
                Percentage: _viewModel.BatteryPercent,
                Charging: _viewModel.IsCharging,
                Sleeping: _viewModel.IsSleeping));
            var tooltip = _viewModel.TrayTooltip;
            _tray.ToolTipText = tooltip.Length > 63 ? tooltip[..60] + "..." : tooltip;
        }
        catch (Exception ex)
        {
            // A dispatched callback must never take the UI down; the next
            // successful update retries because _drawn was not advanced.
            AppLog.Warn("tray update", ex);
        }
        RefreshMenu();
    }

    private void DrawIcon(TaskbarIcon tray, TrayIconSpec spec)
    {
        var wanted = (TrayIconRenderer.GetTraySize(), spec); // the size follows the taskbar's scale
        if (wanted == _drawn)
        {
            return;
        }
        var icon = TrayIconRenderer.Render(wanted.Item1, spec);
        tray.Icon = icon;
        _icon?.Dispose(); // the shell keeps its own copy of the handle it was given
        _icon = icon;
        _drawn = wanted;
    }

    private void RefreshMenu()
    {
        foreach (var (item, text, isChecked) in _entries)
        {
            item.Text = text();
            if (item is ToggleMenuFlyoutItem toggle && isChecked is not null)
            {
                toggle.IsChecked = isChecked();
            }
        }
    }

    /// <summary>
    /// Runs a menu action. Its failure is shown as a notification, because the window is usually hidden. The
    /// menu is refreshed either way: the click already flipped the check mark.
    /// </summary>
    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
            _viewModel?.ClearError();
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
        catch (Exception ex)
        {
            _viewModel?.SetError(ex);
            Notify(LocalizationService.Instance.ErrorText(ex), NotificationIcon.Warning);
        }
        UpdateTray();
    }

    private static async Task PromoteAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(2));
        if (Environment.ProcessPath is { } path)
        {
            TrayVisibility.Promote(path);
        }
    }

    private static void ForceForeground(IntPtr hwnd)
    {
        var foreground = GetForegroundWindow();
        var foregroundThread = GetWindowThreadProcessId(foreground, out _);
        var currentThread = GetCurrentThreadId();
        var attached = foregroundThread != 0 &&
            foregroundThread != currentThread &&
            AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);
}
#endif
