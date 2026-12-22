using System.Buffers.Binary;
using RapooControl.Device;
using RapooControl.Localization;

namespace RapooControl.Tests;

internal static class ChangesSyntax
{
    public static Task<Snapshot> ApplyAsync(this DeviceService service, long generation, int? PollingRateHz = null,
        DpiConfig? Dpi = null, SensorConfig? Sensor = null, IReadOnlyList<ButtonMapping>? Buttons = null) =>
        service.ApplyAsync(generation, new Changes(PollingRateHz, Dpi, Sensor, Buttons));
}

[TestFixture]
public sealed class ProtocolTests
{
    private static readonly Model Wireless = Model.Reference(Link.Wireless);

    // Read-only dump of the user's VT9 Pro 4K (0x1211) on RTX5050.
    private static readonly byte[] LiveLod = [0x02, 0x00, 0x01, 0x00];
    private static readonly byte[] LiveSensor = [0x08, 0x08, 0x0A, 0x03, 0x00, 0x00, 0x01, 0x00];
    private static readonly byte[] LiveButtons =
    [
        0x03, 0x00, 0x01, 0x00, 0x03, 0x00, 0x04, 0x00, 0x03, 0x00, 0x02, 0x00, 0x07, 0x00, 0x00, 0x00,
        0x07, 0x00, 0x00, 0x00, 0x03, 0x00, 0x10, 0x00, 0x03, 0x00, 0x08, 0x00, 0x07, 0x00, 0x08, 0x00,
        0x07, 0x00, 0x08, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0x07, 0x00, 0x00, 0x00,
    ];

    private static byte[] Image(byte[] lod, byte[] sensor)
    {
        var image = new byte[Protocol.ImageLength];
        new byte[] { 0x01, 0x00, 0x01, 0xFF }.CopyTo(image, 0x00);
        lod.CopyTo(image, 0x04);
        sensor.CopyTo(image, 0x40);
        for (var i = 0; i < 7; i++)
        {
            var dpi = (ushort)(i < 4 ? 400 * (i + 1) : 0xFFFF);
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x08 + i * 2), dpi);
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x48 + i * 2), dpi);
        }
        (image[0x08 + 14], image[0x48 + 14], image[0x18]) = (3, 3, 1);
        return image;
    }

    [Test]
    public void LiveDump_Decodes()
    {
        var (rate, dpi, sensor) = Protocol.DecodeSettings(Image(LiveLod, LiveSensor), Wireless, Opcodes.GenA);
        Assert.Multiple(() =>
        {
            Assert.That(rate, Is.EqualTo(1000));
            Assert.That((dpi.StageCount, dpi.CurrentStage, dpi.Stages[5]), Is.EqualTo((4, 2, new DpiStage(6, 800, 800))));
            Assert.That(sensor, Is.EqualTo(new SensorConfig(1, false, 3, 3, 10, false, false, 0, false, true)));
        });
        var types = Protocol.DecodeButtons(LiveButtons, Wireless).ToDictionary(m => m.Slot.Id, m => m.Action.Type);
        Assert.That(types, Is.EquivalentTo(new Dictionary<int, string>
        {
            [0] = "left_click", [1] = "right_click", [2] = "middle_click", [5] = "disabled", [6] = "disabled",
            [7] = "forward", [8] = "back", [11] = "wheel_default", [12] = "wheel_default", [13] = "disabled",
        }));
    }

    [Test]
    public void Encode_RewritesOnlyChangedFieldsAndKeepsSentinels()
    {
        var sensorBytes = (byte[])LiveSensor.Clone();
        sensorBytes[7] = 0x5A; // unknown vendor byte
        var image = Image(LiveLod, sensorBytes);
        var (_, dpi, sensor) = Protocol.DecodeSettings(image, Wireless, Opcodes.GenA);
        var model = Wireless;

        var next = Protocol.EncodeSettings(image, new Changes(Sensor: sensor with { SleepMinutes = 30, Ripple = true }), model, Opcodes.GenA);
        Assert.That(next[0x40..0x48], Is.EqualTo(new byte[] { 0x08, 0x08, 30, 0x02, 0x00, 0x00, 0x01, 0x5A }));
        Assert.That(next.Where((b, i) => i is < 0x40 or >= 0x48), Is.EqualTo(image.Where((b, i) => i is < 0x40 or >= 0x48)));

        var desired = dpi with { Stages = dpi.Stages.Select(s => s.Index == 1 ? s with { X = 1234 } : s).ToArray() };
        next = Protocol.EncodeSettings(image, new Changes(Dpi: desired), model, Opcodes.GenA);
        Assert.Multiple(() =>
        {
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(next.AsSpan(0x08)), Is.EqualTo(1250));
            Assert.That(next[0x10..0x16], Is.All.EqualTo(0xFF), "hidden sentinel slots must survive");
            Assert.That(next[0x50..0x56], Is.All.EqualTo(0xFF));
            Assert.That(Protocol.DecodeSettings(next, Wireless, Opcodes.GenA).Dpi, Is.EqualTo(desired.Normalized(Wireless.Spec.Dpi)));
        });

        Assert.Multiple(() =>
        {
            Assert.That(() => Protocol.EncodeSettings(image, new Changes(Sensor: sensor with { SleepMinutes = 0 }), model, Opcodes.GenA),
                Throws.TypeOf<DeviceException>().With.Property(nameof(DeviceException.Error)).EqualTo(DeviceError.Invalid));
            Assert.That(() => Protocol.EncodeSettings(image, new Changes(Sensor: sensor with { PressDebounce = 7 }), model, Opcodes.GenA), Throws.TypeOf<DeviceException>());
            Assert.That(() => new Changes(PollingRateHz: 4000).Validate(Model.Reference(Link.Wired)), Throws.TypeOf<DeviceException>(), "wired tops out at 1000 Hz");
            Assert.That(Protocol.EncodeDebounce(32, DebounceCodec.MsPlusTwo), Is.EqualTo(34));
        });
    }

    [Test]
    public void SensorFlags_KeepTheBitsNobodyHasDecoded()
    {
        var sensorBytes = (byte[])LiveSensor.Clone();
        sensorBytes[3] = 0xA3;
        var image = Image(LiveLod, sensorBytes);
        var sensor = Protocol.DecodeSettings(image, Wireless, Opcodes.GenA).Sensor;
        var next = Protocol.EncodeSettings(image, new Changes(Sensor: sensor with { LinearCorrection = true }), Wireless, Opcodes.GenA);
        Assert.That(next[0x43], Is.EqualTo(0xA1), "only the linear correction bit moves");
    }

    [Test]
    public void Firmware_ZeroMeansUnknown() => Assert.Multiple(() =>
    {
        Assert.That(Protocol.ParseFirmware([0x01, 125, 0, 0, 0]), Is.EqualTo("1.25"));
        Assert.That(Protocol.ParseFirmware([0x01, 0, 0, 0, 0]), Is.Null);
    });

    [Test]
    public void EnablingAStage_WritesItsValueEvenIfTheSlotWasUnset()
    {
        var image = Image(LiveLod, LiveSensor);
        var (_, dpi, _) = Protocol.DecodeSettings(image, Wireless, Opcodes.GenA);
        var next = Protocol.EncodeSettings(image, new Changes(Dpi: dpi with { StageCount = 5 }), Wireless, Opcodes.GenA);
        Assert.Multiple(() =>
        {
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(next.AsSpan(0x08 + 8)), Is.EqualTo(800), "slot 5 was 0xFFFF");
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(next.AsSpan(0x48 + 8)), Is.EqualTo(800));
            Assert.That(next[0x12..0x16], Is.All.EqualTo(0xFF), "slots 6 and 7 stay inactive and untouched");
        });
    }

    [Test]
    public void SensorBasis_SendsOnlyTheUsersEditsAndIgnoresOddValuesElsewhere()
    {
        var sensorBytes = (byte[])LiveSensor.Clone();
        sensorBytes[2] = 0; // sleep 0: out of range, but not ours to fix
        var image = Image(LiveLod, sensorBytes);
        var (_, _, onMouse) = Protocol.DecodeSettings(image, Wireless, Opcodes.GenA);
        var pageLoaded = onMouse with { GlassMode = true }; // changed elsewhere after the page loaded... then reverted on the mouse
        var next = Protocol.EncodeSettings(image, new Changes(Sensor: pageLoaded with { AngleDeg = 7 }, SensorBasis: pageLoaded), Wireless, Opcodes.GenA);
        var written = Protocol.DecodeSettings(next, Wireless, Opcodes.GenA).Sensor;
        Assert.That(written, Is.EqualTo(onMouse with { AngleDeg = 7 }));
    }

    [Test]
    public void ButtonActions_RoundTripAndGuardLeftClick()
    {
        var shortcut = ButtonAction.Keyboard(KeyModifiers.Ctrl | KeyModifiers.Shift, 0x15);
        Assert.Multiple(() =>
        {
            Assert.That(shortcut.ToArray(), Is.EqualTo(new byte[] { 0x02, 0x00, 0x03, 0x15 }));
            Assert.That(Protocol.KeyCombo(shortcut.Modifiers, shortcut.Key), Is.EqualTo("Ctrl + Shift + R"));
            Assert.That(Protocol.Actions.Select(a => a.Raw.Type), Is.EqualTo(Protocol.Actions.Select(a => a.Type)));
        });
        var noLeft = Protocol.DefaultButtons(Wireless).Select(m => m.Action.IsLeftClick ? m with { Action = ButtonAction.Of("back") } : m).ToArray();
        Assert.That(() => Protocol.ValidateButtons(noLeft, Wireless),
            Throws.TypeOf<DeviceException>().With.Property(nameof(DeviceException.Error)).EqualTo(DeviceError.MissingLeftClick));
        var leftOnWheel = noLeft.Select(m => m.Slot.Id == 11 ? m with { Action = ButtonAction.Of("left_click") } : m).ToArray();
        Assert.That(() => Protocol.ValidateButtons(leftOnWheel, Wireless), Throws.TypeOf<DeviceException>(), "a wheel is not clickable");
    }

    [Test]
    public void Catalog_ResolvesEveryPidOnceAndKeepsVerifiedLimits()
    {
        var pids = Catalog.Mice.SelectMany(m => new[] { m.WiredPid, m.WirelessPid }).Where(pid => pid != 0).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(pids, Is.Unique, "a PID must name one mouse");
            Assert.That(Catalog.Mice.All(m => m.ButtonIds.All(id => Protocol.Buttons.Any(s => s.Id == id))), "every button id has a known slot");
            Assert.That(Catalog.Mice.All(m => m.ButtonIds.Contains(0)), "every mouse keeps a left button");
            Assert.That(Model.Find(0x4411) is { Support: Support.Verified, Link: Link.Wired, MaxRateHz: 1000 });
            Assert.That(Model.Find(0x1227) is { Support: Support.Compatible, Opcodes.Gen: 2, Spec.RevisionB: true });
            Assert.That(Model.Find(0x4444)!.Spec.Dpi, Is.EqualTo(new DpiRange(10, 45000, 10, 10050, 50)));
            Assert.That(Model.Find(0x0000), Is.Null, "zero marks a missing link");
            Assert.That(Model.Find(0x4411)!.Priority, Is.GreaterThan(Model.Find(0x4612)!.Priority), "a verified dongle beats an experimental cable");
            Assert.That(Model.Find(0x1870)?.Support, Is.EqualTo(Support.Unsupported), "Telink office mice are only recognised");
            Assert.That(Model.Find(0x0001), Is.Null);
        });
    }

    [Test]
    public void Model_LimitsButtonsAndDpiPerMouse()
    {
        var vt3pro = Model.Find(0x4415)!; // VT3PRO HSDM: no DPI- button
        var defaults = Protocol.DefaultButtons(vt3pro);
        Assert.Multiple(() =>
        {
            Assert.That(defaults.Select(m => m.Slot.Id), Is.EqualTo(new[] { 0, 1, 2, 7, 8, 5, 11, 12, 13 }));
            Assert.That(() => Protocol.ValidateButtons(Protocol.DefaultButtons(Wireless), vt3pro), Throws.TypeOf<DeviceException>());
            Assert.That(new DpiRange(10, 45000, 10).Normalize(44_997), Is.EqualTo(45000));
            Assert.That(new DpiRange(50, 26000, 50).Normalize(30_000), Is.EqualTo(26000));
        });
    }

    [Test]
    public void Nordic54_UsesItsOwnFramingKeysDebounceAndDpi()
    {
        var vt9max = Model.Find(0x4B08)!; // VT9 MAX V2
        var vt3 = Model.Find(0x4612)!; // VT3
        var frame = Protocol.Command(vt3, Opcodes.GenB.Read, Protocol.MemoryArgs(0x0880, 4));
        var ctrlC = ButtonAction.Keyboard(KeyModifiers.Ctrl, 0x06);
        var plainA = ButtonAction.Keyboard(KeyModifiers.None, 0x04);
        Assert.Multiple(() =>
        {
            Assert.That((frame.Length, frame[0], frame[1], frame[2]), Is.EqualTo((33, (byte)0x06, (byte)0xFF, (byte)0xB4)));
            Assert.That(Protocol.ToWire(ctrlC, vt3).ToArray(), Is.EqualTo(new byte[] { 0x02, 0x06, 0x01, 0x00 }));
            Assert.That(Protocol.ToWire(plainA, vt3).ToArray(), Is.EqualTo(new byte[] { 0x0D, 0x04, 0x00, 0x00 }));
            Assert.That(Protocol.FromWire(Protocol.ToWire(ctrlC, vt3), vt3), Is.EqualTo(ctrlC));
            Assert.That(Protocol.FromWire(Protocol.ToWire(plainA, vt3), vt3), Is.EqualTo(plainA));
            Assert.That(Protocol.ToWire(ctrlC, Wireless), Is.EqualTo(ctrlC), "Realtek keeps the canonical form");
            Assert.That(vt3.Buttons.Select(b => b.Id), Has.None.AnyOf(11, 12), "the Nordic54 wheel encoding is not decoded");
            Assert.That(Protocol.EncodeDebounce(3, vt3.Debounce(Opcodes.GenB)), Is.EqualTo(8));
            Assert.That(Protocol.DecodeDebounce(16, vt3.Debounce(Opcodes.GenB)), Is.EqualTo(4));
            Assert.That(vt9max.Spec.Dpi, Is.EqualTo(new DpiRange(10, 60000, 1)));
            Assert.That(Model.Find(0x4620)!.Spec.Dpi.Normalize(12_030), Is.EqualTo(12_050), "VT0 MAX: 50 steps above 10050");
            Assert.That(vt3.Spec.Dpi, Is.EqualTo(new DpiRange(50, 26000, 50)));
            Assert.That(vt9max.LiftOffBaseMm, Is.EqualTo(0.7));
        });

        var image = new byte[Protocol.ImageLength];
        image[0] = image[2] = 0x02;
        var next = Protocol.EncodeSettings(image, new Changes(PollingRateHz: 1000), Model.Find(0x4612)!, Opcodes.GenB);
        Assert.That(next[..4], Is.EqualTo(new byte[] { 0x01, 0x00, 0x02, 0x00 }), "Nordic54 writes the rate to byte 0 only");
    }

    [Test]
    public void Plausibility_RejectsPlaceholderImages()
    {
        var vt3 = Model.Find(0x4612)!;
        var live = Image(LiveLod, LiveSensor);
        var zeros = (byte[])live.Clone();
        Array.Clear(zeros, 0x08, 16);
        Array.Clear(zeros, 0x48, 16);
        var badY = (byte[])live.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(badY.AsSpan(0x48), 0xFFFF);
        var table = new byte[Protocol.ButtonTableLength];
        foreach (var slot in vt3.Buttons)
        {
            ButtonAction.Of(slot.DefaultType).ToArray().CopyTo(table, slot.Address - Protocol.AddrButtons);
        }
        Assert.Multiple(() =>
        {
            Assert.That(Protocol.IsPlausible(live, vt3), Is.True);
            Assert.That(Protocol.IsPlausible(zeros, vt3), Is.False, "all-zero DPI");
            Assert.That(Protocol.IsPlausible(badY, vt3), Is.False, "unset Y on an active stage");
            Assert.That(Protocol.IsPlausibleButtons(table, vt3), Is.True);
            table[0] = 0x42;
            Assert.That(Protocol.IsPlausibleButtons(table, vt3), Is.False, "unknown action type");
        });
    }

    [Test]
    public void Endpoint_PrefersALongReportCollectionForNordic54()
    {
        HidInfo Info(string path, ushort usage, int input) => new(path, 0x4612, usage, input, 33, "n");
        var match = Endpoint.Match([Info("cmd", 0x0E, 33), Info("col05", 0x02, 7), Info("col07", 0x02, 18)], out _).Single();
        Assert.That(match.Report?.Path, Is.EqualTo("col07"), "the 0x07 status report needs 18 bytes");
    }

    [Test]
    public void Notifications_Parse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Notification.Parse([0xBB, 0, 0, 1, 0, 2, 95, 0], Family.Realtek), Is.EqualTo(new Notification.BatteryChanged(new Battery(95, true))));
            Assert.That(Notification.Parse([0xBB, 0, 0, 0, 0, 0, 0, 0], Family.Realtek), Is.EqualTo(new Notification.BatteryChanged(null)));
            Assert.That(Notification.Parse([0x06, 1, 2], Family.Realtek), Is.TypeOf<Notification.Wake>());
            Assert.That(Notification.Parse([0xBD, 0x02, 0], Family.Realtek), Is.Null);
            Assert.That(Notification.Parse([0x07, 0, 0, 0, 0, 0, 0, 1, 64, 0], Family.Realtek), Is.Null, "0x07 is Nordic54's status report only");
            Assert.That(Notification.Parse([0x07, 0, 0, 0, 0, 0, 0, 2, 64, 0], Family.Nordic54), Is.EqualTo(new Notification.BatteryChanged(new Battery(64, true))));
            Assert.That(Notification.Parse([0x06, 1, 2], Family.Nordic54), Is.Null, "0x06 is Nordic54's command report");
        });
    }

    [Test]
    public void Endpoints_PreferWiredAndRejectIndistinguishableMice()
    {
        HidInfo Info(string path, ushort pid, ushort usage, string physical = "") => new(path, pid, usage, 10, 32, physical);
        var endpoints = Endpoint.Match(
        [
            Info("dongle-col04", 0x1211, 0x0E, "a"), Info("dongle-col05", 0x1211, 0x02, "a"), Info("dongle-col06", 0x1211, 0x02, "a"),
            Info("wired-col04", 0x4411, 0x0E, "b"),
        ], out var ambiguous);
        Assert.Multiple(() =>
        {
            Assert.That(ambiguous, Is.False);
            Assert.That(endpoints.Select(e => e.Command.Path), Is.EqualTo(new[] { "wired-col04", "dongle-col04" }));
            Assert.That(endpoints[1].Report?.Path, Is.EqualTo("dongle-col06"));
        });
        Assert.That(Endpoint.Match([Info("one", 0x1211, 0x0E), Info("two", 0x1211, 0x0E)], out ambiguous), Is.Empty);
        Assert.That(ambiguous, Is.True);
    }
}

[TestFixture]
public sealed class DeviceServiceTests
{
    private string _dir = string.Empty;

    [SetUp]
    public void SetUp() => _dir = Directory.CreateTempSubdirectory("rapoo-test").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, recursive: true);

    private DeviceService Start(VirtualMouse mouse) => new(_dir, mouse);

    private static async Task<Snapshot> Connected(DeviceService service)
    {
        for (var i = 0; i < 100 && service.State.Connection is not Connection.Connected { Battery: not null }; i++)
        {
            await Task.Delay(20);
        }
        return await service.ReadAsync();
    }

    [Test]
    public async Task UnverifiedMouse_WithUndecodableSettings_IsClosedAndNeverWritten()
    {
        var mouse = new VirtualMouse(0x4612); // VT3 (Nordic54, experimental)
        mouse.Memory[0x0880] = 0x33; // no polling code: the layout does not fit
        var opcodes = new List<byte>();
        mouse.OnCommand = frame => { lock (opcodes) { opcodes.Add(frame[2]); } return true; };
        using var service = Start(mouse);
        for (var i = 0; i < 100 && service.State.Connection is not Connection.Unsupported; i++)
        {
            await Task.Delay(20);
        }
        Assert.That(service.State.Connection, Is.EqualTo(new Connection.Unsupported(Model.Find(0x4612)!)));
        var refused = Assert.CatchAsync<DeviceException>(() => service.ApplyAsync(1, PollingRateHz: 500));
        await Task.Delay(100);
        lock (opcodes)
        {
            Assert.Multiple(() =>
            {
                Assert.That(refused!.Error, Is.Not.EqualTo(DeviceError.VerifyFailed));
                Assert.That(opcodes, Has.None.AnyOf((byte)0xA5, (byte)0xB5, (byte)0xAD, (byte)0xD0), "nothing was written");
                Assert.That(opcodes, Has.None.AnyOf((byte)0xA4, (byte)0xAA), "a Gen-B Nordic mouse is never asked in Gen-A");
                Assert.That(opcodes.Count(op => op == 0xB4), Is.LessThan(10), "a rejected mouse is not re-read on every probe");
            });
        }
    }

    [Test]
    public async Task UnverifiedMouse_ThatNeverAnswers_IsRejectedAfterThreeTries()
    {
        var mouse = new VirtualMouse(0x4612) { OnCommand = _ => false }; // every reply is all zeros
        using var service = Start(mouse);
        for (var i = 0; i < 400 && service.State.Connection is not Connection.Unsupported; i++)
        {
            await Task.Delay(50);
        }
        Assert.That(service.State.Connection, Is.TypeOf<Connection.Unsupported>(), "silence is not our dialect");
    }

    [Test]
    public async Task FactoryReset_BeforeTheFirstRead_ReadsFirstInsteadOfBanning()
    {
        var mouse = new VirtualMouse(0x4612) { Asleep = true };
        using var service = Start(mouse);
        for (var i = 0; i < 100 && service.State.Connection is not Connection.Connected { Asleep: true }; i++)
        {
            await Task.Delay(20);
        }
        mouse.Asleep = false;
        var generation = ((Connection.Connected)service.State.Connection).Generation;
        var after = await service.FactoryResetAsync(generation);
        Assert.Multiple(() =>
        {
            Assert.That(after.Model.ProductId, Is.EqualTo(0x4612));
            Assert.That(service.State.Connection, Is.TypeOf<Connection.Connected>(), "a healthy mouse is not banned");
        });
    }

    [Test]
    public async Task Rejection_SurvivesADemoRoundTrip()
    {
        var mouse = new VirtualMouse(0x4612);
        mouse.Memory[0x0880] = 0x33;
        var reads = 0;
        mouse.OnCommand = frame => { if (frame[2] == 0xB4) { Interlocked.Increment(ref reads); } return true; };
        using var service = Start(mouse);
        for (var i = 0; i < 100 && service.State.Connection is not Connection.Unsupported; i++)
        {
            await Task.Delay(20);
        }
        var before = reads;
        await service.SetDemoAsync(true);
        await service.SetDemoAsync(false);
        Assert.Multiple(() =>
        {
            Assert.That(reads, Is.EqualTo(before), "the rejected mouse is not read again");
            Assert.That(service.State.Connection, Is.TypeOf<Connection.Unsupported>());
        });
    }

    [Test]
    public async Task Demo_EndsWithoutAMouseAndRestoresZeroTx()
    {
        var mouse = new VirtualMouse { Present = false };
        var sent = 0;
        mouse.OnCommand = _ => { Interlocked.Increment(ref sent); return true; };
        using var service = Start(mouse);
        await service.SetDemoAsync(true);
        await service.SetDemoAsync(false);
        Assert.That(service.State, Is.EqualTo(new DeviceState(new Connection.Searching(null), PollingMode.Normal, false)), "no mouse is not a failure");

        await service.SetModeAsync(PollingMode.Passive);
        mouse.Present = true;
        await service.SetDemoAsync(true);
        Assert.That(service.State.Mode, Is.EqualTo(PollingMode.Normal), "the demo itself is not locked");
        await service.SetDemoAsync(false);
        Assert.Multiple(() =>
        {
            Assert.That(service.State.Mode, Is.EqualTo(PollingMode.Passive));
            Assert.That(sent, Is.Zero, "nothing is sent to the real mouse on the way back");
        });
    }

    [Test]
    public async Task ModeThatCannotBeSaved_IsReportedButInEffect()
    {
        var mouse = new VirtualMouse();
        using var service = Start(mouse);
        await Connected(service);
        await service.SetModeAsync(PollingMode.Passive);
        File.Delete(Path.Combine(_dir, "bridge-prefs.json"));
        Directory.CreateDirectory(Path.Combine(_dir, "bridge-prefs.json", "blocker"));
        Assert.CatchAsync<Exception>(() => service.SetModeAsync(PollingMode.Normal));
        var snapshot = await service.ReadAsync();
        Assert.That((service.State.Mode, snapshot.PollingRateHz), Is.EqualTo((PollingMode.Normal, 1000)), "the command handle was reopened");
    }

    [Test]
    public async Task CallsAfterShutdown_AreCancelled()
    {
        var service = Start(new VirtualMouse());
        Assert.That(service.Stop(), Is.True);
        var read = service.ReadAsync();
        await Task.WhenAny(read);
        Assert.That(read.IsCanceled, Is.True);
    }

    [Test]
    public async Task ExperimentalMouse_WithPlausibleSettings_IsWritableAndVerified()
    {
        using var service = Start(new VirtualMouse(0x4612));
        var snapshot = await Connected(service);
        var after = await service.ApplyAsync(snapshot.Generation, PollingRateHz: 500, Sensor: snapshot.Sensor with { PressDebounce = 4 });
        Assert.Multiple(() =>
        {
            Assert.That(after.Model.Support, Is.EqualTo(Support.Experimental));
            Assert.That(after.PollingRateHz, Is.EqualTo(500));
            Assert.That(after.Sensor.PressDebounce, Is.EqualTo(4), "Nordic54 step 4 = raw 16");
        });
    }

    [Test]
    public async Task Presets_KeepDebounceWhenTheEncodingDiffers()
    {
        using var source = Start(new VirtualMouse());
        var saved = Preset.From(await Connected(source), "a", null, DateTimeOffset.UnixEpoch);
        var target = (await Connected(source)) with { Model = Model.Find(0x4612)!, Opcodes = Opcodes.GenB };
        var sensor = saved.ToSensor(target with { Sensor = target.Sensor with { PressDebounce = 6, ReleaseDebounce = 5 } });
        Assert.That((sensor.PressDebounce, sensor.ReleaseDebounce), Is.EqualTo((6, 5)), "Gen-A steps are not Nordic54 steps");
    }

    [Test]
    public async Task Presets_RejectBrokenFilesInsteadOfGuessing()
    {
        using var service = Start(new VirtualMouse());
        var snapshot = await Connected(service);
        var preset = Preset.From(snapshot, "a", null, DateTimeOffset.UnixEpoch);
        var target = snapshot with { Sensor = snapshot.Sensor with { PressDebounce = 6 } };
        Assert.That((preset with { DebounceCodec = "FutureCodec" }).ToSensor(target).PressDebounce, Is.EqualTo(6), "an unknown encoding means nothing here");
        var wild = preset with { Buttons = [new Preset.ButtonJson(new Preset.SlotJson(0), new Preset.ActionJson([3, 0, 257, 0]))] };
        Assert.That(() => wild.ToButtons(snapshot), Throws.TypeOf<DeviceException>(), "257 is not a byte");

        var path = Path.Combine(_dir, "presets.json");
        File.WriteAllText(path, """[{"id":"x","name":"no dpi"}]""");
        Assert.ThrowsAsync<LocalizedException>(() => service.ApplyPresetAsync(snapshot.Generation, "x"));
        File.WriteAllText(path, "[{ broken");
        Assert.ThrowsAsync<LocalizedException>(service.ListPresetsAsync);
        Assert.ThrowsAsync<LocalizedException>(() => service.SavePresetAsync("b", null));
        Assert.That(File.ReadAllText(path), Is.EqualTo("[{ broken"), "a broken file is never overwritten");
    }

    [Test]
    public async Task Writes_AreVerifiedAndBoundToTheGeneration()
    {
        var mouse = new VirtualMouse();
        using var service = Start(mouse);
        var snapshot = await Connected(service);

        var after = await service.ApplyAsync(snapshot.Generation, Sensor: snapshot.Sensor with { AngleDeg = -12, GlassMode = true });
        Assert.That(after.Sensor, Is.EqualTo(snapshot.Sensor with { AngleDeg = -12, GlassMode = true }));
        after = await service.ApplyAsync(snapshot.Generation, Dpi: snapshot.Dpi with { StageCount = 3, CurrentStage = 2 });
        Assert.That((after.Dpi.StageCount, after.Dpi.CurrentStage), Is.EqualTo((3, 2)));
        after = await service.ApplyAsync(snapshot.Generation, PollingRateHz: 4000);
        Assert.That(after.PollingRateHz, Is.EqualTo(4000));

        var stale = Assert.ThrowsAsync<DeviceException>(() => service.ApplyAsync(snapshot.Generation + 1, PollingRateHz: 500));
        Assert.That(stale!.Error, Is.EqualTo(DeviceError.DeviceChanged));

        await service.SetModeAsync(PollingMode.Passive);
        var locked = Assert.ThrowsAsync<DeviceException>(() => service.ApplyAsync(service.Cached?.Generation ?? 0, PollingRateHz: 500));
        Assert.That(locked!.Error, Is.EqualTo(DeviceError.Locked));
    }

    [Test]
    public async Task Buttons_KeepUntouchedMacrosAndRejectLosingLeftClick()
    {
        var mouse = new VirtualMouse();
        new byte[] { 0x05, 0x00, 0x01, 0x00 }.CopyTo(mouse.Memory, 0x0634); // onboard macro on the DIY button
        using var service = Start(mouse);
        var snapshot = await Connected(service);

        var swapped = snapshot.Buttons.Select(m => m.Slot.Id switch
        {
            0 => m with { Action = ButtonAction.Of("right_click") },
            1 => m with { Action = ButtonAction.Of("left_click") },
            _ => m,
        }).ToArray();
        var after = await service.ApplyAsync(snapshot.Generation, Buttons: swapped);
        Assert.Multiple(() =>
        {
            Assert.That(after.Buttons.First(m => m.Slot.Id == 1).Action.IsLeftClick, Is.True);
            Assert.That(mouse.Memory[0x0634..0x0638], Is.EqualTo(new byte[] { 0x05, 0x00, 0x01, 0x00 }));
        });

        var noLeft = after.Buttons.Select(m => m.Action.IsLeftClick ? m with { Action = ButtonAction.Of("disabled") } : m).ToArray();
        var error = Assert.ThrowsAsync<DeviceException>(() => service.ApplyAsync(after.Generation, Buttons: noLeft));
        Assert.That(error!.Error, Is.EqualTo(DeviceError.MissingLeftClick));
    }

    [Test]
    public async Task LostReplyAfterWrite_IsResultUnknownAndNotResent()
    {
        var mouse = new VirtualMouse();
        using var service = Start(mouse);
        var snapshot = await Connected(service);
        var writes = 0;
        mouse.OnCommand = frame => frame[2] != Opcodes.GenA.Write || ++writes < 0;

        var error = Assert.ThrowsAsync<DeviceException>(() => service.ApplyAsync(snapshot.Generation, PollingRateHz: 500));
        Assert.Multiple(() =>
        {
            Assert.That(error!.Error, Is.EqualTo(DeviceError.ResultUnknown));
            Assert.That(writes, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task FailureAfterFirstBlock_IsPartial()
    {
        var mouse = new VirtualMouse();
        using var service = Start(mouse);
        var snapshot = await Connected(service);
        var writes = 0;
        mouse.OnCommand = frame => frame[2] != Opcodes.GenA.Write || ++writes < 2;

        var error = Assert.ThrowsAsync<DeviceException>(() =>
            service.ApplyAsync(snapshot.Generation, Sensor: snapshot.Sensor with { LiftOff = 5, SleepMinutes = 60 }));
        Assert.That(error!.Error, Is.EqualTo(DeviceError.Partial));
    }

    [Test]
    public async Task AsleepMouse_IsReportedAndReadsFail()
    {
        var mouse = new VirtualMouse { Asleep = true };
        using var service = Start(mouse);
        for (var i = 0; i < 100 && service.State.Connection is not Connection.Connected { Asleep: true }; i++)
        {
            await Task.Delay(20);
        }
        Assert.That(service.State.Connection, Is.TypeOf<Connection.Connected>().With.Property("Asleep").True);
        var error = Assert.ThrowsAsync<DeviceException>(service.ReadAsync);
        Assert.That(error!.Error, Is.EqualTo(DeviceError.Asleep));
    }

    [Test]
    public async Task Presets_RoundTripAndReadTheLegacyFormat()
    {
        var mouse = new VirtualMouse();
        using var service = Start(mouse);
        var snapshot = await Connected(service);

        var saved = await service.SavePresetAsync("fps", null);
        await service.ApplyAsync(snapshot.Generation, Sensor: snapshot.Sensor with { SleepMinutes = 99 });
        var restored = await service.ApplyPresetAsync(snapshot.Generation, saved.Id);
        Assert.That(restored.Sensor, Is.EqualTo(snapshot.Sensor));

        File.WriteAllText(Path.Combine(_dir, "presets.json"), """
            [{"id":"preset-1","name":"legacy","builtIn":false,"createdAt":"2026-11-20T10:00:00.123456789+09:00","updatedAt":"2026-11-20T10:00:00Z",
              "dpi":{"currentStage":2,"stageCount":2,"independentXY":false,"stages":[{"index":1,"x":400,"y":400,"enabled":true},{"index":2,"x":3200,"y":3200,"enabled":true}]},
              "pollingHz":2000,"protocolGen":1,
              "sensor":{"liftOffLevel":4,"motionSync":false,"pressDebounceStep":1,"releaseDebounceStep":2,"sleepMinutes":20,"rippleControl":true,"linearCorrection":false,"sensorAngleDeg":5,"glassMode":false,"ledLowPowerMode":0},
              "buttons":[{"slot":{"id":0},"action":{"type":"left_click","raw":[3,0,1,0]}}]}]
            """);
        var legacy = (await service.ListPresetsAsync()).Single();
        var partial = await service.ApplyPresetAsync(snapshot.Generation, legacy.Id);
        Assert.That(partial.Buttons, Is.EqualTo(snapshot.Buttons), "buttons a preset does not list (another model's preset) keep their actions");

        var withoutButtons = File.ReadAllText(Path.Combine(_dir, "presets.json")).Replace("\"buttons\"", "\"ignored\"", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_dir, "presets.json"), withoutButtons);
        var applied = await service.ApplyPresetAsync(snapshot.Generation, legacy.Id);
        Assert.Multiple(() =>
        {
            Assert.That(applied.PollingRateHz, Is.EqualTo(2000));
            Assert.That(applied.Dpi.Stages[1].X, Is.EqualTo(3200));
            Assert.That(applied.Dpi.Stages[6], Is.EqualTo(snapshot.Dpi.Stages[6]), "slots the preset does not list stay as they are");
            Assert.That(applied.Sensor, Is.EqualTo(new SensorConfig(4, false, 1, 2, 20, true, false, 5, false, false)));
        });
    }
}
