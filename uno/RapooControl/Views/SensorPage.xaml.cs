using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RapooControl.Device;
using RapooControl.Services;
using RapooControl.ViewModels;

namespace RapooControl.Views;

public sealed partial class SensorPage : Page, IConfigPageActions
{
    public sealed record Choice(int Value, string Label);

    private Snapshot? _saved;
    private MainViewModel ViewModel => App.Instance.ViewModel;
    public PageFeedback Feedback { get; } = new();

    private bool HasConfiguration => _saved?.Generation == ViewModel.DeviceGeneration;
    private bool IsDirty => HasConfiguration && Draft() != _saved!.Sensor;
    public bool CanReload => !Feedback.IsBusy && ViewModel.CanConfigureDevice;
    public bool CanApply => CanReload && IsDirty;
    public event EventHandler? ActionsChanged;

    public SensorPage()
    {
        InitializeComponent();
        LocalizationService.Instance.Apply(this);
        Feedback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PageFeedback.IsBusy))
            {
                UpdateControls();
            }
        };
        foreach (var comboBox in new[] { LiftOff, PressDebounce, ReleaseDebounce })
        {
            comboBox.SelectionChanged += (_, _) => DraftChanged();
        }
        foreach (var numberBox in new[] { Angle, SleepMinutes })
        {
            numberBox.ValueChanged += (_, _) => DraftChanged();
        }
        foreach (var toggle in new[] { MotionSync, Ripple, Correction, GlassMode, LedLowPower })
        {
            toggle.Toggled += (_, _) => DraftChanged();
        }
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.Instance.Apply(this);
        ViewModel.PropertyChanged += DeviceStatusChanged;
        UpdateControls();
        if (IsDirty)
        {
            return;
        }
        if (ViewModel.Device.Cached is { } cached && cached.Generation == ViewModel.DeviceGeneration)
        {
            Show(cached);
        }
        else if (ViewModel.CanConfigureDevice)
        {
            await ReloadAsync();
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => ViewModel.PropertyChanged -= DeviceStatusChanged;

    private void DeviceStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.CanConfigureDevice) or nameof(MainViewModel.DeviceGeneration))
        {
            // A mouse that finishes connecting while the page is open fills it in.
            if (!IsDirty && ViewModel.FreshSnapshot is { } fresh && _saved?.Generation != fresh.Generation)
            {
                Show(fresh);
            }
            UpdateControls();
        }
    }

    public Task ReloadAsync() => CanReload
        ? Feedback.RunAsync(async () => Show(await ViewModel.Device.ReadAsync()), PageFeedback.Reloaded)
        : Task.CompletedTask;

    public Task ApplyAsync() => CanApply && _saved is { } saved
        ? Feedback.RunAsync(async () => Show(await ViewModel.Device.ApplyAsync(saved.Generation, new Changes(Sensor: Draft(), SensorBasis: saved.Sensor))), PageFeedback.Applied)
        : Task.CompletedTask;

    private void Show(Snapshot snapshot)
    {
        var sensor = snapshot.Sensor;
        var debounce = Protocol.DebounceChoices(snapshot.Model.Debounce(snapshot.Opcodes)).Select(c => new Choice(c.Value, c.Label)).ToArray();
        var lodBase = snapshot.Model.LiftOffBaseMm;
        Select(LiftOff, Enumerable.Range(0, 11).Select(level => new Choice(level, $"{lodBase + level / 10.0:F1} mm")).ToArray(), sensor.LiftOff);
        Select(PressDebounce, debounce, sensor.PressDebounce);
        Select(ReleaseDebounce, debounce, sensor.ReleaseDebounce);
        Angle.Value = sensor.AngleDeg;
        SleepMinutes.Value = sensor.SleepMinutes;
        MotionSync.IsOn = sensor.MotionSync;
        Ripple.IsOn = sensor.Ripple;
        Correction.IsOn = sensor.LinearCorrection;
        GlassMode.IsOn = sensor.GlassMode;
        LedLowPower.IsOn = sensor.LedLowPower;
        _saved = snapshot;
        UpdateControls();
    }

    private static void Select(ComboBox control, IReadOnlyList<Choice> options, int value)
    {
        control.ItemsSource = options;
        control.SelectedItem = options.FirstOrDefault(option => option.Value == value);
    }

    private SensorConfig Draft()
    {
        var saved = _saved!.Sensor;
        static int Pick(ComboBox box, int fallback) => box.SelectedItem is Choice option ? option.Value : fallback;
        static int Number(NumberBox box, int fallback) => double.IsNaN(box.Value) ? fallback : (int)Math.Round(box.Value);
        return new SensorConfig(
            Pick(LiftOff, saved.LiftOff), MotionSync.IsOn, Pick(PressDebounce, saved.PressDebounce),
            Pick(ReleaseDebounce, saved.ReleaseDebounce), Number(SleepMinutes, saved.SleepMinutes), Ripple.IsOn,
            Correction.IsOn, Number(Angle, saved.AngleDeg), GlassMode.IsOn, LedLowPower.IsOn);
    }

    private void DraftChanged()
    {
        if (!Feedback.IsBusy)
        {
            Feedback.Message = string.Empty;
            ActionsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void UpdateControls()
    {
        Editor.Visibility = PowerCard.Visibility = HasConfiguration ? Visibility.Visible : Visibility.Collapsed;
        Editor.IsEnabled = PowerEditor.IsEnabled = HasConfiguration && CanReload;
        DeviceNotice.Text = ViewModel.SettingsNotice;
        DeviceNotice.Visibility = DeviceNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionsChanged?.Invoke(this, EventArgs.Empty);
    }
}
