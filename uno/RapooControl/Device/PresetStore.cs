using System.Text.Json;
using System.Text.Json.Serialization;
using RapooControl.Localization;
using RapooControl.Services;

namespace RapooControl.Device;

/// <summary>A saved device configuration. The JSON shape is the presets.json format written since v1.0.</summary>
public sealed record Preset(
    string Id,
    string Name,
    string? Description,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    Preset.DpiJson Dpi,
    int PollingHz,
    int ProtocolGen,
    Preset.SensorJson Sensor,
    IReadOnlyList<Preset.ButtonJson>? Buttons,
    string? DebounceCodec = null)
{
    public sealed record StageJson(int Index, int X, int Y);

    public sealed record DpiJson(int CurrentStage, int StageCount, IReadOnlyList<StageJson> Stages, IReadOnlyList<StageJson>? AllStages);

    /// <summary>Every field is optional: a missing one keeps the mouse's current value.</summary>
    public sealed record SensorJson(
        int? LiftOffLevel, bool? MotionSync, int? PressDebounceStep, int? ReleaseDebounceStep, int? SleepMinutes,
        bool? RippleControl, bool? LinearCorrection, int? SensorAngleDeg, bool? GlassMode, int? LedLowPowerMode);

    public sealed record SlotJson(int Id);

    public sealed record ActionJson(int[] Raw);

    public sealed record ButtonJson(SlotJson Slot, ActionJson Action);

    /// <summary>Older files listed only the active stages; missing slots keep the device's current value.</summary>
    public DpiConfig ToDpi(DpiConfig current) =>
        new(Dpi.StageCount, Dpi.CurrentStage, Enumerable.Range(0, DpiConfig.Slots)
            .Select(i => (Dpi.AllStages is { Count: DpiConfig.Slots } all ? all : Dpi.Stages ?? Dpi.AllStages ?? []).ElementAtOrDefault(i) is { } s
                ? new DpiStage(i + 1, s.X, s.Y)
                : current.Stages[i])
            .ToArray());

    /// <summary>
    /// Presets before v2.0 name no encoding and come from a VT9 Pro 4K, whose encoding follows the command generation.
    /// Null for a name this version does not know: its numbers mean nothing here.
    /// </summary>
    private DebounceCodec? SavedCodec =>
        DebounceCodec is null ? ProtocolGen == 1 ? Device.DebounceCodec.HalfMsSteps : Device.DebounceCodec.MsPlusTwo
        : Enum.TryParse<DebounceCodec>(DebounceCodec, out var codec) ? codec : null;

    /// <summary>Debounce values only carry over between mice that store them the same way; otherwise the current ones stay.</summary>
    public SensorConfig ToSensor(Snapshot target)
    {
        var current = target.Sensor;
        var sameDebounce = SavedCodec == target.Model.Debounce(target.Opcodes);
        return ToSensor(current) with
        {
            PressDebounce = sameDebounce ? Sensor.PressDebounceStep ?? current.PressDebounce : current.PressDebounce,
            ReleaseDebounce = sameDebounce ? Sensor.ReleaseDebounceStep ?? current.ReleaseDebounce : current.ReleaseDebounce,
        };
    }

    private SensorConfig ToSensor(SensorConfig current) => new(
        Sensor.LiftOffLevel ?? current.LiftOff, Sensor.MotionSync ?? current.MotionSync,
        Sensor.PressDebounceStep ?? current.PressDebounce, Sensor.ReleaseDebounceStep ?? current.ReleaseDebounce,
        Sensor.SleepMinutes ?? current.SleepMinutes, Sensor.RippleControl ?? current.Ripple,
        Sensor.LinearCorrection ?? current.LinearCorrection, Sensor.SensorAngleDeg ?? current.AngleDeg,
        Sensor.GlassMode ?? current.GlassMode, Sensor.LedLowPowerMode is { } led ? led != 0 : current.LedLowPower);

    /// <summary>
    /// Null when the preset has no button table. Maps onto the current mouse's buttons: a button the preset
    /// does not list (a preset from another model) keeps its current action.
    /// </summary>
    public IReadOnlyList<ButtonMapping>? ToButtons(Snapshot current) => Buttons is not { Count: > 0 } buttons ? null :
        current.Buttons.Select(mapping => buttons.FirstOrDefault(b => b.Slot?.Id == mapping.Slot.Id) is not { } saved ? mapping :
            saved.Action?.Raw is { Length: 4 } raw && raw.All(b => b is >= 0 and <= 0xFF)
                ? mapping with { Action = ButtonAction.From(raw.Select(b => (byte)b).ToArray()) }
                : throw new DeviceException(DeviceError.Invalid, $"button {mapping.Slot.Id}")).ToArray();

    public static Preset From(Snapshot snapshot, string name, string? description, DateTimeOffset now)
    {
        var stages = snapshot.Dpi.Stages.Select(s => new StageJson(s.Index, s.X, s.Y)).ToArray();
        var sensor = snapshot.Sensor;
        return new Preset(
            $"preset-{now.ToUnixTimeMilliseconds()}", name, description, now, now,
            new DpiJson(snapshot.Dpi.CurrentStage, snapshot.Dpi.StageCount, stages[..snapshot.Dpi.StageCount], stages),
            snapshot.PollingRateHz, snapshot.Opcodes.Gen,
            new SensorJson(sensor.LiftOff, sensor.MotionSync, sensor.PressDebounce, sensor.ReleaseDebounce, sensor.SleepMinutes,
                sensor.Ripple, sensor.LinearCorrection, sensor.AngleDeg, sensor.GlassMode, sensor.LedLowPower ? 1 : 0),
            snapshot.Buttons.Select(b => new ButtonJson(new SlotJson(b.Slot.Id), new ActionJson([.. b.Action.ToArray().Select(x => (int)x)]))).ToArray(),
            snapshot.Model.Debounce(snapshot.Opcodes).ToString());
    }
}

/// <summary>Reads presets.json on every call and replaces it atomically; the device thread is the only writer.</summary>
public sealed class PresetStore(string directory)
{
    private readonly string _path = Path.Combine(directory, "presets.json");

    public IReadOnlyList<Preset> List() => Load().OrderByDescending(p => p.UpdatedAt).ToArray();

    public Preset Get(string id) => Load().FirstOrDefault(p => p.Id == id) switch
    {
        null => throw new DeviceException(DeviceError.Invalid, "preset not found"),
        // The nullable annotations are only a promise: a hand-edited file can leave whole objects out.
        { Dpi: null } or { Dpi: { Stages: null, AllStages: null } } or { Sensor: null } =>
            throw new LocalizedException(StringKey.PresetsUnreadable),
        var preset => preset,
    };

    public void Save(Preset preset) => Store(Load().Where(p => p.Id != preset.Id).Append(preset).ToArray());

    public void Delete(string id) => Store(Load().Where(p => p.Id != id).ToArray());

    /// <summary>A file that does not parse is an error, not an empty list: saving over it would lose every preset.</summary>
    private List<Preset> Load()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize(File.ReadAllText(_path), PresetJson.Default.ListPreset) ?? [] : [];
        }
        catch (JsonException ex)
        {
            throw new LocalizedException(StringKey.PresetsUnreadable, ex);
        }
    }

    private void Store(IReadOnlyList<Preset> presets) => AtomicFile.WriteAllText(
        _path, JsonSerializer.Serialize(presets.OrderBy(p => p.CreatedAt).ToList(), PresetJson.Default.ListPreset));
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(List<Preset>))]
internal sealed partial class PresetJson : JsonSerializerContext;
