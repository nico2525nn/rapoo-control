using System.Diagnostics;
using RapooControl.Services;

namespace RapooControl.Device;

/// <summary>An unsolicited report from the notification collection.</summary>
public abstract record Notification
{
    /// <summary>0xBB battery report; a null battery means the wireless mouse went to sleep.</summary>
    public sealed record BatteryChanged(Battery? Battery) : Notification;

    /// <summary>Wake, DPI, cable, or onboard profile change: the settings may have moved.</summary>
    public sealed record Wake : Notification;

    /// <summary>Nordic54 uses report 0x06 for commands and 0x07 for status; the others 0xBB / 0xBD (and 0x06 for wake).</summary>
    public static Notification? Parse(ReadOnlySpan<byte> raw, Family family) => family == Family.Nordic54 ? ParseNordic54(raw) : raw switch
    {
        [0xBB, _, _, var online, _, var charging, var percent, ..] =>
            new BatteryChanged(online != 0 ? new Battery(Math.Min((int)percent, 100), charging > 1) : null),
        [0xBD, 0x01, _, ..] or [0x06, ..] => new Wake(),
        _ => null,
    };

    private static BatteryChanged? ParseNordic54(ReadOnlySpan<byte> raw) => raw switch
    {
        [0x07, _, _, _, _, _, _, var state, var percent, ..] => new BatteryChanged(new Battery(Math.Min((int)percent, 100), state > 1)),
        _ => null,
    };
}

/// <summary>
/// One opened mouse. Not thread-safe: the owning <see cref="DeviceService"/> calls it from one thread.
/// Notifications are read on a private thread and handed to <c>onNotification</c>.
/// </summary>
public sealed class MouseClient : IDisposable
{
    private const int Retries = 2;
    private const int BusyPolls = 6;

    /// <summary>Largest memory read the official tool uses; 28 would fit a frame but is unverified.</summary>
    private const int MaxRead = 24;

    private readonly IHidDevice? _command;
    private readonly IHidDevice? _report;
    private readonly Thread? _reader;
    private readonly bool _fast;
    private Firmware? _firmware;
    private long _lastExchange;
    private readonly CancellationTokenSource _closing = new();
    private bool _vetted;

    private MouseClient(Endpoint endpoint, IHidDevice? command, IHidDevice? report, bool fast, Action<Notification> onNotification, Action<Exception> onReadFailed)
    {
        Endpoint = endpoint;
        Opcodes = endpoint.Model.Opcodes;
        _command = command;
        _report = report;
        _fast = fast;
        if (report is not null)
        {
            _reader = new Thread(() => ReadNotifications(report, onNotification, onReadFailed)) { IsBackground = true, Name = "rapoo-reports" };
            _reader.Start();
        }
    }

    public Endpoint Endpoint { get; }

    public Model Model => Endpoint.Model;

    /// <summary>Switches to the other generation when the battery query is unsupported.</summary>
    public Opcodes Opcodes { get; private set; }

    /// <summary>Opens the best endpoint. Passive (0-TX) opens only the notification collection and can never send.</summary>
    /// <remarks>
    /// Unsupported models, and endpoints in <paramref name="rejected"/> (their settings did not decode), are never
    /// opened; they are reported only when no supported mouse could be opened and nothing else went wrong.
    /// </remarks>
    public static MouseClient Open(IHidProvider provider, IReadOnlySet<string> rejected, bool passive, bool fast, Action<Notification> onNotification, Action<Exception> onReadFailed)
    {
        var endpoints = Endpoint.Match(provider.Enumerate(), out var ambiguous);
        bool Refused(Endpoint e) => e.Model.Support == Support.Unsupported || rejected.Contains(e.Command.Key);
        var unsupported = endpoints.Where(Refused).Select(e => new UnsupportedMouseException(e.Model)).FirstOrDefault();
        DeviceException? failure = null;
        foreach (var endpoint in endpoints.Where(e => !Refused(e) && (!passive || e.Report is not null)))
        {
            IHidDevice? command = null;
            try
            {
                command = passive ? null : provider.Open(endpoint.Command, write: true);
                return new MouseClient(endpoint, command, OpenReport(provider, endpoint, required: passive), fast, onNotification, onReadFailed);
            }
            catch (DeviceException ex)
            {
                command?.Dispose();
                failure ??= ex;
            }
        }
        throw failure ?? (ambiguous ? new DeviceException(DeviceError.Ambiguous) : unsupported) ?? new DeviceException(DeviceError.NotFound);
    }

    /// <summary>Notifications are optional unless they are all 0-TX has.</summary>
    private static IHidDevice? OpenReport(IHidProvider provider, Endpoint endpoint, bool required)
    {
        try
        {
            return endpoint.Report is { } info ? provider.Open(info, write: false) : null;
        }
        catch (DeviceException ex) when (!required)
        {
            AppLog.Warn("open notifications; battery and wake events fall back to polling", ex);
            return null;
        }
    }

    public bool IsPresentIn(IReadOnlyList<HidInfo> infos)
    {
        var key = (_command is null ? Endpoint.Report : Endpoint.Command)?.Key;
        return infos.Any(info => info.Key == key);
    }

    private void ReadNotifications(IHidDevice report, Action<Notification> onNotification, Action<Exception> onReadFailed)
    {
        while (!_closing.IsCancellationRequested)
        {
            try
            {
                if (report.Read(TimeSpan.FromMilliseconds(500), _closing.Token) is { } packet && Notification.Parse(packet, Model.Spec.Family) is { } notification)
                {
                    onNotification(notification);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // An exception that escapes a background thread ends the process, so the owner decides instead.
                onReadFailed(ex);
                return;
            }
        }
    }

    // ---- reads ----

    /// <summary>Returns null when the wireless mouse is asleep. A busy dongle can answer "pending" once, so retry.</summary>
    public Battery? ReadBattery()
    {
        for (var attempt = 0; ; attempt++)
        {
            var response = Exchange(Protocol.Command(Model, Opcodes.Battery), write: false);
            // Only the Realtek line ships both command sets; the Nordic dialects are Gen-B only.
            if (response[0] == Protocol.StatusUnsupported && Model.Spec.Family == Family.Realtek)
            {
                var other = Exchange(Protocol.Command(Model, Opcodes.Alternate().Battery), write: false);
                if (other[0] != Protocol.StatusUnsupported)
                {
                    Opcodes = Opcodes.Alternate();
                    response = other;
                }
            }
            var battery = Protocol.ParseBattery(response);
            if (battery is not null || attempt == 2)
            {
                return battery;
            }
            Thread.Sleep(_fast ? 1 : 200);
        }
    }

    public Snapshot ReadSnapshot(long generation)
    {
        var battery = ReadBattery() ?? throw new DeviceException(DeviceError.Asleep);
        _firmware ??= new Firmware(Version(Model.Target, Opcodes.Mouse), Model.Link == Link.Wireless ? Version(0xFF, Opcodes.Dongle) : null);
        var image = ReadImage();
        var buttons = ReadButtonTable();
        if (Model.Support != Support.Verified && !(Protocol.IsPlausible(image, Model) && Protocol.IsPlausibleButtons(buttons, Model)))
        {
            // The decoded layout does not fit this mouse: never write blind.
            throw new UnsupportedMouseException(Model);
        }
        _vetted = true;
        var (rate, dpi, sensor) = Protocol.DecodeSettings(image, Model, Opcodes);
        return new Snapshot(generation, Model, Opcodes, battery, _firmware, rate, dpi, sensor, Protocol.DecodeButtons(buttons, Model));
    }

    /// <summary>Re-reads only what <paramref name="changes"/> touched; everything else comes from <paramref name="before"/>.</summary>
    public Snapshot Reread(Snapshot before, Changes changes)
    {
        var (rate, dpi, sensor) = changes.TouchesSettings
            ? Protocol.DecodeSettings(ReadImage(), Model, Opcodes)
            : (before.PollingRateHz, before.Dpi, before.Sensor);
        var buttons = changes.Buttons is null ? before.Buttons : Protocol.DecodeButtons(ReadButtonTable(), Model);
        return before with { PollingRateHz = rate, Dpi = dpi, Sensor = sensor, Buttons = buttons };
    }

    /// <summary>Best effort: the Gen-A dongle does not answer its version query at all.</summary>
    private string? Version(byte target, byte opcode)
    {
        try
        {
            // Nordic54 selects the version record with one byte; 0 is the main firmware.
            var response = Exchange(Protocol.Frame(Model, target, opcode, Model.Spec.Family == Family.Nordic54 ? [0x00] : []), write: false);
            return response[0] == Protocol.StatusOk ? Protocol.ParseFirmware(response) : null;
        }
        catch (DeviceException ex)
        {
            if (Model.Link == Link.Wired || target != 0xFF || Opcodes.Gen != 1)
            {
                AppLog.Warn($"read firmware version of {Model.Name} (target {target:X2})", ex);
            }
            return null;
        }
    }

    /// <summary>Reads a range in the largest chunks the firmware is known to answer.</summary>
    private byte[] ReadRange(int address, int length)
    {
        var data = new byte[length];
        for (var offset = 0; offset < length; offset += MaxRead)
        {
            var count = Math.Min(MaxRead, length - offset);
            var response = Exchange(Protocol.Command(Model, Opcodes.Read, Protocol.MemoryArgs((ushort)(address + offset), count)), write: false);
            if (response[0] != Protocol.StatusOk)
            {
                throw response[0] == Protocol.StatusPending
                    ? new DeviceException(DeviceError.Asleep)
                    : new DeviceException(DeviceError.Io, $"read {address + offset:X4} status {response[0]:X2}");
            }
            response.AsSpan(4, count).CopyTo(data.AsSpan(offset));
        }
        return data;
    }

    private byte[] ReadImage()
    {
        var image = new byte[Protocol.ImageLength];
        foreach (var (offset, length) in Protocol.ImageReads)
        {
            ReadRange(Protocol.ImageBase + offset, length).CopyTo(image, offset);
        }
        return image;
    }

    private byte[] ReadButtonTable() => ReadRange(Protocol.AddrButtons, Protocol.ButtonTableLength);

    // ---- writes ----

    /// <summary>
    /// Validates everything, then writes only the blocks that change. New Left Click targets go first so a
    /// failure never leaves the mouse without one, and unchanged slots (onboard macros) are not touched.
    /// Returns how many blocks were written.
    /// </summary>
    public int Apply(Changes changes)
    {
        EnsureVetted();
        changes.Validate(Model);
        var writes = new List<(int Address, byte[] Data, byte[] Current)>();
        if (changes.TouchesSettings)
        {
            var image = ReadImage();
            var next = Protocol.EncodeSettings(image, changes, Model, Opcodes);
            writes.AddRange(Protocol.Segments.Select(s => (Protocol.ImageBase + s.Offset, next[s.Offset..(s.Offset + s.Length)], image[s.Offset..(s.Offset + s.Length)])));
        }
        if (changes.Buttons is { } buttons)
        {
            var current = Protocol.DecodeButtons(ReadButtonTable(), Model).ToDictionary(m => m.Slot.Id, m => m.Action);
            writes.AddRange(buttons
                .OrderByDescending(m => m.Action.IsLeftClick)
                .Select(m => ((int)m.Slot.Address, Protocol.ToWire(m.Action, Model).ToArray(), Protocol.ToWire(current[m.Slot.Id], Model).ToArray())));
        }
        return Write(writes);
    }

    public void FactoryReset()
    {
        EnsureVetted();
        Exchange(Protocol.Command(Model, Opcodes.Reset, Opcodes.ResetMagic), write: true);
        Thread.Sleep(_fast ? 0 : 180); // let the MCU reload its flash defaults
    }

    /// <summary>
    /// Nothing is written to an unverified mouse until a full read of this session passed the plausibility check.
    /// Without one, the read happens now: asleep stays asleep, and only a layout mismatch means unsupported.
    /// </summary>
    private void EnsureVetted()
    {
        if (Model.Support != Support.Verified && !_vetted)
        {
            ReadSnapshot(0);
        }
    }

    /// <summary>Whether a full read of this session passed the plausibility check (always true in effect for verified mice).</summary>
    public bool IsVetted => _vetted || Model.Support == Support.Verified;

    /// <summary>A failure after an applied block is <see cref="DeviceError.Partial"/>.</summary>
    private int Write(IEnumerable<(int Address, byte[] Data, byte[] Current)> blocks)
    {
        var written = 0;
        foreach (var (address, data, _) in blocks.Where(b => !b.Data.AsSpan().SequenceEqual(b.Current)))
        {
            try
            {
                Exchange(Protocol.Command(Model, Opcodes.Write, Protocol.MemoryArgs((ushort)address, data.Length, data)), write: true);
                written++;
            }
            catch (DeviceException ex) when (written > 0)
            {
                throw new DeviceException(DeviceError.Partial, ex.Error.ToString(), ex);
            }
        }
        return written;
    }

    // ---- transport ----

    /// <summary>
    /// One paced SET_REPORT / GET_REPORT round trip. Reads are retried. A write is never resent once it
    /// left the host: a lost or unclear reply is <see cref="DeviceError.ResultUnknown"/>.
    /// </summary>
    private byte[] Exchange(byte[] frame, bool write)
    {
        var device = _command ?? throw new DeviceException(DeviceError.Locked);
        DeviceException? last = null;
        for (var attempt = 0; attempt < Retries; attempt++)
        {
            Pace();
            try
            {
                device.SetOutputReport(frame);
            }
            catch (DeviceException ex)
            {
                last = ex;
                continue;
            }
            _lastExchange = Stopwatch.GetTimestamp();
            Pace(); // the full step delay after the send, as the official tool waits
            if (AwaitReply(device, write, out last) is { } response)
            {
                return response;
            }
        }
        throw last ?? new DeviceException(DeviceError.Io);
    }

    /// <summary>
    /// Polls GET_REPORT while the dongle says "pending" (0x02) or the buffer is not ready yet (0x00).
    /// Returns null when a read should be resent.
    /// </summary>
    private byte[]? AwaitReply(IHidDevice device, bool write, out DeviceException? failure)
    {
        for (var poll = 0; ; poll++)
        {
            byte[] response;
            try
            {
                response = Protocol.Normalize(device.GetInputReport(Model.ReportId, Model.PacketLength), Model.ReportId).ToArray();
            }
            catch (DeviceException ex)
            {
                failure = ex;
                return write ? throw new DeviceException(DeviceError.ResultUnknown, ex.Error.ToString(), ex) : null;
            }
            finally
            {
                _lastExchange = Stopwatch.GetTimestamp();
            }

            var status = response.Length > 0 ? response[0] : -1;
            if (status == Protocol.StatusOk)
            {
                failure = null;
                return response;
            }
            if ((status == Protocol.StatusPending && poll < BusyPolls - 1) || (status == Protocol.StatusUnsupported && poll < 2))
            {
                Thread.Sleep(_fast ? 1 : 25);
                continue;
            }
            failure = new DeviceException(DeviceError.Io, $"status {status:X2}");
            if (write)
            {
                throw new DeviceException(DeviceError.ResultUnknown, failure.Detail);
            }
            // A read may legitimately end pending (asleep) or unsupported (other generation).
            return status is Protocol.StatusPending or Protocol.StatusUnsupported ? response : null;
        }
    }

    /// <summary>The firmware needs a gap between reports (5 ms wired, 35 ms through the dongle).</summary>
    private void Pace()
    {
        var wait = (_fast ? TimeSpan.Zero : Model.StepDelay) - Stopwatch.GetElapsedTime(_lastExchange);
        if (wait > TimeSpan.Zero)
        {
            Thread.Sleep(wait);
        }
        _lastExchange = Stopwatch.GetTimestamp();
    }

    public void Dispose()
    {
        // Stop the reader before closing its handle, so no read is ever in flight on a closed (or reused) one.
        _closing.Cancel();
        _reader?.Join(TimeSpan.FromSeconds(2));
        _report?.Dispose();
        _command?.Dispose();
    }
}
