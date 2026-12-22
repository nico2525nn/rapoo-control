using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using RapooControl.Services;

namespace RapooControl.Device;

/// <summary>SetupAPI enumeration plus HidD_* control-pipe reports, matching what the official tool does.</summary>
internal sealed partial class WindowsHid : IHidProvider
{
    private const int DigcfPresent = 0x02;
    private const int DigcfDeviceInterface = 0x10;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint ShareReadWrite = 0x03;
    private const uint OpenExisting = 3;
    private const uint FlagOverlapped = 0x40000000;
    private const int HidpStatusSuccess = 0x00110000;
    private const int ErrorSharingViolation = 32;
    private const int ErrorAccessDenied = 5;
    private const int ErrorNoMoreItems = 259;

    // DEVPKEY_Device_ContainerId: one id shared by every interface of a physical device.
    private static readonly DevPropKey ContainerId = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);

    [GeneratedRegex(@"vid_([0-9a-f]{4})&pid_([0-9a-f]{4})&mi_([0-9a-f]{2})", RegexOptions.IgnoreCase)]
    private static partial Regex PathIds();

    public IReadOnlyList<HidInfo> Enumerate()
    {
        HidD_GetHidGuid(out var hidGuid);
        var set = SetupDiGetClassDevsW(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == new IntPtr(-1))
        {
            throw new DeviceException(DeviceError.Io, $"Win32 error {Marshal.GetLastPInvokeError()}");
        }
        try
        {
            var found = new List<HidInfo>();
            var iface = new DeviceInterfaceData { Size = Marshal.SizeOf<DeviceInterfaceData>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref iface); index++)
            {
                if (Describe(set, ref iface) is { } info)
                {
                    found.Add(info);
                }
            }
            return Marshal.GetLastPInvokeError() is ErrorNoMoreItems
                ? found
                : throw new DeviceException(DeviceError.Io, $"enumerate: Win32 error {Marshal.GetLastPInvokeError()}");
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static HidInfo? Describe(IntPtr set, ref DeviceInterfaceData iface)
    {
        var devInfo = new DevInfoData { Size = Marshal.SizeOf<DevInfoData>() };
        SetupDiGetDeviceInterfaceDetailW(set, ref iface, IntPtr.Zero, 0, out var size, ref devInfo);
        if (size < 8)
        {
            return null; // unplugged while enumerating
        }
        var detail = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetailW(set, ref iface, detail, size, out _, ref devInfo))
            {
                return null;
            }
            var path = Marshal.PtrToStringUni(detail + 4) ?? string.Empty;

            // Filter on the symbolic path before opening anything: MI_00 (the 4 kHz input interface) is never touched.
            var ids = PathIds().Match(path);
            if (!ids.Success ||
                ushort.Parse(ids.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) != Protocol.VendorId ||
                ids.Groups[3].Value != "01" ||
                ushort.Parse(ids.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) is var pid && !Endpoint.IsSupported(pid))
            {
                return null;
            }

            using var handle = CreateFileW(path, 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out var preparsed))
            {
                // Without a trace the mouse would simply be "not connected".
                AppLog.Warn($"query HID collection {path}: Win32 error {Marshal.GetLastPInvokeError()}");
                return null;
            }
            var caps = new byte[64];
            var status = HidP_GetCaps(preparsed, caps);
            HidD_FreePreparsedData(preparsed);
            if (status != HidpStatusSuccess || Read16(caps, 2) < 0xFF00)
            {
                return null; // only vendor collections; Windows owns the mouse and keyboard ones
            }

            var container = new byte[16];
            var physical = SetupDiGetDevicePropertyW(set, ref devInfo, ContainerId, out _, container, 16, out _, 0)
                ? new Guid(container).ToString()
                : string.Empty;
            return new HidInfo(path, pid, Read16(caps, 0), Read16(caps, 4), Read16(caps, 6), physical);
        }
        finally
        {
            Marshal.FreeHGlobal(detail);
        }
    }

    private static ushort Read16(byte[] buffer, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset));

    /// <summary>
    /// A writable open takes a named mutex per product, shared with earlier releases, so two programs never
    /// interleave command reports. The handle is the lease; closing it releases the mouse.
    /// </summary>
    public IHidDevice Open(HidInfo info, bool write)
    {
        Mutex? lease = null;
        if (write)
        {
            lease = new Mutex(false, $@"Local\RapooVT9Pro4K_{Protocol.VendorId:X4}_{info.ProductId:X4}", out var created);
            if (!created)
            {
                lease.Dispose();
                throw new DeviceException(DeviceError.Busy, "another program owns the command channel");
            }
        }
        // Command handles are synchronous like RapooGameDev; the report handle is overlapped so reads can time out.
        var handle = CreateFileW(info.Path, write ? GenericRead | GenericWrite : GenericRead, ShareReadWrite,
            IntPtr.Zero, OpenExisting, write ? 0 : FlagOverlapped, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            lease?.Dispose();
            throw new DeviceException(error switch
            {
                ErrorSharingViolation => DeviceError.Busy,
                ErrorAccessDenied => DeviceError.Permission,
                _ => DeviceError.Io,
            }, $"Win32 error {error}");
        }
        try
        {
            return new Device(handle, info, lease);
        }
        catch
        {
            handle.Dispose();
            lease?.Dispose();
            throw;
        }
    }

    private sealed class Device(SafeFileHandle handle, HidInfo info, Mutex? lease) : IHidDevice
    {
        private readonly FileStream? _reports = lease is null ? new FileStream(handle, FileAccess.Read, 0, isAsync: true) : null;

        public void SetOutputReport(byte[] data)
        {
            var buffer = new byte[Math.Max(data.Length, info.OutputLength)];
            data.CopyTo(buffer, 0);
            if (!HidD_SetOutputReport(handle, buffer, buffer.Length))
            {
                throw new DeviceException(DeviceError.Io, $"Win32 error {Marshal.GetLastPInvokeError()}");
            }
        }

        public byte[] GetInputReport(byte reportId, int length)
        {
            var buffer = new byte[Math.Max(Math.Max(length, info.InputLength), 32)];
            buffer[0] = reportId;
            return HidD_GetInputReport(handle, buffer, buffer.Length)
                ? buffer
                : throw new DeviceException(DeviceError.Io, $"Win32 error {Marshal.GetLastPInvokeError()}");
        }

        /// <summary>
        /// An overlapped read can only time out by cancellation, hence ReadAsync with a token. Waiting on it is
        /// safe because the caller is the dedicated report thread: it has no SynchronizationContext to deadlock on,
        /// the I/O completes on an IOCP thread, and no thread-pool thread is held. The guard keeps it that way.
        /// </summary>
        public byte[]? Read(TimeSpan timeout, CancellationToken cancel)
        {
            if (SynchronizationContext.Current is not null || Thread.CurrentThread.IsThreadPoolThread)
            {
                throw new InvalidOperationException("Read blocks; call it from the report thread, not a UI or pool thread.");
            }
            var stream = _reports ?? throw new InvalidOperationException("command handle");
            var buffer = new byte[Math.Max(info.InputLength, 64)];
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            cts.CancelAfter(timeout);
            try
            {
                var count = stream.ReadAsync(buffer, cts.Token).AsTask().GetAwaiter().GetResult();
                return buffer[..count];
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        public void Dispose()
        {
            _reports?.Dispose();
            handle.Dispose();
            lease?.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInterfaceData
    {
        public int Size;
        public Guid ClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevInfoData
    {
        public int Size;
        public Guid ClassGuid;
        public int DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DevPropKey(Guid FormatId, int PropertyId);

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid guid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsed);

    [DllImport("hid.dll")]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsed);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsed, byte[] caps);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetOutputReport(SafeFileHandle device, byte[] buffer, int length);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetInputReport(SafeFileHandle device, byte[] buffer, int length);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr parent, int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid classGuid, uint index, ref DeviceInterfaceData data);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref DeviceInterfaceData data, IntPtr detail, int size, out int required, ref DevInfoData devInfo);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref DevInfoData devInfo, in DevPropKey key, out int type, byte[] buffer, int size, out int required, int flags);

    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
}
