using System.Collections.ObjectModel;
using RapooControl.Device;
using RapooControl.Localization;
using RapooControl.Services;

namespace RapooControl.ViewModels;

/// <summary>Editable DPI stages and polling rate, prepared against one <see cref="Snapshot"/>.</summary>
public sealed class DpiPageViewModel : ObservableObject
{
    private readonly MainViewModel _shell;
    private Snapshot? _saved;
    private int _stageCount = 4;
    private int _currentStage = 2;
    private int? _chosenRate; // only a rate the user picked is ever written
    private bool _isBusy;
    private bool _separateXY;

    public DpiPageViewModel(MainViewModel shell)
    {
        _shell = shell;
        for (var i = 1; i <= DpiConfig.Slots; i++)
        {
            var stage = new DpiStageViewModel(i, Model.Reference(Link.Wired).Spec.Dpi.Normalize(800 << (i - 1)));
            stage.PropertyChanged += (_, _) => OnPropertyChanged(nameof(IsDirty));
            Stages.Add(stage);
        }
        SetStageCount(_stageCount);
    }

    public ObservableCollection<DpiStageViewModel> Stages { get; } = [];

    public IReadOnlyList<int> StageCountOptions { get; } = Enumerable.Range(1, DpiConfig.Slots).ToArray();

    public IReadOnlyList<int> CurrentStageOptions => Enumerable.Range(1, _stageCount).ToArray();

    private int[] Rates => [.. _saved?.Model.PollingRates ?? Model.Reference(Link.Wireless).PollingRates];

    public IReadOnlyList<string> PollingRateOptions =>
        Rates.Select(rate => LocalizationService.Instance.Format(StringKey.PollingRateValue, rate)).ToArray();

    public int StageCount => _stageCount;

    public int CurrentStage => _currentStage;

    public int StageCountIndex
    {
        get => _stageCount - 1;
        set
        {
            if (value >= 0)
            {
                SetStageCount(value + 1);
            }
        }
    }

    public int CurrentStageIndex
    {
        get => _currentStage - 1;
        set
        {
            if (value >= 0 && SetProperty(ref _currentStage, Math.Clamp(value + 1, 1, _stageCount), nameof(CurrentStage)))
            {
                Notify(nameof(CurrentStageIndex), nameof(IsDirty));
            }
        }
    }

    /// <summary>What the list shows: the user's pick, else the mouse's rate clamped to this connection.</summary>
    public int PollingRateHz => _chosenRate ?? Rates.LastOrDefault(rate => rate <= (_saved?.PollingRateHz ?? 1000), Rates[0]);

    public int PollingRateIndex
    {
        get => Array.IndexOf(Rates, PollingRateHz);
        set
        {
            if (value >= 0 && value < Rates.Length && value != PollingRateIndex)
            {
                _chosenRate = Rates[value];
                Notify(nameof(PollingRateHz), nameof(PollingRateIndex), nameof(IsDirty));
            }
        }
    }

    /// <summary>Off for most people: one DPI per stage, written to both axes. On shows X and Y.</summary>
    public bool SeparateXY
    {
        get => _separateXY;
        set
        {
            if (value == _separateXY)
            {
                return;
            }
            SetSeparate(value);
            foreach (var stage in Stages.Where(stage => !value && stage.IsVisible))
            {
                stage.Y = stage.X; // linking makes Y follow X on the active stages
            }
            OnPropertyChanged(nameof(IsDirty));
        }
    }

    public bool IsLinked => !_separateXY;

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanEdit));
            }
        }
    }

    public bool HasConfiguration => _saved is not null;

    public bool CanEdit => HasConfiguration && _shell.CanConfigureDevice && !_isBusy;

    public bool IsDirty => _saved is { } saved && (Draft() != saved.Dpi || (_chosenRate is { } rate && rate != saved.PollingRateHz));

    public void Load(Snapshot snapshot)
    {
        foreach (var stage in Stages)
        {
            stage.Range = snapshot.Model.Spec.Dpi;
        }
        foreach (var stage in snapshot.Dpi.Stages)
        {
            Stages[stage.Index - 1].X = stage.X;
            Stages[stage.Index - 1].Y = stage.Y;
        }
        _saved = snapshot;
        // Never hide a value: a mouse that already has different X and Y opens with them separated.
        // Decided before the stage count, which links the active stages when not separated.
        SetSeparate(snapshot.Dpi.Stages.Take(snapshot.Dpi.StageCount).Any(stage => stage.X != stage.Y));
        SetStageCount(snapshot.Dpi.StageCount);
        _currentStage = snapshot.Dpi.CurrentStage;
        _chosenRate = null;
        Notify(nameof(CurrentStage), nameof(CurrentStageIndex), nameof(PollingRateOptions), nameof(PollingRateHz),
            nameof(PollingRateIndex), nameof(HasConfiguration), nameof(CanEdit), nameof(IsDirty));
    }

    public async Task ApplyAsync()
    {
        if (_saved is not { } saved)
        {
            return;
        }
        var dpi = Draft();
        Load(await _shell.Device.ApplyAsync(saved.Generation, new Changes(
            PollingRateHz: _chosenRate is { } rate && rate != saved.PollingRateHz ? rate : null,
            Dpi: dpi != saved.Dpi ? dpi : null)));
    }

    /// <summary>Called by the shell: a new mouse discards the loaded configuration.</summary>
    internal void ShellChanged(bool deviceChanged)
    {
        if (deviceChanged)
        {
            _saved = null;
        }
        Notify(nameof(HasConfiguration), nameof(CanEdit), nameof(IsDirty));
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(PollingRateOptions));
        foreach (var stage in Stages)
        {
            stage.RefreshLocalization();
        }
    }

    private DpiConfig Draft() => new(_stageCount, _currentStage,
        Stages.Select(stage => new DpiStage(stage.Index, (int)stage.X, (int)stage.Y)).ToArray());

    /// <summary>Switches the editor layout without touching any value.</summary>
    private void SetSeparate(bool separate)
    {
        _separateXY = separate;
        foreach (var stage in Stages)
        {
            stage.IsSeparate = separate;
        }
        Notify(nameof(SeparateXY), nameof(IsLinked));
    }

    private void SetStageCount(int count)
    {
        _stageCount = Math.Clamp(count, 1, DpiConfig.Slots);
        _currentStage = Math.Min(_currentStage, _stageCount);
        foreach (var stage in Stages)
        {
            stage.IsVisible = stage.Index <= _stageCount;
            if (stage.IsVisible && !_separateXY)
            {
                stage.Y = stage.X; // a stage enabled while linked gets one value
            }
        }
        Notify(nameof(StageCount), nameof(StageCountIndex), nameof(CurrentStage), nameof(CurrentStageIndex),
            nameof(CurrentStageOptions), nameof(IsDirty));
    }

    private void Notify(params string[] names) => Array.ForEach(names, OnPropertyChanged);
}
