using RapooControl.Device;
using RapooControl.Localization;
using RapooControl.Services;

namespace RapooControl.ViewModels;

/// <summary>One editable DPI stage row; values snap to the connected mouse's DPI grid.</summary>
public sealed class DpiStageViewModel(int index, int dpi) : ObservableObject
{
    private double _x = dpi;
    private double _y = dpi;
    private bool _isVisible = true;
    private bool _isSeparate;
    private DpiRange _range = Model.Reference(Link.Wired).Spec.Dpi;

    public int Index { get; } = index;

    public string Label => LocalizationService.Instance.Format(StringKey.StageLabel, Index);

    public string XLabel => LocalizationService.Instance.Format(StringKey.StageAxisDpi, Label, "X");

    public string YLabel => LocalizationService.Instance.Format(StringKey.StageAxisDpi, Label, "Y");

    public double X
    {
        get => _x;
        set
        {
            if (SetProperty(ref _x, Snap(value, _x)))
            {
                OnPropertyChanged(nameof(XStep));
                OnPropertyChanged(nameof(Dpi));
            }
        }
    }

    public double Y
    {
        get => _y;
        set
        {
            if (SetProperty(ref _y, Snap(value, _y)))
            {
                OnPropertyChanged(nameof(YStep));
            }
        }
    }

    /// <summary>The single value shown when X and Y are linked; setting it sets both axes.</summary>
    public double Dpi
    {
        get => _x;
        set
        {
            X = value;
            Y = _x;
        }
    }

    /// <summary>True while the page edits X and Y separately.</summary>
    public bool IsSeparate
    {
        get => _isSeparate;
        set
        {
            if (SetProperty(ref _isSeparate, value))
            {
                OnPropertyChanged(nameof(IsLinked));
            }
        }
    }

    public bool IsLinked => !_isSeparate;

    public double Minimum => _range.Min;

    public double Maximum => _range.Max;

    public double Step => _range.Step;

    /// <summary>Spin steps follow the grid at the current value, so the coarse range above the threshold can be climbed.</summary>
    public double XStep => StepAt(_x);

    public double YStep => StepAt(_y);

    /// <summary>Switching mice re-snaps the values to the new sensor's grid.</summary>
    public DpiRange Range
    {
        get => _range;
        set
        {
            if (SetProperty(ref _range, value))
            {
                OnPropertyChanged(nameof(Minimum));
                OnPropertyChanged(nameof(Maximum));
                OnPropertyChanged(nameof(Step));
                X = _x;
                Y = _y;
            }
        }
    }

    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(XLabel));
        OnPropertyChanged(nameof(YLabel));
    }

    private double StepAt(double value) => value >= _range.CoarseFrom ? _range.CoarseStep : _range.Step;

    private double Snap(double value, double fallback) =>
        double.IsFinite(value) ? _range.Normalize((int)Math.Round(value)) : fallback;
}
