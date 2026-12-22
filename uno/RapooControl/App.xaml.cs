using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using RapooControl.Device;
using RapooControl.Localization;
using RapooControl.Services;
using RapooControl.ViewModels;

namespace RapooControl;

public partial class App : Application
{
    public static App Instance => (App)Current;

    public MainViewModel ViewModel { get; }

    public Window? MainWindow { get; private set; }

    /// <summary>The release smoke check: nothing is saved and nothing in the user's profile is touched.</summary>
    internal static bool IsSmokeCheck => Environment.GetEnvironmentVariable("RAPOO_SMOKE") == "1";

    private readonly bool _startHidden;
    private bool _closing;

    public App()
    {
        InitializeComponent();
        // These do not handle anything; they make sure a crash or a lost task failure leaves a trace in app.log.
        UnhandledException += (_, e) => AppLog.Error("unhandled (UI thread)", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Error("unhandled", e.ExceptionObject as Exception ?? new InvalidOperationException($"{e.ExceptionObject}"));
        TaskScheduler.UnobservedTaskException += (_, e) => AppLog.Error("unobserved task", e.Exception);
        LocalizationService.Instance.Initialize(persist: !IsSmokeCheck);
        if (IsSmokeCheck)
        {
            DesktopPreferences.Current.UseSmokeDefaults();
        }
        DesktopPreferences.Current.Load();

        _startHidden = ShouldStartHidden();
        try
        {
            if (!SingleInstance.Current.TryAcquire(requestShow: !_startHidden))
            {
                Environment.Exit(0);
            }
        }
        catch (Exception ex)
        {
            ShowStartupError(ex);
            Environment.Exit(1);
        }

        // Only the instance owner may open the mouse.
        ViewModel = new MainViewModel(new DeviceService(
            AppPaths.ConfigDirectory,
            demo: Environment.GetEnvironmentVariable("RAPOO_DEMO") == "1"));

        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new Window
        {
            Title = "Rapoo Control",
        };
        // Before any page binds: device events must reach the view models on the UI thread only.
        ViewModel.AttachDispatcher(action =>
            MainWindow.DispatcherQueue.TryEnqueue(() => action()));
        var page = new MainPage();
        MainWindow.Content = page;
        MainWindow.Activated += OnFirstWindowActivation;
        MainWindow.Closed += (_, _) =>
        {
            _closing = true;
            SingleInstance.Current.BeginShutdown();
        };
#if WINDOWS
        MainWindow.ExtendsContentIntoTitleBar = true;
        MainWindow.SetTitleBar(page.TitleBarDragRegion);
#endif
        SingleInstance.Current.SetShowHandler(
            () => !_closing &&
                  MainWindow is { } window &&
                  window.DispatcherQueue.TryEnqueue(ShowWindow));
        DesktopIntegration.Current.Initialize(MainWindow, ViewModel);
        MainWindow.AppWindow.Closing += (_, _) =>
        {
            if (!DesktopPreferences.Current.CloseToTray ||
                !DesktopIntegration.Current.IsTrayReady)
            {
                _closing = true;
                SingleInstance.Current.BeginShutdown();
            }
        };
        if (_startHidden && DesktopIntegration.Current.IsTrayReady)
        {
            DesktopIntegration.Current.HideWindow();
        }
        else
        {
            MainWindow.Activate();
        }
    }

    private void OnFirstWindowActivation(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated || MainWindow is null)
        {
            return;
        }

        MainWindow.Activated -= OnFirstWindowActivation;
        var window = MainWindow.AppWindow;
        const int width = 1180;
        const int height = 800;
        window.Resize(new SizeInt32(width, height));
        ApplyMinimumSize();
        // Moving to a monitor with another scale resizes the window, so this keeps the limit in step.
        MainWindow.SizeChanged += (_, _) => ApplyMinimumSize();
#if WINDOWS
        var display = DisplayArea.GetFromWindowId(window.Id, DisplayAreaFallback.Nearest);
        if (display is not null)
        {
            var area = display.WorkArea;
            window.Move(new PointInt32(
                area.X + Math.Max(0, (area.Width - width) / 2),
                area.Y + Math.Max(0, (area.Height - height) / 2)));
        }
#endif
    }

    /// <summary>The smallest window, in DIPs, at which the pane and every page still lay out without wrapping.</summary>
    private const double MinimumWidth = 760;
    private const double MinimumHeight = 560;

    /// <summary>
    /// The presenter takes raw pixels, so the limit follows the monitor's scale. On Windows the scale comes
    /// from the window itself: the XamlRoot is not ready at first activation, and guessing 1.0 leaves the limit too small on a scaled monitor.
    /// </summary>
    private void ApplyMinimumSize()
    {
        if (MainWindow?.AppWindow.Presenter is OverlappedPresenter presenter)
        {
#if WINDOWS
            var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(MainWindow)) / 96.0;
#else
            var scale = MainWindow.Content?.XamlRoot?.RasterizationScale ?? 1;
#endif
            presenter.PreferredMinimumWidth = (int)Math.Ceiling(MinimumWidth * scale);
            presenter.PreferredMinimumHeight = (int)Math.Ceiling(MinimumHeight * scale);
        }
    }

    private static bool ShouldStartHidden()
    {
        if (Environment.GetEnvironmentVariable("RAPOO_START_HIDDEN") == "1")
        {
            return true;
        }

        return Environment.GetCommandLineArgs().Any(argument =>
            string.Equals(argument, "--hidden", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(argument, "--tray", StringComparison.OrdinalIgnoreCase));
    }

    internal void ShowWindow()
    {
        DesktopIntegration.Current.ShowWindow();
    }

    private void Shutdown()
    {
        SingleInstance.Current.BeginShutdown();
        var stopped = ViewModel.Device.Stop();
        DesktopIntegration.Current.Shutdown();
        if (stopped)
        {
            SingleInstance.Current.Dispose(); // a device thread stuck in a HID call keeps the lock until exit
        }
    }

    private static void ShowStartupError(Exception exception)
    {
        AppLog.Error("startup failed", exception);
        var loc = LocalizationService.Instance;
        var localized = exception is LocalizedException
            ? loc.ErrorText(exception)
            : loc.Get(StringKey.StartupFailed);
#if WINDOWS
        _ = MessageBoxW(IntPtr.Zero, localized, "Rapoo Control", 0x00000010);
#else
        Console.Error.WriteLine(localized);
#endif
    }

#if WINDOWS
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);
#endif
}
