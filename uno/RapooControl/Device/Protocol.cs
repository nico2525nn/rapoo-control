using System.Buffers.Binary;
using System.Globalization;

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

public class DeviceException(DeviceError error, string? detail = null)
    : Exception(detail is null ? Describe(error) : $"{Describe(error)} ({detail})")
{
    public DeviceError Error { get; } = error;

    /// <summary>Japanese source text; LocalizationService translates it.</summary>
    public static string Describe(DeviceError error) => error switch
    {
        DeviceError.NotFound => "マウスが接続されていません。レシーバーまたは USB ケーブルを確認してください。",
        DeviceError.Asleep => "マウスがスリープ中です。マウスを動かして復帰させてください。",
        DeviceError.Busy => "別のアプリがマウスを使用中です。公式ソフトなどを終了してから再試行してください。",
        DeviceError.Permission => OperatingSystem.IsLinux()
            ? "hidraw へのアクセス権限がありません。「設定」の udev 設定を確認してください。"
            : "HID デバイスへのアクセス権限がありません。",
        DeviceError.Ambiguous => "同型のマウスが複数接続されています。1台だけ接続して再試行してください。",
        DeviceError.DeviceChanged => "接続先が変わりました。設定を再読み込みしてください。",
        DeviceError.ResultUnknown => "コマンドは送信されましたが、結果を確認できませんでした。設定を再読み込みしてください。",
        DeviceError.Partial => "設定の一部だけが書き込まれました。設定を再読み込みしてください。",
        DeviceError.Locked => "0-TX モード中です。変更するには「設定」で通常に戻してください。",
        DeviceError.Updating => "ファームウェア更新中です。",
        DeviceError.MissingLeftClick => "操作不能を防ぐため、少なくとも1つの物理ボタンに「左クリック」を残す必要があります。先に別のボタンへ左クリックを割り当ててください。",
        DeviceError.VerifyFailed => "設定の反映を確認できませんでした。設定を再読み込みしてください。",
        DeviceError.Invalid => "設定値が範囲外です。",
        DeviceError.Io => "デバイス通信エラー",
        DeviceError.Unsupported => "このマウスは認識できましたが、まだ設定の読み書きに対応していません。",
        _ => throw new ArgumentOutOfRangeException(nameof(error), error, null),
    };
}

/// <summary>A catalog mouse whose protocol is not implemented, or whose settings did not decode as expected.</summary>
public sealed class UnsupportedMouseException(Model model) : DeviceException(DeviceError.Unsupported, model.Name)
{
    public Model Model { get; } = model;
}

public enum Link
{
    Wired,
    Wireless,
}

/// <summary>Firmware-generation command set. Gen 1 stores debounce as a step, Gen 2 in milliseconds.</summary>
public sealed record Opcodes(int Gen, byte Dongle, byte Mouse, byte Read, byte Write, byte Battery, byte Reset, byte[] ResetMagic)
{
    public static readonly Opcodes GenA = new(1, 0xA3, 0xA3, 0xA4, 0xA5, 0xAA, 0xAD, [0x52, 0x3D]);
    public static readonly Opcodes GenB = new(2, 0xB1, 0xB3, 0xB4, 0xB5, 0xBA, 0xD0, []);

    public Opcodes Alternate() => Gen == 1 ? GenB : GenA;
}

/// <summary>The implementation class the official A HUB picks for a mouse; it decides the wire dialect.</summary>
public enum Family
{
    /// <summary>MouseForRealtek: the 4K / HSDM line. VT9 Pro 4K is verified on hardware.</summary>
    Realtek,

    /// <summary>MouseForNordic52: inherits every setting codec from the Realtek line; only firmware query and profiles differ.</summary>
    Nordic52,

    /// <summary>MouseForNordic54: the VT / MAX / V2 / MASTER line.</summary>
    Nordic54,

    Telink,
    NearLink,
    Wch,
    Cafe,
}

/// <summary>How much of the protocol is trusted for a mouse.</summary>
public enum Support
{
    /// <summary>Read and write checked on real hardware.</summary>
    Verified,

    /// <summary>Same implementation class as a verified mouse.</summary>
    Compatible,

    /// <summary>Decoded from the official software only; every write is still read back.</summary>
    Experimental,

    /// <summary>Recognised but never opened.</summary>
    Unsupported,
}

/// <summary>Values snap to <paramref name="Step"/>, and to <paramref name="CoarseStep"/> from <paramref name="CoarseFrom"/> up.</summary>
public sealed record DpiRange(int Min, int Max, int Step, int CoarseFrom = int.MaxValue, int CoarseStep = 0)
{
    public int Normalize(int dpi)
    {
        var step = dpi >= CoarseFrom ? CoarseStep : Step;
        return Math.Clamp((int)Math.Round(dpi / (double)step, MidpointRounding.AwayFromZero) * step, Min, Max);
    }

    public bool Contains(int dpi) => dpi >= Min && dpi <= Max;
}

/// <summary>One mouse from the official catalog. A zero PID means that link does not exist.</summary>
public sealed record MouseSpec(string Name, Family Family, ushort WiredPid, ushort WirelessPid, bool RevisionB, DpiRange Dpi, int MaxWiredHz, int MaxWirelessHz, int[] ButtonIds);

/// <summary>A catalog mouse on one link: what an attached PID resolves to.</summary>
public sealed record Model(MouseSpec Spec, Link Link)
{
    public string Name => "Rapoo " + Spec.Name + (Spec.RevisionB ? " (Rev B)" : "");

    public ushort ProductId => Link == Link.Wired ? Spec.WiredPid : Spec.WirelessPid;

    public Support Support => Spec.Family switch
    {
        Family.Realtek when Spec.Name == "VT9PRO 4K" && !Spec.RevisionB => Support.Verified,
        Family.Realtek => Support.Compatible,
        Family.Nordic52 or Family.Nordic54 => Support.Experimental,
        Family.Telink or Family.NearLink or Family.Wch or Family.Cafe => Support.Unsupported,
        _ => throw new ArgumentOutOfRangeException(nameof(Spec), Spec.Family, null),
    };

    /// <summary>The Nordic54 line frames commands as report 0x06 with 33-byte replies; everything else as 0xBA / 32.</summary>
    public byte ReportId => Spec.Family == Family.Nordic54 ? (byte)0x06 : Protocol.ReportId;

    public int PacketLength => Spec.Family == Family.Nordic54 ? 33 : Protocol.PacketLength;

    public DebounceCodec Debounce(Opcodes ops) =>
        Spec.Family == Family.Nordic54 ? DebounceCodec.Nordic54Steps : ops.Gen == 1 ? DebounceCodec.HalfMsSteps : DebounceCodec.MsPlusTwo;

    /// <summary>Lift-off level 0 in millimetres; levels step by 0.1 mm.</summary>
    public double LiftOffBaseMm => Spec.Family == Family.Nordic54 && IsNordic54Max(Spec.Name) ? 0.7 : 1.0;

    internal static bool IsNordic54Max(string name) =>
        name.Contains("MAX", StringComparison.Ordinal) || name.Contains("Air", StringComparison.Ordinal) ||
        name.Contains("V2", StringComparison.Ordinal) || name.Contains("ACE", StringComparison.Ordinal);

    /// <summary>A-HUB-era firmware (revision B, Nordic) speaks the 0xBx set; the first Realtek revision 0xAx. Either falls back.</summary>
    public Opcodes Opcodes => Spec.Family == Family.Realtek && !Spec.RevisionB ? Opcodes.GenA : Opcodes.GenB;

    public int MaxRateHz => Link == Link.Wired ? Spec.MaxWiredHz : Spec.MaxWirelessHz;

    public IReadOnlyList<int> PollingRates => Protocol.PollingRates.Where(hz => hz <= MaxRateHz).ToArray();

    /// <summary>The Nordic54 wheel encoding (0x0B/0x0C with a direction byte) is not decoded, so its wheel slots are left alone.</summary>
    public IReadOnlyList<ButtonSlot> Buttons => Protocol.Buttons
        .Where(slot => Spec.ButtonIds.Contains(slot.Id) && !(Spec.Family == Family.Nordic54 && slot.Id is 11 or 12)).ToArray();

    public byte Target => Link == Link.Wired ? (byte)0xFF : (byte)0xA5;

    public TimeSpan StepDelay => TimeSpan.FromMilliseconds(Link == Link.Wired ? 5 : 35);

    /// <summary>The most trusted mouse wins when several are attached; then wired over a dongle.</summary>
    public int Priority => (Support.Unsupported - Support) * 10 + (Link == Link.Wired ? 2 : 1);

    /// <summary>
    /// Notification collection hints: the Gen-A firmware reports on COL06 (10 bytes), Gen-B on COL05 (7 bytes).
    /// Nordic54's 0x07 status report is 18 bytes and its collection is unknown, so the longest one is preferred.
    /// </summary>
    public (string Collection, int Length) ReportHint => Spec.Family == Family.Nordic54 ? (string.Empty, 18)
        : Opcodes.Gen == 1 ? ("col06", 10) : ("col05", 7);

    /// <summary>Zero marks a missing link in the catalog, so it never matches.</summary>
    public static Model? Find(ushort productId) => productId == 0 ? null :
        Catalog.Mice.Where(m => m.WiredPid == productId).Select(m => new Model(m, Link.Wired))
            .Concat(Catalog.Mice.Where(m => m.WirelessPid == productId).Select(m => new Model(m, Link.Wireless)))
            .FirstOrDefault();

    /// <summary>The mouse the simulator and the tests stand in for.</summary>
    public static Model Reference(Link link) => Find(link == Link.Wired ? (ushort)0x4411 : (ushort)0x1211)!;
}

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

    public string LabelJa => Type switch
    {
        "keyboard" => Protocol.KeyCombo(Modifiers, Key),
        "disabled" => "無効",
        "unknown" when B0 == 0x05 => $"オンボードマクロ #{B2 + 1}",
        "unknown" => $"カスタム ({B0:X2} {B1:X2} {B2:X2} {B3:X2})",
        _ => Fixed!.Ja,
    };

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

public sealed record ButtonSlot(int Id, string NameJa, string NameEn, ushort Address, string DefaultType, bool Clickable);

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

/// <summary>What a write should change; null fields are left alone.</summary>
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

    /// <summary>Throws before any I/O so an invalid request is never half applied.</summary>
    public void Validate(Model model, Opcodes ops)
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

/// <summary>Pure frame builders, decoders, and the static catalog of the VT9 Pro 4K vendor protocol.</summary>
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
    public static readonly (byte Raw, string Label)[] DebounceSteps =
        [(0x01, "0.5 ms"), (0x02, "1 ms"), (0x04, "2 ms"), (0x08, "4 ms"), (0x10, "8 ms"), (0x18, "12 ms"), (0x20, "16 ms")];

    public sealed record ActionInfo(string Type, ButtonAction Raw, string Ja, string En);

    public static readonly ActionInfo[] Actions =
    [
        new("left_click", new(0x03, 0x00, 0x01, 0x00), "マウス · 左クリック", "Mouse · Left Click"),
        new("right_click", new(0x03, 0x00, 0x02, 0x00), "マウス · 右クリック", "Mouse · Right Click"),
        new("middle_click", new(0x03, 0x00, 0x04, 0x00), "マウス · ミドルクリック", "Mouse · Middle Click"),
        new("forward", new(0x03, 0x00, 0x10, 0x00), "マウス · 進む", "Mouse · Forward"),
        new("back", new(0x03, 0x00, 0x08, 0x00), "マウス · 戻る", "Mouse · Back"),
        new("wheel_default", new(0xFF, 0xFF, 0xFF, 0xFF), "マウス · 標準スクロール", "Mouse · Standard scroll"),
        new("fire_triple", new(0x03, 0x00, 0x01, 0x01), "マウス · 左クリック 3 連射", "Mouse · Triple left click"),
        new("dpi_plus", new(0x08, 0x00, 0x05, 0x00), "DPI · 段階を上げる", "DPI · Raise stage"),
        new("dpi_minus", new(0x08, 0x00, 0x06, 0x00), "DPI · 段階を下げる", "DPI · Lower stage"),
        new("dpi_cycle", new(0x08, 0x00, 0x03, 0x00), "DPI · ループ切替", "DPI · Cycle"),
        new("sniper_dpi", new(0x09, 0x00, 0x01, 0x00), "DPI · 押下中は低 DPI", "DPI · Low DPI while held"),
        new("profile_switch", new(0x09, 0x00, 0x03, 0x00), "本体 · オンボード設定切替", "Hardware · Onboard profile switch"),
        new("polling_switch", new(0x0A, 0x00, 0x01, 0x00), "本体 · ポーリングレート切替", "Hardware · Polling rate switch"),
        new("receiver_switch", new(0x0A, 0x00, 0x00, 0x00), "本体 · レシーバー切替", "Hardware · Receiver switch"),
        new("media_play_pause", new(0x04, 0x00, 0x00, 0xCD), "メディア · 再生 / 一時停止", "Media · Play / Pause"),
        new("media_stop", new(0x04, 0x00, 0x00, 0xB7), "メディア · 停止", "Media · Stop"),
        new("media_prev", new(0x04, 0x00, 0x00, 0xB6), "メディア · 前の曲", "Media · Previous track"),
        new("media_next", new(0x04, 0x00, 0x00, 0xB5), "メディア · 次の曲", "Media · Next track"),
        new("media_vol_up", new(0x04, 0x00, 0x00, 0xE9), "メディア · 音量アップ", "Media · Volume up"),
        new("media_vol_down", new(0x04, 0x00, 0x00, 0xEA), "メディア · 音量ダウン", "Media · Volume down"),
        new("media_mute", new(0x04, 0x00, 0x00, 0xE2), "メディア · ミュート", "Media · Mute"),
        new("media_player", new(0x04, 0x00, 0x01, 0x83), "アプリ · メディアプレーヤー", "App · Media player"),
        new("app_mail", new(0x04, 0x00, 0x01, 0x8A), "アプリ · メール", "App · Mail"),
        new("app_calculator", new(0x04, 0x00, 0x01, 0x92), "アプリ · 電卓", "App · Calculator"),
        new("app_explorer", new(0x04, 0x00, 0x01, 0x94), "アプリ · エクスプローラー", "App · File Explorer"),
        new("disabled", new(0x07, 0x00, 0x00, 0x00), "無効", "Disabled"),
    ];

    /// <summary>Physical buttons in UI order; ids match the official layout file.</summary>
    public static readonly ButtonSlot[] Buttons =
    [
        new(0, "左クリック", "Left Click", 0x0600, "left_click", true),
        new(1, "右クリック", "Right Click", 0x0608, "right_click", true),
        new(2, "ミドルボタン (ホイール押込)", "Middle Click", 0x0604, "middle_click", true),
        new(7, "進む (サイド前)", "Forward", 0x0614, "forward", true),
        new(8, "戻る (サイド後)", "Back", 0x0618, "back", true),
        new(5, "DPI + ボタン", "DPI+", 0x060C, "dpi_plus", true),
        new(6, "DPI - ボタン", "DPI-", 0x0610, "dpi_minus", true),
        new(11, "ホイール上スクロール", "Scroll Up", 0x0624, "wheel_default", false),
        new(12, "ホイール下スクロール", "Scroll Down", 0x0628, "wheel_default", false),
        new(13, "底面 DIY ボタン", "Bottom DIY Button", 0x0634, "receiver_switch", true),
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

    public static string ParseFirmware(ReadOnlySpan<byte> resp)
    {
        static bool Bcd(byte b) => b >> 4 <= 9 && (b & 0x0F) <= 9;
        static int FromBcd(byte b) => (b >> 4) * 10 + (b & 0x0F);
        var raw = resp[2] > 0 && resp[3] == 0 && resp[4] == 0 && Bcd(resp[1]) && Bcd(resp[2])
            ? (uint)(FromBcd(resp[2]) * 100 + FromBcd(resp[1]))
            : BinaryPrimitives.ReadUInt32LittleEndian(resp[1..]);
        return raw == 0 ? "unknown" : $"{raw / 100}.{raw % 100:D2}";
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

    /// <summary>The values the debounce pickers offer, with their labels.</summary>
    public static IReadOnlyList<(int Value, string Label)> DebounceChoices(DebounceCodec codec) => codec switch
    {
        DebounceCodec.HalfMsSteps => DebounceSteps.Select((step, index) => (index, step.Label)).ToArray(),
        DebounceCodec.MsPlusTwo => Enumerable.Range(0, 33).Select(ms => (ms, $"{ms} ms")).ToArray(),
        DebounceCodec.Nordic54Steps => Nordic54DebounceSteps.Select((raw, index) => (index, $"{raw} ms")).ToArray(),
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
        Put(Sensor + 3, (d.Ripple, d.LinearCorrection) != (c.Ripple, c.LinearCorrection), () => (1 - Bit(d.Ripple)) | (2 - 2 * Bit(d.LinearCorrection)));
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
        return parts.Count == 0 ? "キー入力なし" : string.Join(" + ", parts);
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
