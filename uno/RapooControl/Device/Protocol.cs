using System.Buffers.Binary;
using System.Globalization;
using RapooControl.Localization;

namespace RapooControl.Device;

/// <summary>Pure frame builders and codecs of the Rapoo vendor protocol; the few dialect differences branch on <see cref="Family"/>.</summary>
public static class Protocol
{
    public const ushort VendorId = 0x24AE;
    public const byte ReportId = 0xBA;
    public const int PacketLength = 32;
    public const byte StatusUnsupported = 0x00;
    public const byte StatusOk = 0x01;
    public const byte StatusPending = 0x02;

    public const ushort AddrButtons = 0x0600;
    public const int ButtonTableLength = 56;

    public static readonly int[] PollingRates = [125, 250, 500, 1000, 2000, 4000];

    private static readonly (int Hz, byte Code)[] PollingCodes =
        [(125, 0x08), (250, 0x04), (500, 0x02), (1000, 0x01), (2000, 0x84), (4000, 0x82), (8000, 0x81)];

    /// <summary>Gen 1 debounce raw bytes in 0.5 ms units, indexed by step.</summary>
    public static readonly (byte Raw, double Milliseconds)[] DebounceSteps =
        [(0x01, 0.5), (0x02, 1), (0x04, 2), (0x08, 4), (0x10, 8), (0x18, 12), (0x20, 16)];

    public sealed record ActionInfo(string Type, ButtonAction Raw, StringKey LabelKey);

    public static readonly ActionInfo[] Actions =
    [
        new("left_click", new(0x03, 0x00, 0x01, 0x00), StringKey.ActionLeftClick),
        new("right_click", new(0x03, 0x00, 0x02, 0x00), StringKey.ActionRightClick),
        new("middle_click", new(0x03, 0x00, 0x04, 0x00), StringKey.ActionMiddleClick),
        new("forward", new(0x03, 0x00, 0x10, 0x00), StringKey.ActionForward),
        new("back", new(0x03, 0x00, 0x08, 0x00), StringKey.ActionBack),
        new("wheel_default", new(0xFF, 0xFF, 0xFF, 0xFF), StringKey.ActionWheelDefault),
        new("fire_triple", new(0x03, 0x00, 0x01, 0x01), StringKey.ActionFireTriple),
        new("dpi_plus", new(0x08, 0x00, 0x05, 0x00), StringKey.ActionDpiPlus),
        new("dpi_minus", new(0x08, 0x00, 0x06, 0x00), StringKey.ActionDpiMinus),
        new("dpi_cycle", new(0x08, 0x00, 0x03, 0x00), StringKey.ActionDpiCycle),
        new("sniper_dpi", new(0x09, 0x00, 0x01, 0x00), StringKey.ActionSniperDpi),
        new("profile_switch", new(0x09, 0x00, 0x03, 0x00), StringKey.ActionProfileSwitch),
        new("polling_switch", new(0x0A, 0x00, 0x01, 0x00), StringKey.ActionPollingSwitch),
        new("receiver_switch", new(0x0A, 0x00, 0x00, 0x00), StringKey.ActionReceiverSwitch),
        new("media_play_pause", new(0x04, 0x00, 0x00, 0xCD), StringKey.ActionMediaPlayPause),
        new("media_stop", new(0x04, 0x00, 0x00, 0xB7), StringKey.ActionMediaStop),
        new("media_prev", new(0x04, 0x00, 0x00, 0xB6), StringKey.ActionMediaPrevious),
        new("media_next", new(0x04, 0x00, 0x00, 0xB5), StringKey.ActionMediaNext),
        new("media_vol_up", new(0x04, 0x00, 0x00, 0xE9), StringKey.ActionMediaVolumeUp),
        new("media_vol_down", new(0x04, 0x00, 0x00, 0xEA), StringKey.ActionMediaVolumeDown),
        new("media_mute", new(0x04, 0x00, 0x00, 0xE2), StringKey.ActionMediaMute),
        new("media_player", new(0x04, 0x00, 0x01, 0x83), StringKey.ActionMediaPlayer),
        new("app_mail", new(0x04, 0x00, 0x01, 0x8A), StringKey.ActionMail),
        new("app_calculator", new(0x04, 0x00, 0x01, 0x92), StringKey.ActionCalculator),
        new("app_explorer", new(0x04, 0x00, 0x01, 0x94), StringKey.ActionFileExplorer),
        new("disabled", new(0x07, 0x00, 0x00, 0x00), StringKey.Disabled),
    ];

    /// <summary>Physical buttons in UI order; ids match the official layout file.</summary>
    public static readonly ButtonSlot[] Buttons =
    [
        new(0, StringKey.ButtonLeftClick, 0x0600, "left_click", true),
        new(1, StringKey.ButtonRightClick, 0x0608, "right_click", true),
        new(2, StringKey.ButtonMiddleClick, 0x0604, "middle_click", true),
        new(7, StringKey.ButtonForward, 0x0614, "forward", true),
        new(8, StringKey.ButtonBack, 0x0618, "back", true),
        new(5, StringKey.ButtonDpiPlus, 0x060C, "dpi_plus", true),
        new(6, StringKey.ButtonDpiMinus, 0x0610, "dpi_minus", true),
        new(11, StringKey.ButtonScrollUp, 0x0624, "wheel_default", false),
        new(12, StringKey.ButtonScrollDown, 0x0628, "wheel_default", false),
        new(13, StringKey.ButtonBottomDiy, 0x0634, "receiver_switch", true),
    ];

    public static readonly (byte Code, string Name)[] Keys = BuildKeys();

    public static IReadOnlyList<ButtonMapping> DefaultButtons(Model model) =>
        model.Buttons.Select(slot => new ButtonMapping(slot, ButtonAction.Of(slot.DefaultType))).ToArray();

    // ---- frames ----

    public static byte[] Command(Model model, byte opcode, ReadOnlySpan<byte> payload = default) =>
        Frame(model, model.Target, opcode, payload);

    public static byte[] Frame(Model model, byte target, byte opcode, ReadOnlySpan<byte> payload)
    {
        var frame = new byte[model.PacketLength];
        frame[0] = model.ReportId;
        frame[1] = target;
        frame[2] = opcode;
        payload.CopyTo(frame.AsSpan(3));
        return frame;
    }

    public static byte[] MemoryArgs(ushort address, int count, ReadOnlySpan<byte> data = default)
    {
        var args = new byte[5 + data.Length];
        args[0] = (byte)count;
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(1), address);
        data.CopyTo(args.AsSpan(5));
        return args;
    }

    /// <summary>Windows strips the report id from GET_REPORT, hidraw keeps it.</summary>
    public static ReadOnlySpan<byte> Normalize(ReadOnlySpan<byte> raw, byte reportId) =>
        raw.Length > 0 && raw[0] == reportId ? raw[1..] : raw;

    // ---- decoders ----

    public static Battery? ParseBattery(ReadOnlySpan<byte> resp) => resp[0] switch
    {
        StatusOk => new Battery(Math.Min((int)resp[2], 100), resp[1] > 1),
        StatusPending => null,
        _ => throw new DeviceException(DeviceError.Io, $"battery status {resp[0]:X2}"),
    };

    /// <summary>Null when the device reports no version.</summary>
    public static string? ParseFirmware(ReadOnlySpan<byte> resp)
    {
        static bool Bcd(byte b) => b >> 4 <= 9 && (b & 0x0F) <= 9;
        static int FromBcd(byte b) => (b >> 4) * 10 + (b & 0x0F);
        var raw = resp[2] > 0 && resp[3] == 0 && resp[4] == 0 && Bcd(resp[1]) && Bcd(resp[2])
            ? (uint)(FromBcd(resp[2]) * 100 + FromBcd(resp[1]))
            : BinaryPrimitives.ReadUInt32LittleEndian(resp[1..]);
        return raw == 0 ? null : $"{raw / 100}.{raw % 100:D2}";
    }

    public static int DecodePollingRate(byte code) => PollingCodes.FirstOrDefault(p => p.Code == code).Hz;

    public static byte EncodePollingRate(int hz) =>
        PollingCodes.FirstOrDefault(p => p.Hz == hz) is { Code: not 0 } p
            ? p.Code
            : throw new DeviceException(DeviceError.Invalid, $"{hz} Hz");

    // ---- settings image: 0x0880..0x08DF ----

    public const ushort ImageBase = 0x0880;
    public const int ImageLength = 0x60;

    /// <summary>The two ranges the image is read from: 0x0880..0x089B and 0x08C0..0x08D7.</summary>
    public static readonly (int Offset, int Length)[] ImageReads = [(0x00, 0x1C), (0x40, 0x18)];

    private const int Polling = 0x00, LiftOff = 0x04, DpiX = 0x08, Stage = 0x18, Sensor = 0x40, DpiY = 0x48;

    /// <summary>Writable blocks, in the order the official tool writes them.</summary>
    public static readonly (int Offset, int Length)[] Segments = [(Polling, 4), (DpiX, 16), (DpiY, 16), (Stage, 4), (LiftOff, 4), (Sensor, 8)];

    public static (int PollingRateHz, DpiConfig Dpi, SensorConfig Sensor) DecodeSettings(byte[] image, Model model, Opcodes ops) =>
        (DecodePollingRate(image[Polling]), DecodeDpi(image, model.Spec.Dpi), DecodeSensor(image, model.Debounce(ops)));

    /// <summary>Applies the changes to a copy of the image. Fields that do not change keep their raw bytes.</summary>
    public static byte[] EncodeSettings(byte[] image, Changes changes, Model model, Opcodes ops)
    {
        var next = (byte[])image.Clone();
        if (changes.PollingRateHz is { } hz)
        {
            next[Polling] = EncodePollingRate(hz);
            // Realtek keeps a wired copy at +2; Nordic54 has only byte 0.
            next[Polling + 2] = model.Link == Link.Wired && model.Spec.Family != Family.Nordic54 ? next[Polling] : next[Polling + 2];
        }
        if (changes.Dpi is { } dpi)
        {
            EncodeDpi(next, dpi.Normalized(model.Spec.Dpi), model.Spec.Dpi);
        }
        if (changes.Sensor is { } sensor)
        {
            var codec = model.Debounce(ops);
            var current = DecodeSensor(next, codec);
            EncodeSensor(next, Merge(current, sensor, changes.SensorBasis ?? current), current, codec);
        }
        return next;
    }

    /// <summary>Whether an image read from an untested mouse decodes to values this layout can produce.</summary>
    public static bool IsPlausible(byte[] image, Model model)
    {
        var count = image[DpiX + 14] + 1;
        if (DecodePollingRate(image[Polling]) == 0 || count > DpiConfig.Slots || image[Stage] >= count ||
            image[LiftOff] is < 1 or > 11 || image[Sensor + 2] is < 1 or > 120 || (sbyte)image[Sensor + 4] is < -30 or > 30)
        {
            return false;
        }
        // The active stages must hold real values on both axes (no 0 / 0xFFFF placeholders, nothing out of range).
        for (var i = 0; i < count; i++)
        {
            int x = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(DpiX + i * 2));
            int y = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(DpiY + i * 2));
            if (!model.Spec.Dpi.Contains(x) || !model.Spec.Dpi.Contains(y))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Action types the official software writes (Realtek and Nordic54 forms); anything else means the table is not where we think.</summary>
    private static readonly byte[] KnownActionTypes = [0x00, 0x02, 0x03, 0x04, 0x05, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0xFF];

    public static bool IsPlausibleButtons(ReadOnlySpan<byte> table, Model model)
    {
        foreach (var slot in model.Buttons)
        {
            if (!KnownActionTypes.Contains(table[slot.Address - AddrButtons]))
            {
                return false;
            }
        }
        return true;
    }

    private static DpiConfig DecodeDpi(byte[] image, DpiRange range)
    {
        var count = image[DpiX + 14] + 1 is var c and >= 1 and <= DpiConfig.Slots ? c : DpiConfig.Slots;
        var current = image[Stage] + 1 is var s && s >= 1 && s <= count ? s : 1;
        var stages = new DpiStage[DpiConfig.Slots];
        for (var i = 0; i < stages.Length; i++)
        {
            var x = (int)BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(DpiX + i * 2));
            x = x is 0 or 0xFFFF ? 800 : x;
            var y = (int)BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(DpiY + i * 2));
            stages[i] = new DpiStage(i + 1, x, range.Contains(y) ? y : x);
        }
        return new DpiConfig(count, current, stages);
    }

    /// <summary>Overwrites only the slots whose decoded value differs, so vendor sentinels in unchanged slots survive.</summary>
    private static void EncodeDpi(byte[] image, DpiConfig desired, DpiRange range)
    {
        var current = DecodeDpi(image, range);
        // Active slots are always written: an unset slot (0xFFFF) decodes as 800 and must not stay unset once enabled.
        foreach (var stage in desired.Stages.Where(stage => stage.Index <= desired.StageCount || stage != current.Stages[stage.Index - 1]))
        {
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(DpiX + (stage.Index - 1) * 2), (ushort)stage.X);
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(DpiY + (stage.Index - 1) * 2), (ushort)stage.Y);
        }
        image[DpiX + 14] = image[DpiY + 14] = (byte)(desired.StageCount - 1);
        image[DpiX + 15] = image[DpiY + 15] = 0;
        image[Stage] = (byte)(desired.CurrentStage - 1);
    }

    private static readonly byte[] Nordic54DebounceSteps = [3, 4, 5, 8, 16, 24, 32];

    /// <summary>The values the debounce pickers offer, in milliseconds.</summary>
    public static IReadOnlyList<(int Value, double Milliseconds)> DebounceChoices(DebounceCodec codec) => codec switch
    {
        DebounceCodec.HalfMsSteps => DebounceSteps.Select((step, index) => (index, step.Milliseconds)).ToArray(),
        DebounceCodec.MsPlusTwo => Enumerable.Range(0, 33).Select(ms => (ms, (double)ms)).ToArray(),
        DebounceCodec.Nordic54Steps => Nordic54DebounceSteps.Select((raw, index) => (index, (double)raw)).ToArray(),
        _ => throw new ArgumentOutOfRangeException(nameof(codec), codec, null),
    };

    public static int DecodeDebounce(byte raw, DebounceCodec codec) => codec switch
    {
        DebounceCodec.MsPlusTwo => Math.Max(raw - 2, 0),
        DebounceCodec.HalfMsSteps => Nearest(DebounceSteps.Select(step => step.Raw).ToArray(), raw),
        DebounceCodec.Nordic54Steps => Nearest(Nordic54DebounceSteps, raw),
        _ => throw new ArgumentOutOfRangeException(nameof(codec), codec, null),
    };

    public static byte EncodeDebounce(int value, DebounceCodec codec) => codec switch
    {
        DebounceCodec.MsPlusTwo => (byte)(Checked(value, 0, 32) + 2),
        DebounceCodec.HalfMsSteps => DebounceSteps[Checked(value, 0, DebounceSteps.Length - 1)].Raw,
        DebounceCodec.Nordic54Steps => Nordic54DebounceSteps[Checked(value, 0, Nordic54DebounceSteps.Length - 1)],
        _ => throw new ArgumentOutOfRangeException(nameof(codec), codec, null),
    };

    private static int Nearest(byte[] steps, byte raw)
    {
        var best = 0;
        for (var i = 1; i < steps.Length; i++)
        {
            best = Math.Abs(raw - steps[i]) < Math.Abs(raw - steps[best]) ? i : best;
        }
        return best;
    }

    private static SensorConfig DecodeSensor(byte[] image, DebounceCodec codec) => new(
        LiftOff: Math.Clamp(image[LiftOff] - 1, 0, 10),
        MotionSync: image[LiftOff + 1] != 0,
        PressDebounce: DecodeDebounce(image[Sensor], codec),
        ReleaseDebounce: DecodeDebounce(image[Sensor + 1], codec),
        SleepMinutes: image[Sensor + 2],
        Ripple: (image[Sensor + 3] & 0x01) == 0,
        LinearCorrection: (image[Sensor + 3] & 0x02) == 0,
        AngleDeg: Math.Clamp((int)(sbyte)image[Sensor + 4], -30, 30),
        GlassMode: image[Sensor + 5] != 0,
        LedLowPower: image[Sensor + 6] != 0);

    /// <summary><paramref name="onto"/> with every field that differs between <paramref name="desired"/> and <paramref name="basis"/>.</summary>
    public static SensorConfig Merge(SensorConfig onto, SensorConfig desired, SensorConfig basis) => new(
        desired.LiftOff != basis.LiftOff ? desired.LiftOff : onto.LiftOff,
        desired.MotionSync != basis.MotionSync ? desired.MotionSync : onto.MotionSync,
        desired.PressDebounce != basis.PressDebounce ? desired.PressDebounce : onto.PressDebounce,
        desired.ReleaseDebounce != basis.ReleaseDebounce ? desired.ReleaseDebounce : onto.ReleaseDebounce,
        desired.SleepMinutes != basis.SleepMinutes ? desired.SleepMinutes : onto.SleepMinutes,
        desired.Ripple != basis.Ripple ? desired.Ripple : onto.Ripple,
        desired.LinearCorrection != basis.LinearCorrection ? desired.LinearCorrection : onto.LinearCorrection,
        desired.AngleDeg != basis.AngleDeg ? desired.AngleDeg : onto.AngleDeg,
        desired.GlassMode != basis.GlassMode ? desired.GlassMode : onto.GlassMode,
        desired.LedLowPower != basis.LedLowPower ? desired.LedLowPower : onto.LedLowPower);

    /// <summary>Writes and range-checks only the fields that change, so an odd value already on the mouse never blocks an edit.</summary>
    private static void EncodeSensor(byte[] image, SensorConfig d, SensorConfig c, DebounceCodec codec)
    {
        void Put(int offset, bool changed, Func<int> value) => image[offset] = changed ? (byte)value() : image[offset];
        Put(LiftOff, d.LiftOff != c.LiftOff, () => Checked(d.LiftOff, 0, 10) + 1);
        Put(LiftOff + 1, d.MotionSync != c.MotionSync, () => Bit(d.MotionSync));
        Put(Sensor, d.PressDebounce != c.PressDebounce, () => EncodeDebounce(d.PressDebounce, codec));
        Put(Sensor + 1, d.ReleaseDebounce != c.ReleaseDebounce, () => EncodeDebounce(d.ReleaseDebounce, codec));
        Put(Sensor + 2, d.SleepMinutes != c.SleepMinutes, () => Checked(d.SleepMinutes, 2, 120));
        Put(Sensor + 3, (d.Ripple, d.LinearCorrection) != (c.Ripple, c.LinearCorrection),
            () => (image[Sensor + 3] & ~0x03) | (d.Ripple ? 0 : 0x01) | (d.LinearCorrection ? 0 : 0x02)); // the other bits are unknown
        Put(Sensor + 4, d.AngleDeg != c.AngleDeg, () => (sbyte)Checked(d.AngleDeg, -30, 30));
        Put(Sensor + 5, d.GlassMode != c.GlassMode, () => Bit(d.GlassMode));
        Put(Sensor + 6, d.LedLowPower != c.LedLowPower, () => Bit(d.LedLowPower));
    }

    private static int Checked(int value, int min, int max) =>
        value >= min && value <= max ? value : throw new DeviceException(DeviceError.Invalid, $"{value} not in {min}..{max}");

    private static int Bit(bool value) => value ? 1 : 0;

    public static IReadOnlyList<ButtonMapping> DecodeButtons(ReadOnlySpan<byte> table, Model model)
    {
        var slots = model.Buttons;
        var result = new ButtonMapping[slots.Count];
        for (var i = 0; i < slots.Count; i++)
        {
            result[i] = new ButtonMapping(slots[i], FromWire(ButtonAction.From(table[(slots[i].Address - AddrButtons)..]), model));
        }
        return result;
    }

    /// <summary>
    /// Nordic54 stores a shortcut as <c>02 key mod key2</c>, or <c>0D key key2 key3</c> without modifiers; the
    /// canonical form is Realtek's <c>02 00 mod key</c>. Multi-key shortcuts are left raw.
    /// </summary>
    public static ButtonAction FromWire(ButtonAction raw, Model model) => model.Spec.Family != Family.Nordic54 ? raw : raw switch
    {
        { B0: 0x02, B1: not 0, B3: 0 } => new(0x02, 0x00, raw.B2, raw.B1),
        { B0: 0x0D, B1: not 0, B2: 0, B3: 0 } => new(0x02, 0x00, 0x00, raw.B1),
        _ => raw,
    };

    public static ButtonAction ToWire(ButtonAction action, Model model) => model.Spec.Family != Family.Nordic54 ? action : action switch
    {
        { B0: 0x02, B1: 0x00, B2: 0x00, B3: not 0 } => new(0x0D, action.B3, 0x00, 0x00),
        { B0: 0x02, B1: 0x00, B3: not 0 } => new(0x02, action.B3, action.B2, 0x00),
        _ => action,
    };

    /// <summary>A table must keep Left Click on a clickable button and cover every slot of the model once.</summary>
    public static void ValidateButtons(IReadOnlyList<ButtonMapping> table, Model model)
    {
        var slots = model.Buttons;
        if (table.Count != slots.Count || table.Select(m => m.Slot.Id).Distinct().Count() != slots.Count ||
            table.Any(m => slots.All(slot => slot.Id != m.Slot.Id)))
        {
            throw new DeviceException(DeviceError.Invalid, "button table");
        }
        if (!table.Any(m => m.Action.IsLeftClick && slots.First(s => s.Id == m.Slot.Id).Clickable))
        {
            throw new DeviceException(DeviceError.MissingLeftClick);
        }
    }

    public static string KeyCombo(KeyModifiers modifiers, byte key)
    {
        var parts = new[] { KeyModifiers.Ctrl, KeyModifiers.Shift, KeyModifiers.Alt, KeyModifiers.Win }
            .Where(m => modifiers.HasFlag(m)).Select(m => m.ToString()).ToList();
        if (key != 0)
        {
            parts.Add(KeyName(key));
        }
        return string.Join(" + ", parts);
    }

    public static string KeyName(byte code) =>
        Keys.FirstOrDefault(k => k.Code == code).Name ?? $"0x{code:X2}";

    private static (byte, string)[] BuildKeys()
    {
        var keys = new List<(byte, string)>();
        for (var i = 0; i < 26; i++) { keys.Add(((byte)(0x04 + i), ((char)('A' + i)).ToString())); }
        for (var i = 0; i < 10; i++) { keys.Add(((byte)(0x1E + i), ((i + 1) % 10).ToString(CultureInfo.InvariantCulture))); }
        keys.AddRange(new (byte, string)[] { (0x28, "Enter"), (0x29, "Esc"), (0x2A, "Backspace"), (0x2B, "Tab"), (0x2C, "Space"),
            (0x2D, "-"), (0x2E, "="), (0x2F, "["), (0x30, "]"), (0x31, "\\"), (0x33, ";"), (0x34, "'"),
            (0x35, "`"), (0x36, ","), (0x37, "."), (0x38, "/"), (0x39, "CapsLock") });
        for (var i = 0; i < 12; i++) { keys.Add(((byte)(0x3A + i), $"F{i + 1}")); }
        keys.AddRange(new (byte, string)[] { (0x46, "PrintScreen"), (0x47, "ScrollLock"), (0x48, "Pause"), (0x49, "Insert"), (0x4A, "Home"),
            (0x4B, "PageUp"), (0x4C, "Delete"), (0x4D, "End"), (0x4E, "PageDown"), (0x4F, "Right"), (0x50, "Left"),
            (0x51, "Down"), (0x52, "Up"), (0x54, "Num /"), (0x55, "Num *"), (0x56, "Num -"), (0x57, "Num +"), (0x58, "Num Enter") });
        for (var i = 0; i < 10; i++) { keys.Add(((byte)(0x59 + i), $"Num {(i + 1) % 10}")); }
        keys.Add((0x63, "Num ."));
        return keys.ToArray();
    }
}
