using RapooControl.Device;
using RapooControl.Services;

namespace RapooControl.ViewModels;

/// <summary>Shell status shared by the header, the pages, and the tray.</summary>
public sealed class MainViewModel : ObservableObject
{
    private static readonly string[] StatusProperties =
    [
        nameof(DeviceName), nameof(FirmwareText), nameof(BatteryPercent), nameof(IsCharging), nameof(IsDeviceConnected),
        nameof(HasBattery), nameof(IsSleeping), nameof(Mode), nameof(BatteryText), nameof(TrayTooltip),
        nameof(ConnectionMessage), nameof(HasConnectionMessage), nameof(SettingsNotice), nameof(DpiNotice),
        nameof(HasDpiNotice), nameof(IsDemoMode), nameof(IsPassive), nameof(CanConfigureDevice), nameof(DeviceGeneration),
        nameof(LinkText), nameof(SupportText), nameof(IsExperimental), nameof(ExperimentalMessage), nameof(HasMouse),
    ];

    private readonly LocalizationService _loc = LocalizationService.Instance;
    private Action<Action> _post = action => action();
    private DeviceState _state;
    private string? _error;

    public MainViewModel(DeviceService device)
    {
        Device = device;
        _state = device.State;
        Dpi = new DpiPageViewModel(this);
        device.StateChanged += state => _post(() => Apply(state));
    }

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
        ? model.Name + (IsDemoMode ? _loc.T(" (デモ)") : "")
        : _loc.T("マウス未接続");

    public string LinkText => AttachedModel is { } model ? _loc.T(model.Link == Link.Wired ? "有線" : "無線") : "—";

    public string SupportText => AttachedModel?.Support switch
    {
        Support.Verified => _loc.T("動作確認済み"),
        Support.Compatible => _loc.T("同一プロトコル"),
        Support.Experimental => _loc.T("実験的サポート"),
        Support.Unsupported => _loc.T("未対応"),
        null => "—",
        _ => throw new InvalidOperationException(),
    };

    public bool IsExperimental => AttachedModel?.Support == Support.Experimental;

    public string ExperimentalMessage => _loc.T(AttachedModel?.Spec.Family == Family.Nordic54
        ? "このマウスは公式ソフトの解析だけで対応しています。書き込みのたびに読み戻して確認します。編集できるのはオンボードプロファイル 1 です。"
        : "このマウスは公式ソフトの解析だけで対応しています。書き込みのたびに読み戻して確認します。");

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

    public string BatteryText => Connected?.Battery is not { } battery
        ? _loc.T("未取得")
        : battery.Charging ? $"{battery.Percent}% · {_loc.T("充電中")}" : $"{battery.Percent}%";

    public string TrayTooltip => $"{DeviceName} — {BatteryText}";

    public string ConnectionMessage => _state.Connection switch
    {
        Connection.Searching { Error: DeviceError.Permission } => _loc.T(DeviceException.Describe(DeviceError.Permission)),
        Connection.Searching { Error: { } error } => _loc.Format("デバイスエラー: {0}", _loc.Error(DeviceException.Describe(error))),
        Connection.Searching => _loc.T(DeviceException.Describe(DeviceError.NotFound)),
        Connection.Updating => _loc.T(DeviceException.Describe(DeviceError.Updating)),
        Connection.Unsupported => _loc.T(DeviceException.Describe(DeviceError.Unsupported)),
        Connection.Connected { Asleep: true } => _loc.T(DeviceException.Describe(DeviceError.Asleep)),
        Connection.Connected { Battery: null } when !IsPassive => _loc.T("マウスからの応答を待っています。マウスを動かしてください。"),
        _ => string.Empty,
    };

    public bool HasConnectionMessage => ConnectionMessage.Length > 0;

    public string SettingsNotice => IsPassive ? _loc.T(DeviceException.Describe(DeviceError.Locked)) : ConnectionMessage;

    public string DpiNotice => SettingsNotice;

    public bool HasDpiNotice => DpiNotice.Length > 0;

    public bool HasError => _error is not null;

    public string ErrorMessage => _error is null ? string.Empty : _loc.Error(_error);

    /// <summary>Tray "refresh": a fresh read, errors surface in the header.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            await Device.ReadAsync();
            ClearError();
        }
        catch (DeviceException ex)
        {
            SetError(ex.Message);
        }
    }

    public void RefreshLocalization()
    {
        Array.ForEach(StatusProperties, OnPropertyChanged);
        OnPropertyChanged(nameof(ErrorMessage));
        Dpi.RefreshLocalization();
    }

    public void SetError(string message)
    {
        _error = message;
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
        Array.ForEach(StatusProperties, OnPropertyChanged);
        Dpi.ShellChanged(deviceChanged: generation != DeviceGeneration);
    }
}
