using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RapooControl.Services;

namespace RapooControl.Device;

/// <summary>
/// hidraw exposes one node per USB interface, so the MI_01 node serves both the command
/// ioctls and the notification reads.
/// </summary>
internal sealed class LinuxHid : IHidProvider
{
    private const int ReadOnly = 0x0000;
    private const int ReadWrite = 0x0002;
    private const int NonBlocking = 0x0800;
    private const int CloseOnExec = 0x80000;
    private const short PollIn = 0x0001;
    private const int Eintr = 4;
    private const int Eagain = 11;
    private const int Eacces = 13;
    private const int Ebusy = 16;
    private const int LockExclusive = 2;
    private const int LockNonBlocking = 4;

    public IReadOnlyList<HidInfo> Enumerate()
    {
        const string root = "/sys/class/hidraw";
        if (!Directory.Exists(root))
        {
            return [];
        }
        var found = new List<HidInfo>();
        foreach (var node in Directory.GetDirectories(root, "hidraw*"))
        {
            var device = Path.Combine(node, "device");
            if (ReadSysfs(Path.Combine(device, "uevent")) is not { } ueventText)
            {
                continue;
            }
            var uevent = ueventText.Split('\n')
                .Select(line => line.Split('=', 2)).Where(kv => kv.Length == 2)
                .GroupBy(kv => kv[0]).ToDictionary(g => g.Key, g => g.First()[1]);
            if (!uevent.TryGetValue("HID_ID", out var id) || id.Split(':') is not [_, var vid, var pidText] ||
                !TryHex(vid, out var vendor) || vendor != Protocol.VendorId ||
                !TryHex(pidText, out var product) || (ushort)product is var pid && !Endpoint.IsSupported(pid) ||
                InterfaceNumber(device) != 1)
            {
                continue;
            }
            var physical = uevent.GetValueOrDefault("HID_PHYS") ?? uevent.GetValueOrDefault("HID_UNIQ") ?? string.Empty;
            found.Add(new HidInfo(Path.Combine("/dev", Path.GetFileName(node)), pid, 0, 64, 32, physical));
        }
        return found;
    }

    private static bool TryHex(string text, out uint value) =>
        uint.TryParse(text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// A sysfs attribute, or null when it is absent (normal while walking up the device tree) or unreadable.
    /// An unreadable node is logged, so a mouse that vanished from enumeration leaves a reason behind.
    /// </summary>
    private static string? ReadSysfs(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"read {path}", ex);
            return null;
        }
    }

    private static int InterfaceNumber(string device)
    {
        for (var dir = new DirectoryInfo(device).ResolveLinkTarget(true)?.FullName ?? device; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            if (ReadSysfs(Path.Combine(dir, "bInterfaceNumber")) is { } text)
            {
                return TryHex(text, out var number) ? (int)number : -1;
            }
        }
        return -1;
    }

    /// <summary>A writable open takes an exclusive flock on the hidraw node, as earlier releases did.</summary>
    public IHidDevice Open(HidInfo info, bool write)
    {
        var fd = open(System.Text.Encoding.UTF8.GetBytes(info.Path + "\0"), (write ? ReadWrite : ReadOnly) | NonBlocking | CloseOnExec);
        if (fd < 0)
        {
            throw Failure(Marshal.GetLastPInvokeError(), $"open {info.Path}");
        }
        var handle = new SafeFileHandle(fd, ownsHandle: true);
        if (write && flock(handle, LockExclusive | LockNonBlocking) < 0)
        {
            handle.Dispose();
            throw new DeviceException(DeviceError.Busy, "another program owns the command channel");
        }
        return new Device(handle);
    }

    private static DeviceException Failure(int errno, string what) => new(errno switch
    {
        Eacces => DeviceError.Permission,
        Ebusy => DeviceError.Busy,
        _ => DeviceError.Io,
    }, $"{what}: errno {errno}");

    /// <summary>The safe handle keeps the descriptor open while a call is in flight, so its number is never reused under one.</summary>
    private sealed class Device(SafeFileHandle handle) : IHidDevice
    {
        // _IOC(READ|WRITE, 'H', nr, len): HIDIOCGINPUT is nr 0x0A, HIDIOCSOUTPUT is nr 0x0B.
        private static nuint Ioctl(int nr, int length) => (nuint)((3u << 30) | ((uint)length << 16) | ('H' << 8) | (uint)nr);

        public void SetOutputReport(byte[] data)
        {
            if (ioctl(handle, Ioctl(0x0B, data.Length), data) < 0)
            {
                throw Failure(Marshal.GetLastPInvokeError(), "HIDIOCSOUTPUT");
            }
        }

        public byte[] GetInputReport(byte reportId, int length)
        {
            var buffer = new byte[Math.Max(length, 33)];
            buffer[0] = reportId;
            var count = ioctl(handle, Ioctl(0x0A, buffer.Length), buffer);
            return count switch
            {
                > 0 => buffer[..count],
                0 => throw new DeviceException(DeviceError.Io, "HIDIOCGINPUT: empty report"),
                _ => throw Failure(Marshal.GetLastPInvokeError(), "HIDIOCGINPUT"),
            };
        }

        /// <summary>poll cannot be woken by the token; the caller's short timeout bounds the wait instead.</summary>
        public byte[]? Read(TimeSpan timeout, CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested || !Poll((int)timeout.TotalMilliseconds))
            {
                return null;
            }
            var buffer = new byte[64];
            var count = (int)read(handle, buffer, buffer.Length);
            if (count > 0)
            {
                return buffer[..count];
            }
            var errno = count == 0 ? 0 : Marshal.GetLastPInvokeError();
            return errno is Eintr or Eagain ? null : throw Failure(errno, "read"); // 0: the node reached end of file (unplugged)
        }

        private bool Poll(int milliseconds)
        {
            var added = false;
            try
            {
                handle.DangerousAddRef(ref added);
                var fds = new PollFd { Fd = (int)handle.DangerousGetHandle(), Events = PollIn };
                var ready = poll(ref fds, 1, milliseconds);
                if (ready < 0 && Marshal.GetLastPInvokeError() is not Eintr and var errno)
                {
                    throw Failure(errno, "poll");
                }
                return ready > 0;
            }
            finally
            {
                if (added)
                {
                    handle.DangerousRelease();
                }
            }
        }

        public void Dispose() => handle.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open(byte[] nulTerminatedPath, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int flock(SafeFileHandle fd, int operation);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(SafeFileHandle fd, nuint request, byte[] buffer);

    [DllImport("libc", SetLastError = true)]
    private static extern int poll(ref PollFd fds, nuint count, int timeout);

    [DllImport("libc", SetLastError = true)]
    private static extern nint read(SafeFileHandle fd, byte[] buffer, nint count);
}
