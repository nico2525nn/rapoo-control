namespace RapooControl.Device;

/// <summary>One HID collection on the Rapoo vendor interface (MI_01). Usage 0 means unknown (Linux hidraw).</summary>
public sealed record HidInfo(string Path, ushort ProductId, ushort Usage, int InputLength, int OutputLength, string PhysicalId)
{
    /// <summary>Identifies one attached device: a reused hidraw path with another mouse behind it is a different key.</summary>
    public string Key => $"{Path}|{ProductId:X4}|{PhysicalId}";
}

public interface IHidDevice : IDisposable
{
    /// <summary>Control-pipe SET_REPORT (Output); byte 0 is the report id.</summary>
    void SetOutputReport(byte[] data);

    /// <summary>Control-pipe GET_REPORT (Input).</summary>
    byte[] GetInputReport(byte reportId, int length);

    /// <summary>
    /// One interrupt report, or null on timeout or cancellation (a cancelled read ends within <paramref name="timeout"/>).
    /// Blocks the caller: only the dedicated report thread calls it, never a UI or thread-pool thread.
    /// </summary>
    byte[]? Read(TimeSpan timeout, CancellationToken cancel);
}

public interface IHidProvider
{
    /// <summary>Lists catalog Rapoo PIDs (supported or only recognised) on interface 1; the gaming interface MI_00 is never opened.</summary>
    IReadOnlyList<HidInfo> Enumerate();

    IHidDevice Open(HidInfo info, bool write);
}

/// <summary>The command collection (Usage 0x000E) and notification collection (Usage 0x0002) of one physical mouse.</summary>
public sealed record Endpoint(Model Model, HidInfo Command, HidInfo? Report)
{
    private const ushort UsageCommand = 0x000E;
    private const ushort UsageReport = 0x0002;

    /// <summary>Any catalog mouse, including families that are only recognised.</summary>
    public static bool IsSupported(ushort productId) => Model.Find(productId) is not null;

    /// <summary>
    /// Groups collections by physical device, highest priority first (wired over dongle).
    /// A group with two command collections cannot be told apart and is reported as ambiguous.
    /// </summary>
    public static IReadOnlyList<Endpoint> Match(IEnumerable<HidInfo> infos, out bool ambiguous)
    {
        var found = new List<Endpoint>();
        ambiguous = false;
        foreach (var group in infos.GroupBy(i => (i.ProductId, i.PhysicalId)))
        {
            var model = Model.Find(group.Key.ProductId)!;
            var hint = model.ReportHint;
            var commands = group.Where(i => i.Usage is UsageCommand or 0).ToArray();
            if (commands.Length != 1)
            {
                ambiguous |= commands.Length > 1;
                continue;
            }
            var report = group.Where(i => i.Usage is UsageReport or 0)
                .OrderByDescending(i => i.Path.Contains(hint.Collection, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(i => i.InputLength == hint.Length)
                .ThenByDescending(i => model.Spec.Family == Family.Nordic54 ? i.InputLength : 0)
                .ThenBy(i => i.Path, StringComparer.Ordinal)
                .FirstOrDefault();
            found.Add(new Endpoint(model, commands[0], report));
        }
        return found.OrderByDescending(e => e.Model.Priority).ThenBy(e => e.Command.Path, StringComparer.Ordinal).ToArray();
    }

    public static IHidProvider NativeProvider() =>
        OperatingSystem.IsWindows() ? new WindowsHid() :
        OperatingSystem.IsLinux() ? new LinuxHid() :
        throw new DeviceException(DeviceError.NotFound, "unsupported platform");
}
