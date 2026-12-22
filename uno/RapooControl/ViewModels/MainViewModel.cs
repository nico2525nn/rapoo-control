using RapooControl.Device;
using RapooControl.Localization;
using RapooControl.Services;

namespace RapooControl.ViewModels;

/// <summary>Shell status shared by the header, the pages, and the tray.</summary>
public sealed class MainViewModel : ObservableObject
{
    private static readonly string[] StatusProperties =
    [
        nameof(DeviceName), nameof(FirmwareText), nameof(DongleFirmwareText), nameof(BatteryPercent), nameof(IsCharging), nameof(IsDeviceConnected),
        nameof(HasBattery), nameof(IsSleeping), nameof(Mode), nameof(BatteryText), nameof(TrayTooltip),
        nameof(ConnectionMessage), nameof(HasConnectionMessage), nameof(SettingsNotice),
        nameof(HasSettingsNotice), nameof(IsDemoMode), nameof(IsPassive), nameof(CanConfigureDevice), nameof(CanFactoryReset), nameof(DeviceGeneration),
        nameof(LinkText), nameof(SupportText), nameof(IsExperimental), nameof(ExperimentalMessage), nameof(HasMouse),
    ];

    private readonly LocalizationService _loc = LocalizationService.Instance;
    private Action<Action> _post = action => action();
    private DeviceState _state;
    private LocalizedText? _error;

    public MainViewModel(DeviceService device)
    {
        Device = device;
        _state = device.State;
        Dpi = new DpiPageViewModel(this);
        device.StateChanged += state => _post(() => Apply(state));
        _loc.LanguageChanged += (_, _) => RefreshLocalization();
    }

    /// <summary>Raised once after all status properties changed (state or language), for listeners that redraw as a whole.</summary>
    public event EventHandler? StatusChanged;

    public DeviceService Device { get; }

    public DpiPageViewModel Dpi { get; }

    /// <summary>Routes device-thread events onto the window dispatcher.</summary>
    public void AttachDispatcher(Action<Action> post)
    {
        _post = post;
        post(() => Apply(Device.State));
    }

    private Connection.Connected? Connected => _state.Connection as Connection.Connected;

    /// <summary>The attached catalog mouse, open or merely recognised.</summary>
    private Model? AttachedModel => _state.Connection switch
    {
        Connection.Connected connected => connected.Model,
        Connection.Unsupported unsupported => unsupported.Model,
        _ => null,
    };

    public bool HasMouse => AttachedModel is not null;

    /// <summary>The cached read of the open mouse, if it is current: pages show it without another round trip.</summary>
    public Snapshot? FreshSnapshot => Device.Cached is { } cached && cached.Generation == DeviceGeneration && CanConfigureDevice ? cached : null;

    public string DeviceName => AttachedModel is { } model
        ? IsDemoMode ? _loc.Format(StringKey.DeviceNameDemo, model.Name) : model.Name
        : _loc.Get(StringKey.NoMouseConnected);

    public string LinkText => AttachedModel is { } model ? _loc.Get(model.Link == Link.Wired ? StringKey.Wired : StringKey.Wireless) : "—";

    public string SupportText => AttachedModel?.Support switch
    {
        Support.Verified => _loc.Get(StringKey.SupportVerified),
        Support.Compatible => _loc.Get(StringKey.SupportCompatible),
        Support.Experimental => _loc.Get(StringKey.SupportExperimental),
        Support.Unsupported => _loc.Get(StringKey.SupportUnsupported),
        null => "—",
        _ => throw new InvalidOperationException(),
    };

    public bool IsExperimental => AttachedModel?.Support == Support.Experimental;

    public string ExperimentalMessage => _loc.Get(AttachedModel?.Spec.Family == Family.Nordic54
        ? StringKey.ExperimentalMessageProfile1
        : StringKey.ExperimentalMessage);

    public string FirmwareText => Connected?.Firmware?.Mouse ?? "—";

    public string DongleFirmwareText => Connected?.Firmware?.Dongle ?? "—";

    public int BatteryPercent => Connected?.Battery?.Percent ?? -1;

    public bool IsCharging => Connected?.Battery?.Charging == true;

    public bool IsDeviceConnected => Connected is not null;

    public bool HasBattery => BatteryPercent >= 0;

    public bool IsSleeping => Connected?.Asleep == true;

    public PollingMode Mode => _state.Mode;

    public bool IsPassive => _state.Mode == PollingMode.Passive;

    public bool IsDemoMode => _state.Demo;

    /// <summary>Changes whenever a different mouse (or the same one again) is opened.</summary>
    public long DeviceGeneration => Connected?.Generation ?? 0;

    public bool CanConfigureDevice => Connected is { Asleep: false, Battery: not null } && !IsPassive;

    /// <summary>The reset command was only ever tried on a verified mouse, and it cannot be read back or undone.</summary>
    public bool CanFactoryReset => CanConfigureDevice && AttachedModel?.Support == Support.Verified;

    public string BatteryText => Connected?.Battery is not { } battery
        ? _loc.Get(StringKey.BatteryUnavailable)
        : _loc.Format(battery.Charging ? StringKey.BatteryCharging : StringKey.BatteryPercent, battery.Percent);

    public string TrayTooltip => $"{DeviceName} — {BatteryText}";

    public string ConnectionMessage => _state.Connection switch
    {
        Connection.Searching { Error: DeviceError.Permission } => _loc.DeviceErrorText(DeviceError.Permission),
        Connection.Searching { Error: { } error } => _loc.Format(StringKey.DeviceErrorMessage, _loc.DeviceErrorText(error)),
        Connection.Searching => _loc.DeviceErrorText(DeviceError.NotFound),
        Connection.Updating => _loc.DeviceErrorText(DeviceError.Updating),
        Connection.Unsupported => _loc.DeviceErrorText(DeviceError.Unsupported),
        Connection.Connected { Asleep: true } => _loc.DeviceErrorText(DeviceError.Asleep),
        Connection.Connected { Battery: null } when !IsPassive => _loc.Get(StringKey.WaitingForMouse),
        _ => string.Empty,
    };

    public bool HasConnectionMessage => ConnectionMessage.Length > 0;

    public string SettingsNotice => IsPassive ? _loc.DeviceErrorText(DeviceError.Locked) : ConnectionMessage;

    public bool HasSettingsNotice => SettingsNotice.Length > 0;

    public bool HasError => _error is not null;

    public string ErrorMessage => _error is { } error ? _loc.Render(error) : string.Empty;

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(ErrorMessage));
        Dpi.RefreshLocalization();
        NotifyStatus();
    }

    public void SetError(Exception exception)
    {
        AppLog.Failure("shown to the user", exception);
        _error = _loc.ToLocalizedText(exception);
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ErrorMessage));
    }

    public void ClearError()
    {
        if (_error is not null)
        {
            _error = null;
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(ErrorMessage));
        }
    }

    private void Apply(DeviceState state)
    {
        var generation = DeviceGeneration;
        _state = state;
        if (state.Connection is Connection.Connected)
        {
            ClearError();
        }
        Dpi.ShellChanged(deviceChanged: generation != DeviceGeneration);
        NotifyStatus();
    }

    private void NotifyStatus()
    {
        Array.ForEach(StatusProperties, OnPropertyChanged);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }
}
