using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RapooControl.Localization;
using RapooControl.Services;
using RapooControl.ViewModels;

namespace RapooControl.Views;

public sealed partial class DpiPage : Page, IConfigPageActions
{
    public MainViewModel ViewModel { get; } = App.Instance.ViewModel;
    public PageFeedback Feedback { get; } = new();

    public bool CanReload => !Feedback.IsBusy && ViewModel.CanConfigureDevice;
    public bool CanApply => ViewModel.Dpi.CanEdit && ViewModel.Dpi.IsDirty;
    public event EventHandler? ActionsChanged;

    public DpiPage()
    {
        InitializeComponent();
        LocalizationService.Instance.ApplyTypography(this);
        Feedback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PageFeedback.IsBusy))
            {
                ViewModel.Dpi.IsBusy = Feedback.IsBusy;
                ActionsChanged?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.Instance.ApplyTypography(this);
        ViewModel.Dpi.RefreshLocalization();
        ViewModel.PropertyChanged += StateChanged;
        ViewModel.Dpi.PropertyChanged += StateChanged;
        if (ViewModel.Dpi.IsDirty)
        {
            ActionsChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (ViewModel.Device.Cached is { } cached && cached.Generation == ViewModel.DeviceGeneration)
        {
            ViewModel.Dpi.Load(cached);
        }
        else if (ViewModel.CanConfigureDevice)
        {
            await ReloadAsync();
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= StateChanged;
        ViewModel.Dpi.PropertyChanged -= StateChanged;
    }

    private void StateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DpiPageViewModel.IsDirty) && ViewModel.Dpi.IsDirty && !Feedback.IsBusy)
        {
            Feedback.Clear();
        }
        if (e.PropertyName == nameof(MainViewModel.CanConfigureDevice) && !ViewModel.Dpi.HasConfiguration && ViewModel.FreshSnapshot is { } fresh)
        {
            ViewModel.Dpi.Load(fresh); // a mouse that finishes connecting while the page is open fills it in
        }
        if (e.PropertyName is nameof(DpiPageViewModel.IsDirty) or nameof(DpiPageViewModel.CanEdit) or nameof(MainViewModel.CanConfigureDevice))
        {
            ActionsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public Task ReloadAsync() => CanReload
        ? Feedback.RunAsync(async () => ViewModel.Dpi.Load(await ViewModel.Device.ReadAsync()), StringKey.Reloaded)
        : Task.CompletedTask;

    public Task ApplyAsync() => CanApply
        ? Feedback.RunAsync(ViewModel.Dpi.ApplyAsync, StringKey.Applied)
        : Task.CompletedTask;
}
