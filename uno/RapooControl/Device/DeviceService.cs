using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using RapooControl.Services;

namespace RapooControl.Device;

public enum PollingMode
{
    /// <summary>Battery query every minute.</summary>
    Normal,

    /// <summary>Battery query every five minutes.</summary>
    LowFrequency,

    /// <summary>0-TX: only the notification collection is open; nothing is ever sent.</summary>
    Passive,
}

/// <summary>Where the device connection stands. Exactly one case holds.</summary>
public abstract record Connection
{
    /// <summary>No mouse is open. <paramref name="Error"/> is null when none is attached.</summary>
    public sealed record Searching(DeviceError? Error) : Connection;

    /// <summary>The official updater owns the mouse; no handle is open.</summary>
    public sealed record Updating : Connection;

    /// <summary>A catalog mouse is attached whose protocol is not supported; it is never written to.</summary>
    public sealed record Unsupported(Model Model) : Connection;

    /// <summary>A mouse is open. <paramref name="Battery"/> is null until the first reading.</summary>
    public sealed record Connected(Model Model, long Generation, Battery? Battery, bool Asleep, int ActiveDpi, int PollingRateHz, Firmware? Firmware) : Connection;
}

public sealed record DeviceState(Connection Connection, PollingMode Mode, bool Demo);

/// <summary>
/// Owns the mouse. Every HID exchange, timer, and notification runs on one thread, so a write and its
/// read-back can never interleave with a poll, a reconnect, or a demo switch. A write names the
/// <see cref="Snapshot.Generation"/> it was prepared against and is refused if the mouse changed since.
/// </summary>
public sealed class DeviceService : IDisposable
{
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SleepGrace = TimeSpan.FromSeconds(10);

    private readonly BlockingCollection<Action> _jobs = [];
    private readonly IHidProvider _hardware;

    /// <summary>RAPOO_DEMO_PID (hex) makes demo mode impersonate another catalog mouse.</summary>
    private readonly VirtualMouse _virtual = new(
        ushort.TryParse(Environment.GetEnvironmentVariable("RAPOO_DEMO_PID")?.Replace("0x", "", StringComparison.OrdinalIgnoreCase),
            System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var pid) &&
        Model.Find(pid) is not null ? pid : (ushort)0x1211);
    private readonly PresetStore _presets;
    private readonly string _settingsPath;
    private readonly Thread _thread;

    private MouseClient? _client;

    /// <summary>Endpoint keys whose settings did not decode; not reopened until they are unplugged.</summary>
    private readonly HashSet<string> _rejected = [];

    /// <summary>Failed first reads of unverified mice that never answered sensibly, by endpoint key.</summary>
    private readonly Dictionary<string, int> _silent = [];

    private const int SilentLimit = 3;

    /// <summary>Win32 ERROR_CANCELLED: the user declined the elevation prompt.</summary>
    private const int ErrorCancelled = 1223;

    private long _generation;
    private Process? _updater;
    private TimeSpan _nextProbe, _nextPoll, _lastBatteryOk, _lastWake;

    /// <summary>0-TX was on when demo mode started, so leaving the demo must not start sending to the real mouse.</summary>
    private bool _passiveAfterDemo;

    private volatile Snapshot? _snapshot;
    private volatile DeviceState _state;

    public DeviceService(string dataDirectory, IHidProvider? hardware = null, bool demo = false)
    {
        _hardware = hardware ?? new LazyNativeProvider();
        _presets = new PresetStore(dataDirectory);
        _settingsPath = Path.Combine(dataDirectory, "bridge-prefs.json");
        _state = new DeviceState(new Connection.Searching(null), LoadMode(), demo);
        _thread = new Thread(Run) { IsBackground = true, Name = "rapoo-device" };
        _thread.Start();
    }

    /// <summary>Raised on the device thread.</summary>
    public event Action<DeviceState>? StateChanged;

    public DeviceState State => _state;

    /// <summary>The last full read of the current mouse, or null.</summary>
    public Snapshot? Cached => _snapshot;

    /// <summary>Monotonic, so a clock correction (a skewed RTC at sign-in) never stalls or bursts the timers.</summary>
    private static TimeSpan Now => Stopwatch.GetElapsedTime(0);

    // ---- public operations: each runs on the device thread ----

    public Task<Snapshot> ReadAsync() => Run(Read);

    /// <summary>Writes <paramref name="changes"/> to the mouse that <paramref name="generation"/> names.</summary>
    public Task<Snapshot> ApplyAsync(long generation, Changes changes) => Run(() => Write(generation, changes));

    public Task<Snapshot> FactoryResetAsync(long generation) => Run(() =>
    {
        try
        {
            Writable(generation).FactoryReset();
        }
        catch (UnsupportedMouseException ex)
        {
            Reject(ex);
            throw;
        }
        return Read();
    });

    public Task<IReadOnlyList<Preset>> ListPresetsAsync() => Run(_presets.List);

    public Task<Preset> SavePresetAsync(string name, string? description) => Run(() =>
    {
        var preset = Preset.From(Read(), name, description, DateTimeOffset.UtcNow);
        _presets.Save(preset);
        return preset;
    });

    public Task DeletePresetAsync(string id) => Run(() => { _presets.Delete(id); return true; });

    /// <summary>Old presets may list only the active DPI stages; the other slots keep the mouse's values.</summary>
    public Task<Snapshot> ApplyPresetAsync(long generation, string id) => Run(() =>
    {
        var preset = _presets.Get(id);
        var current = Read(); // presets fill gaps from the mouse, so never from a cache
        var rate = current.Model.PollingRates.LastOrDefault(hz => hz <= preset.PollingHz);
        return Write(generation, new Changes(rate > 0 ? rate : null, preset.ToDpi(current.Dpi), preset.ToSensor(current), preset.ToButtons(current)));
    });

    /// <summary>Succeeds even when no mouse answers afterwards; <see cref="State"/> says what is attached.</summary>
    public Task SetDemoAsync(bool demo) => Run(() =>
    {
        EnsureNotUpdating();
        if (demo == _state.Demo)
        {
            return true;
        }
        var mode = _state.Mode;
        if (demo)
        {
            _passiveAfterDemo = mode == PollingMode.Passive;
            mode = _passiveAfterDemo ? PollingMode.Normal : mode;
        }
        else if (_passiveAfterDemo)
        {
            _passiveAfterDemo = false;
            mode = PollingMode.Passive;
        }
        Publish(_state with { Demo = demo, Mode = mode });
        Reconnect();
        return true;
    });

    public Task SetModeAsync(PollingMode mode) => Run(() =>
    {
        EnsureNotUpdating();
        var reopen = (mode == PollingMode.Passive) != (_state.Mode == PollingMode.Passive);
        _passiveAfterDemo = false;
        Publish(_state with { Mode = mode });
        if (reopen)
        {
            Reconnect();
        }
        _nextPoll = Now;
        SaveMode(mode); // last: a full disk is reported, but the open handles already match the mode
        return true;
    });

    /// <summary>
    /// Releases the mouse to the official tool until it and its FirmwareExe child exit.
    /// Throws <see cref="OperationCanceledException"/> when the user declines the elevation prompt.
    /// </summary>
    public Task LaunchUpdaterAsync(string path) => Run(() =>
    {
        EnsureNotUpdating();
        if (!Path.IsPathFullyQualified(path) ||
            Path.GetFileName(path).ToLowerInvariant() is not ("rapoogamedev.exe" or "firmwareexe.exe"))
        {
            throw new DeviceException(DeviceError.Invalid, "RapooGameDev.exe / FirmwareExe.exe");
        }
        Close(new Connection.Updating());
        _nextProbe = Now; // if the start fails, the next tick takes the mouse back
        try
        {
            _updater = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) })
                ?? throw new DeviceException(DeviceError.Io, "the updater did not start");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            throw new OperationCanceledException("The elevation prompt was declined.", ex);
        }
        return true;
    });

    public void Dispose() => Stop();

    /// <summary>False if the device thread is still stuck in a HID call after five seconds.</summary>
    public bool Stop()
    {
        _jobs.CompleteAdding();
        return _thread.Join(TimeSpan.FromSeconds(5));
    }

    // ---- device thread ----

    private Task<T> Run<T>(Func<T> operation)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = Post(() =>
        {
            try
            {
                completion.SetResult(operation());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        return accepted ? completion.Task : Task.FromCanceled<T>(new CancellationToken(canceled: true));
    }

    private void Run()
    {
        while (!_jobs.IsCompleted)
        {
            try
            {
                if (_jobs.TryTake(out var job, TimeSpan.FromSeconds(1)))
                {
                    job();
                }
                Tick(Now);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Any failure (a short reply, an OS error while enumerating) drops the connection; the probe retries.
                AppLog.Failure("device thread", ex);
                Close(new Connection.Searching((ex as DeviceException)?.Error ?? DeviceError.Io));
            }
        }
        Close(new Connection.Searching(null));
    }

    /// <summary>Queues work for the device thread; false once the service is shutting down.</summary>
    private bool Post(Action action)
    {
        try
        {
            _jobs.Add(action);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false; // CompleteAdding was called
        }
    }

    private void Tick(TimeSpan now)
    {
        if (_updater is not null)
        {
            var children = Process.GetProcessesByName("FirmwareExe");
            Array.ForEach(children, child => child.Dispose());
            if (!_updater.HasExited || children.Length > 0)
            {
                return;
            }
            _updater.Dispose();
            _updater = null;
            _nextProbe = now;
        }
        if (now >= _nextProbe)
        {
            _nextProbe = now + ProbeInterval;
            if (_client is null || !_client.IsPresentIn(Provider.Enumerate()))
            {
                Reconnect();
                return;
            }
        }
        if (_client is not null && _state.Mode != PollingMode.Passive && now >= _nextPoll)
        {
            PollBattery(now);
        }
    }

    private IHidProvider Provider => _state.Demo ? _virtual : _hardware;

    private void Reconnect()
    {
        // Publish only the outcome, so a recognised-but-unsupported mouse does not flicker on every probe.
        _client?.Dispose();
        _client = null;
        _snapshot = null;
        if (!_state.Demo)
        {
            // Only the real bus says whether a rejected mouse was unplugged; the simulator says nothing about it.
            var present = _hardware.Enumerate().Select(info => info.Key).ToHashSet();
            _rejected.RemoveWhere(key => !present.Contains(key));
            foreach (var key in _silent.Keys.Where(key => !present.Contains(key)).ToArray())
            {
                _silent.Remove(key);
            }
        }
        var generation = _generation + 1;
        try
        {
            _client = MouseClient.Open(Provider, _rejected, _state.Mode == PollingMode.Passive, fast: _state.Demo,
                n => Post(() => OnNotification(generation, n)),
                ex => Post(() => OnReadFailed(generation, ex)));
        }
        catch (UnsupportedMouseException ex)
        {
            Close(new Connection.Unsupported(ex.Model));
            return;
        }
        catch (DeviceException ex) when (ex.Error == DeviceError.NotFound)
        {
            Close(new Connection.Searching(null));
            return;
        }
        catch (DeviceException ex)
        {
            AppLog.Warn("open mouse", ex);
            Close(new Connection.Searching(ex.Error));
            return;
        }
        _generation = generation;
        var model = _client.Model;
        Publish(_state with { Connection = new Connection.Connected(model, generation, null, false, 0, 0, null) });
        if (_state.Mode != PollingMode.Passive)
        {
            try
            {
                Read();
            }
            catch (DeviceException ex) when (ex.Error is DeviceError.Asleep or DeviceError.Unsupported)
            {
                // Asleep: read again on wake. Unsupported: Read already closed and remembered the endpoint.
            }
        }
    }

    /// <summary>A mouse whose settings did not decode is closed for good (until replugged); nothing is written to it.</summary>
    private void Reject(UnsupportedMouseException ex)
    {
        if (_client is not null)
        {
            _rejected.Add(_client.Endpoint.Command.Key);
        }
        Close(new Connection.Unsupported(ex.Model));
    }

    private void Close(Connection next)
    {
        _client?.Dispose();
        _client = null;
        _snapshot = null;
        Publish(_state with { Connection = next });
    }

    /// <summary>The notification handle died, usually because the mouse was unplugged.</summary>
    private void OnReadFailed(long generation, Exception ex)
    {
        if (generation == _generation)
        {
            AppLog.Failure("notification reader", ex);
            Reconnect();
        }
    }

    private void OnNotification(long generation, Notification notification)
    {
        if (generation != _generation || _client is null)
        {
            return;
        }
        var now = Now;
        switch (notification)
        {
            case Notification.BatteryChanged { Battery: { } battery }:
                Online(battery, now);
                break;
            case Notification.BatteryChanged:
                Asleep(transient: false, now);
                break;
            case Notification.Wake when _state.Mode != PollingMode.Passive && now - _lastWake > TimeSpan.FromSeconds(1.2):
                _lastWake = now;
                PollBattery(now);
                break;
        }
    }

    private void PollBattery(TimeSpan now)
    {
        _nextPoll = now + (_state.Mode == PollingMode.LowFrequency ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(1));
        if (Client.ReadBattery() is { } battery)
        {
            Online(battery, now);
        }
        else
        {
            Asleep(transient: true, now);
        }
    }

    private void Online(Battery battery, TimeSpan now)
    {
        _lastBatteryOk = now;
        Update(c => c with { Battery = battery, Asleep = false });
        if (_snapshot is null && _client is not null && _state.Mode != PollingMode.Passive)
        {
            // Connected while asleep: the first wake brings the settings (and, for unverified mice, the plausibility check).
            try
            {
                Read();
            }
            catch (DeviceException ex) when (ex.Error is DeviceError.Asleep or DeviceError.Unsupported)
            {
            }
        }
    }

    /// <summary>A busy dongle can answer "pending" right after a good reading; do not flash "asleep" for that.</summary>
    private void Asleep(bool transient, TimeSpan now)
    {
        if (transient && now - _lastBatteryOk < SleepGrace)
        {
            _nextPoll = now + TimeSpan.FromSeconds(2);
            return;
        }
        Update(c => c with { Asleep = true, Battery = c.Battery is { } b ? b with { Charging = false } : null });
    }

    private MouseClient Client => _client ?? throw (_state.Connection is Connection.Unsupported unsupported
        ? new UnsupportedMouseException(unsupported.Model)
        : new DeviceException(_updater is null ? DeviceError.NotFound : DeviceError.Updating));

    /// <summary>A full fresh read; 0-TX returns the last read instead of sending anything.</summary>
    private Snapshot Read()
    {
        var client = Client;
        if (_state.Mode == PollingMode.Passive)
        {
            return _snapshot ?? throw new DeviceException(DeviceError.Locked);
        }
        try
        {
            return Remember(client.ReadSnapshot(_generation));
        }
        catch (UnsupportedMouseException ex)
        {
            Reject(ex);
            throw;
        }
        catch (DeviceException ex) when (ex.Error == DeviceError.Asleep)
        {
            Asleep(transient: false, Now);
            throw;
        }
        catch (DeviceException ex) when (ex.Error == DeviceError.Io && !client.IsVetted)
        {
            // An unverified mouse that keeps answering nonsense to the first read is not speaking our dialect.
            var key = client.Endpoint.Command.Key;
            _silent[key] = _silent.GetValueOrDefault(key) + 1;
            if (_silent[key] >= SilentLimit)
            {
                var unsupported = new UnsupportedMouseException(client.Model);
                Reject(unsupported);
                throw unsupported;
            }
            throw;
        }
    }

    private MouseClient Writable(long generation)
    {
        var client = Client;
        if (_state.Mode == PollingMode.Passive)
        {
            throw new DeviceException(DeviceError.Locked);
        }
        return generation == _generation ? client : throw new DeviceException(DeviceError.DeviceChanged);
    }

    /// <summary>Writes, then re-reads only what changed and proves the device took it.</summary>
    private Snapshot Write(long generation, Changes changes)
    {
        var client = Writable(generation);
        var before = _snapshot;
        _snapshot = null; // until the read-back succeeds nothing cached describes the mouse
        try
        {
            client.Apply(changes);
        }
        catch (UnsupportedMouseException ex)
        {
            Reject(ex);
            throw;
        }
        Snapshot after;
        try
        {
            after = before is not null && before.Generation == _generation
                ? client.Reread(before, changes)
                : client.ReadSnapshot(_generation);
        }
        catch (DeviceException ex)
        {
            throw new DeviceException(DeviceError.VerifyFailed, ex.Error.ToString(), ex);
        }
        return changes.IsAppliedTo(after) ? Remember(after) : throw new DeviceException(DeviceError.VerifyFailed);
    }

    private Snapshot Remember(Snapshot snapshot)
    {
        if (_client is not null)
        {
            _silent.Remove(_client.Endpoint.Command.Key);
        }
        _snapshot = snapshot;
        _lastBatteryOk = Now;
        var dpi = snapshot.Dpi.Stages[snapshot.Dpi.CurrentStage - 1].X;
        Update(c => c with { Battery = snapshot.Battery, Asleep = false, ActiveDpi = dpi, PollingRateHz = snapshot.PollingRateHz, Firmware = snapshot.Firmware });
        return snapshot;
    }

    private void Update(Func<Connection.Connected, Connection.Connected> change)
    {
        if (_state.Connection is Connection.Connected connected)
        {
            Publish(_state with { Connection = change(connected) });
        }
    }

    private void Publish(DeviceState state)
    {
        if (state != _state)
        {
            _state = state;
            StateChanged?.Invoke(state);
        }
    }

    private void EnsureNotUpdating()
    {
        if (_updater is not null)
        {
            throw new DeviceException(DeviceError.Updating);
        }
    }

    // Only "low_freq" is remembered: a restart must never silently leave the mouse in 0-TX.
    private PollingMode LoadMode()
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(_settingsPath));
            return json.RootElement.GetProperty("mode").GetString() == "low_freq" ? PollingMode.LowFrequency : PollingMode.Normal;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return PollingMode.Normal;
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException)
        {
            AppLog.Warn($"read {_settingsPath}; using normal polling", ex);
            return PollingMode.Normal;
        }
    }

    private void SaveMode(PollingMode mode) => AtomicFile.WriteAllText(
        _settingsPath, mode == PollingMode.LowFrequency ? """{ "mode": "low_freq" }""" : """{ "mode": "normal" }""");

    /// <summary>Defers the platform check so an unsupported OS shows "not found" instead of failing to start.</summary>
    private sealed class LazyNativeProvider : IHidProvider
    {
        private readonly Lazy<IHidProvider> _native = new(Endpoint.NativeProvider);

        public IReadOnlyList<HidInfo> Enumerate() => _native.Value.Enumerate();

        public IHidDevice Open(HidInfo info, bool write) => _native.Value.Open(info, write);
    }
}
