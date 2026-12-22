namespace RapooControl.Device;

/// <summary>Why a device operation failed. Every failure carries exactly one.</summary>
public enum DeviceError
{
    NotFound,
    Asleep,
    Busy,
    Permission,
    Ambiguous,
    DeviceChanged,
    ResultUnknown,
    Partial,
    Locked,
    Updating,
    MissingLeftClick,
    VerifyFailed,
    Invalid,
    Io,
    Unsupported,
}

/// <summary>
/// A device failure. The user-visible sentence is chosen by
/// <see cref="Error"/> in the localization catalogs; <see cref="Detail"/> is a
/// language-neutral technical suffix (status codes, ranges, model names).
/// </summary>
public class DeviceException(DeviceError error, string? detail = null, Exception? innerException = null)
    : Exception(detail is null ? $"Device error: {error}" : $"Device error: {error} ({detail})", innerException)
{
    public DeviceError Error { get; } = error;

    public string? Detail { get; } = detail;
}

/// <summary>A catalog mouse whose protocol is not implemented, or whose settings did not decode as expected.</summary>
public sealed class UnsupportedMouseException(Model model) : DeviceException(DeviceError.Unsupported, model.Name)
{
    public Model Model { get; } = model;
}
