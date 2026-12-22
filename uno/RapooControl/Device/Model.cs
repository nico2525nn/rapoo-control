namespace RapooControl.Device;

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

    /// <summary>A-HUB-era firmware (revision B, Nordic) speaks the 0xBx set; the first Realtek revision 0xAx. A Realtek mouse that rejects its set is retried with the other.</summary>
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
