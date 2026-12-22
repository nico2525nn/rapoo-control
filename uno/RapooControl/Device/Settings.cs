using RapooControl.Localization;

namespace RapooControl.Device;

public sealed record Battery(int Percent, bool Charging);

public sealed record Firmware(string? Mouse, string? Dongle);

public sealed record DpiStage(int Index, int X, int Y);

/// <summary>All seven onboard slots; only the first <see cref="StageCount"/> are active.</summary>
public sealed record DpiConfig(int StageCount, int CurrentStage, IReadOnlyList<DpiStage> Stages)
{
    public const int Slots = 7;

    public DpiConfig Normalized(DpiRange range)
    {
        if (StageCount is < 1 or > Slots || Stages.Count != Slots)
        {
            throw new DeviceException(DeviceError.Invalid, $"DPI stages {Stages.Count}, count {StageCount}");
        }
        return this with
        {
            CurrentStage = CurrentStage >= 1 && CurrentStage <= StageCount ? CurrentStage : 1,
            Stages = Stages.Select((s, i) => new DpiStage(i + 1, range.Normalize(s.X), range.Normalize(s.Y))).ToArray(),
        };
    }

    public bool Equals(DpiConfig? other) =>
        other is not null && StageCount == other.StageCount && CurrentStage == other.CurrentStage &&
        Stages.SequenceEqual(other.Stages);

    public override int GetHashCode() => HashCode.Combine(StageCount, CurrentStage, Stages.Count);
}

/// <summary>How the press / release debounce bytes are stored.</summary>
public enum DebounceCodec
{
    /// <summary>Realtek Gen A: step index 0..6 over 0.5 ms raw units.</summary>
    HalfMsSteps,

    /// <summary>Gen B: milliseconds 0..32, stored plus two.</summary>
    MsPlusTwo,

    /// <summary>Nordic54: step index 0..6 over the raw values 3, 4, 5, 8, 16, 24, 32 (assumed ms).</summary>
    Nordic54Steps,
}

/// <summary>Debounce is a step index or milliseconds, as <see cref="DebounceCodec"/> says.</summary>
public sealed record SensorConfig(
    int LiftOff,
    bool MotionSync,
    int PressDebounce,
    int ReleaseDebounce,
    int SleepMinutes,
    bool Ripple,
    bool LinearCorrection,
    int AngleDeg,
    bool GlassMode,
    bool LedLowPower);

public readonly record struct ButtonAction(byte B0, byte B1, byte B2, byte B3)
{
    public static ButtonAction Of(string type) => Protocol.Actions.First(a => a.Type == type).Raw;

    public static ButtonAction Keyboard(KeyModifiers modifiers, byte key) => new(0x02, 0x00, (byte)modifiers, key);

    public Protocol.ActionInfo? Fixed
    {
        get
        {
            var self = this;
            return Protocol.Actions.FirstOrDefault(a => a.Raw == self);
        }
    }

    public string Type => Fixed?.Type ?? B0 switch
    {
        0x02 => "keyboard",
        0x00 when B1 == 0 && B2 == 0 && B3 == 0 => "disabled",
        _ => "unknown",
    };

    public bool IsLeftClick => Type == "left_click";

    public KeyModifiers Modifiers => B0 == 0x02 ? (KeyModifiers)((B2 | (B2 >> 4)) & 0x0F) : KeyModifiers.None;

    public byte Key => B0 == 0x02 ? B3 : (byte)0;

    public byte[] ToArray() => [B0, B1, B2, B3];

    public static ButtonAction From(ReadOnlySpan<byte> raw) => new(raw[0], raw[1], raw[2], raw[3]);
}

[Flags]
public enum KeyModifiers : byte
{
    None = 0,
    Ctrl = 0x01,
    Shift = 0x02,
    Alt = 0x04,
    Win = 0x08,
}

public sealed record ButtonSlot(int Id, StringKey NameKey, ushort Address, string DefaultType, bool Clickable);

public sealed record ButtonMapping(ButtonSlot Slot, ButtonAction Action);

public sealed record Snapshot(
    long Generation,
    Model Model,
    Opcodes Opcodes,
    Battery Battery,
    Firmware? Firmware,
    int PollingRateHz,
    DpiConfig Dpi,
    SensorConfig Sensor,
    IReadOnlyList<ButtonMapping> Buttons);

/// <summary>
/// What a write should change; null fields are left alone. With <paramref name="SensorBasis"/> only the sensor
/// fields that differ from it are sent, so values changed elsewhere since the page loaded are kept.
/// </summary>
public sealed record Changes(
    int? PollingRateHz = null,
    DpiConfig? Dpi = null,
    SensorConfig? Sensor = null,
    IReadOnlyList<ButtonMapping>? Buttons = null,
    SensorConfig? SensorBasis = null)
{
    public bool TouchesSettings => PollingRateHz is not null || Dpi is not null || Sensor is not null;

    /// <summary>
    /// Throws before any I/O so an invalid request is never half applied. Sensor values are checked by
    /// <see cref="Protocol.EncodeSettings"/>, which knows which of them change, still before the first write.
    /// </summary>
    public void Validate(Model model)
    {
        if (PollingRateHz is { } hz && (hz > model.MaxRateHz || Protocol.EncodePollingRate(hz) == 0))
        {
            throw new DeviceException(DeviceError.Invalid, $"{hz} Hz > {model.MaxRateHz} Hz");
        }
        _ = Dpi?.Normalized(model.Spec.Dpi);
        if (Buttons is { } buttons)
        {
            Protocol.ValidateButtons(buttons, model);
        }
    }

    public bool IsAppliedTo(Snapshot snapshot) =>
        (PollingRateHz is not { } hz || snapshot.PollingRateHz == hz) &&
        (Dpi is null || snapshot.Dpi == Dpi.Normalized(snapshot.Model.Spec.Dpi)) &&
        (Sensor is null || snapshot.Sensor == Protocol.Merge(snapshot.Sensor, Sensor, SensorBasis ?? Sensor)) &&
        (Buttons is null || Buttons.All(b => snapshot.Buttons.Any(a => a.Slot.Id == b.Slot.Id && a.Action == b.Action)));
}
