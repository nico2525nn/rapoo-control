using System.Globalization;

namespace RapooControl.Device;

public static partial class Catalog
{
    /// <summary>The udev <c>idProduct</c> pattern for every PID the app may open (lower-case hex, '|' separated).</summary>
    public static string UdevProducts => string.Join("|", Mice
        .Where(m => new Model(m, Link.Wired).Support != Support.Unsupported)
        .SelectMany(m => new[] { m.WiredPid, m.WirelessPid })
        .Where(pid => pid != 0)
        .Distinct()
        .Order()
        .Select(pid => pid.ToString("x4", CultureInfo.InvariantCulture)));
}
