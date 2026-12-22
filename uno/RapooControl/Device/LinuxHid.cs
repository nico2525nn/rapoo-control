using System.Globalization;
using System.Runtime.InteropServices;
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
                Convert.ToUInt32(vid, 16) != Protocol.VendorId ||
                (ushort)Convert.ToUInt32(pidText, 16) is var pid && !Endpoint.IsSupported(pid) ||
                InterfaceNumber(device) != 1)
            {
                continue;
            }
            var physical = uevent.GetValueOrDefault("HID_PHYS") ?? uevent.GetValueOrDefault("HID_UNIQ") ?? string.Empty;
            found.Add(new HidInfo(Path.Combine("/dev", Path.GetFileName(node)), pid, 0, 64, 32, physical));
        }
        return found;
    }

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
                return int.TryParse(text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number) ? number : -1;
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
        if (write && flock(fd, LockExclusive | LockNonBlocking) < 0)
        {
            _ = close(fd);
            throw new DeviceException(DeviceError.Busy, "another program owns the command channel");
        }
        return new Device(fd);
    }

    private static DeviceException Failure(int errno, string what) => new(errno switch
    {
        Eacces => DeviceError.Permission,
        Ebusy => DeviceError.Busy,
        _ => DeviceError.Io,
    }, $"{what}: errno {errno}");

    private sealed class Device(int fd) : IHidDevice
    {
        private int _fd = fd;

        // _IOC(READ|WRITE, 'H', nr, len): HIDIOCGINPUT is nr 0x0A, HIDIOCSOUTPUT is nr 0x0B.
        private static nuint Ioctl(int nr, int length) => (nuint)((3u << 30) | ((uint)length << 16) | ('H' << 8) | (uint)nr);

        public void SetOutputReport(byte[] data)
        {
            if (ioctl(Fd, Ioctl(0x0B, data.Length), data) < 0)
            {
                throw Failure(Marshal.GetLastPInvokeError(), "HIDIOCSOUTPUT");
            }
        }

        public byte[] GetInputReport(byte reportId, int length)
        {
            var buffer = new byte[Math.Max(length, 33)];
            buffer[0] = reportId;
            var count = ioctl(Fd, Ioctl(0x0A, buffer.Length), buffer);
            return count > 0 ? buffer[..count] : throw Failure(Marshal.GetLastPInvokeError(), "HIDIOCGINPUT");
        }

        public byte[]? Read(TimeSpan timeout)
        {
            var fds = new PollFd { Fd = Fd, Events = PollIn };
            if (poll(ref fds, 1, (int)timeout.TotalMilliseconds) <= 0)
            {
                return null;
            }
            var buffer = new byte[64];
            var count = (int)read(Fd, buffer, buffer.Length);
            return count >= 0 ? buffer[..count] : throw Failure(Marshal.GetLastPInvokeError(), "read");
        }

        private int Fd => _fd >= 0 ? _fd : throw new ObjectDisposedException(nameof(LinuxHid));

        public void Dispose()
        {
            var fd = Interlocked.Exchange(ref _fd, -1);
            if (fd >= 0)
            {
                _ = close(fd);
            }
        }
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
    private static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int flock(int fd, int operation);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, nuint request, byte[] buffer);

    [DllImport("libc", SetLastError = true)]
    private static extern int poll(ref PollFd fds, nuint count, int timeout);

    [DllImport("libc", SetLastError = true)]
    private static extern nint read(int fd, byte[] buffer, nint count);
}
