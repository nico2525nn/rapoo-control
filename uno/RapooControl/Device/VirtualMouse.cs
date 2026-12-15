using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace RapooControl.Device;

/// <summary>
/// A memory-backed Gen-A mouse for demo mode and tests. It answers as a wireless VT9 Pro 4K unless told to
/// enumerate as another catalog PID, which shows how the UI adapts to that model.
/// </summary>
public sealed class VirtualMouse(ushort productId = 0x1211) : IHidProvider
{
    /// <summary>Gen-B models answer only the 0xBx set; the simulator maps it onto its Gen-A core.</summary>
    private readonly bool _genB = Model.Find(productId)?.Opcodes.Gen == 2;

    public HidInfo CommandInfo { get; } = new("virtual://rapoo/mi_01/col04", productId, 0x000E, 32, 32, "virtual");

    public HidInfo ReportInfo { get; } = new("virtual://rapoo/mi_01/col06", productId, 0x0002, 10, 0, "virtual");

    private readonly Lock _gate = new();
    private readonly BlockingCollection<byte[]> _reports = [];
    private byte[] _reply = new byte[Protocol.PacketLength];

    public byte[] Memory { get; } = Fresh();

    public bool Present { get; set; } = true;

    public bool Asleep { get; set; }

    public int BatteryPercent { get; set; } = 82;

    /// <summary>Test hook: called with every command frame; return false to drop the reply.</summary>
    public Func<byte[], bool>? OnCommand { get; set; }

    public void Push(byte[] report) => _reports.Add(report);

    public IReadOnlyList<HidInfo> Enumerate() => Present ? new[] { CommandInfo, ReportInfo } : Array.Empty<HidInfo>();

    public IHidDevice Open(HidInfo info, bool write) =>
        info == CommandInfo ? new CommandDevice(this) : new ReportDevice(this);

    private static byte[] Fresh()
    {
        var memory = new byte[0x1000];
        void Set(int address, params byte[] bytes) => bytes.CopyTo(memory, address);
        Array.Fill(memory, (byte)0xFF);
        foreach (var slot in Protocol.Buttons)
        {
            ButtonAction.Of(slot.DefaultType).ToArray().CopyTo(memory, slot.Address);
        }
        Set(0x0880, 0x01, 0x00, 0x01, 0xFF);
        Set(0x0884, 0x02, 0x01, 0x01, 0x00);
        ushort[] dpi = [400, 800, 1200, 1600, 3200, 6400, 1000];
        for (var i = 0; i < dpi.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(memory.AsSpan(0x0888 + i * 2), dpi[i]);
            BinaryPrimitives.WriteUInt16LittleEndian(memory.AsSpan(0x08C8 + i * 2), dpi[i]);
        }
        Set(0x0888 + 14, 6, 0);
        Set(0x08C8 + 14, 6, 0);
        Set(0x0898, 0x03, 0x00, 0x02, 0x01);
        Set(0x08C0, 0x08, 0x08, 0x0A, 0x03, 0x00, 0x00, 0x01, 0x00);
        return memory;
    }

    /// <summary>The Gen-A core opcode for a request, or 0 (unsupported) for the other generation's set.</summary>
    private byte Native(byte opcode) => _genB
        ? (byte)(opcode switch { 0xB3 => 0xA3, 0xB4 => 0xA4, 0xB5 => 0xA5, 0xBA => 0xAA, 0xD0 => 0xD0, _ => 0x00 })
        : opcode is >= 0xB0 and <= 0xBF or 0xD0 ? (byte)0x00 : opcode;

    private void Handle(byte[] frame)
    {
        lock (_gate)
        {
            var reply = new byte[Protocol.PacketLength];
            _reply = reply;
            if (OnCommand?.Invoke(frame) == false)
            {
                return;
            }
            var (target, opcode, count, address) = (frame[1], frame[2], frame[3], BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4)));
            opcode = Native(opcode);
            if (target == 0xFF && opcode == Opcodes.GenA.Dongle)
            {
                (reply[0], reply[1]) = (Protocol.StatusOk, 222);
                return;
            }
            if (Asleep)
            {
                reply[0] = Protocol.StatusPending;
                return;
            }
            reply[0] = Protocol.StatusOk;
            switch (opcode)
            {
                case 0xAA:
                    (reply[1], reply[2]) = (1, (byte)BatteryPercent);
                    break;
                case 0xA3:
                    reply[1] = 125;
                    break;
                case 0xA4:
                    Memory.AsSpan((int)address, count).CopyTo(reply.AsSpan(4));
                    break;
                case 0xA5:
                    frame.AsSpan(8, count).CopyTo(Memory.AsSpan((int)address));
                    break;
                case 0xAD when frame[3] == 0x52 && frame[4] == 0x3D:
                case 0xD0:
                    Fresh().CopyTo(Memory, 0);
                    break;
                default:
                    reply[0] = Protocol.StatusUnsupported;
                    break;
            }
        }
    }

    private sealed class CommandDevice(VirtualMouse mouse) : IHidDevice
    {
        public void SetOutputReport(byte[] data) => mouse.Handle(data);

        public byte[] GetInputReport(byte reportId, int length)
        {
            lock (mouse._gate)
            {
                return [.. mouse._reply];
            }
        }

        public byte[]? Read(TimeSpan timeout) => throw new InvalidOperationException("command handle");

        public void Dispose()
        {
        }
    }

    private sealed class ReportDevice(VirtualMouse mouse) : IHidDevice
    {
        private readonly CancellationTokenSource _closed = new();

        public void SetOutputReport(byte[] data) => throw new InvalidOperationException("report handle");

        public byte[] GetInputReport(byte reportId, int length) => throw new InvalidOperationException("report handle");

        public byte[]? Read(TimeSpan timeout)
        {
            try
            {
                return mouse._reports.TryTake(out var report, (int)timeout.TotalMilliseconds, _closed.Token) ? report : null;
            }
            catch (OperationCanceledException)
            {
                throw new ObjectDisposedException(nameof(ReportDevice));
            }
        }

        public void Dispose() => _closed.Cancel();
    }
}
