using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RapooControl.Device;
using RapooControl.Localization;
using RapooControl.Services;
using RapooControl.ViewModels;

namespace RapooControl.Views;

/// <summary>List item for a preset; XAML type info needs plain read-only properties.</summary>
public sealed class PresetRow(Preset preset)
{
    public Preset Preset { get; } = preset;
    public string Name => Preset.Name;
    public string Description => Preset.Description ?? string.Empty;
}

public sealed partial class ProfilesPage : Page, IConfigPageActions
{
    private bool _loaded;
    private MainViewModel ViewModel => App.Instance.ViewModel;
    public PageFeedback Feedback { get; } = new();
    public ObservableCollection<PresetRow> Presets { get; } = [];

    public bool CanReload => !Feedback.IsBusy;
    public bool CanApply => CanReload && _loaded && ViewModel.CanConfigureDevice && ProfilesList.SelectedItem is PresetRow;
    public event EventHandler? ActionsChanged;

    public ProfilesPage()
    {
        InitializeComponent();
        LocalizationService.Instance.ApplyTypography(this);
        Feedback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PageFeedback.IsBusy))
            {
                UpdateControls();
            }
        };
        LocalizationService.Instance.LanguageChanged += (_, _) => UpdateControls();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += DeviceStatusChanged;
        UpdateControls();
        if (!_loaded)
        {
            await Feedback.RunAsync(ReadProfilesAsync);
        }
    }

    public Task ReloadAsync() => CanReload
        ? Feedback.RunAsync(ReadProfilesAsync, StringKey.Reloaded)
        : Task.CompletedTask;

    private async Task ReadProfilesAsync()
    {
        var selectedId = (ProfilesList.SelectedItem as PresetRow)?.Preset.Id;
        Presets.Clear();
        foreach (var preset in await ViewModel.Device.ListPresetsAsync())
        {
            Presets.Add(new PresetRow(preset));
        }
        ProfilesList.SelectedItem = Presets.FirstOrDefault(row => row.Preset.Id == selectedId);
        _loaded = true;
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => ViewModel.PropertyChanged -= DeviceStatusChanged;

    private void DeviceStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CanConfigureDevice))
        {
            UpdateControls();
        }
    }

    private void PresetSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!Feedback.IsBusy)
        {
            Feedback.Clear();
        }
        UpdateControls();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanConfigureDevice)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        var name = new TextBox { Header = loc.Get(StringKey.Name) };
        var description = new TextBox { Header = loc.Get(StringKey.DescriptionOptional) };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = loc.Get(StringKey.SaveProfile),
            Content = new StackPanel { Spacing = 8, Children = { name, description } },
            PrimaryButtonText = loc.Get(StringKey.Save),
            IsPrimaryButtonEnabled = false,
            CloseButtonText = loc.Get(StringKey.Cancel),
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || !ViewModel.CanConfigureDevice)
        {
            return;
        }

        await Feedback.RunAsync(async () =>
        {
            var row = new PresetRow(await ViewModel.Device.SavePresetAsync(name.Text.Trim(), description.Text.Trim()));
            Presets.Insert(0, row);
            ProfilesList.SelectedItem = row;
        }, StringKey.ProfileSaved);
    }

    public Task ApplyAsync()
    {
        if (!CanApply || ProfilesList.SelectedItem is not PresetRow { Preset: var preset })
        {
            return Task.CompletedTask;
        }

        var generation = ViewModel.DeviceGeneration;
        return Feedback.RunAsync(async () =>
        {
            await ViewModel.Device.ApplyPresetAsync(generation, preset.Id);
            ProfilesList.SelectedItem = null;
        }, StringKey.Applied);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not PresetRow row)
        {
            return;
        }

        var preset = row.Preset;
        var loc = LocalizationService.Instance;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = loc.Get(StringKey.DeleteProfileTitle),
            Content = preset.Name,
            PrimaryButtonText = loc.Get(StringKey.Delete),
            CloseButtonText = loc.Get(StringKey.Cancel),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        await Feedback.RunAsync(async () =>
        {
            await ViewModel.Device.DeletePresetAsync(preset.Id);
            Presets.Remove(row);
        }, StringKey.ProfileDeleted);
    }

    private void UpdateControls()
    {
        var idle = _loaded && !Feedback.IsBusy;
        var selected = ProfilesList.SelectedItem is PresetRow;
        SaveButton.IsEnabled = idle && ViewModel.CanConfigureDevice;
        DeleteButton.IsEnabled = idle && selected;
        ProfilesList.IsEnabled = idle;
        EmptyNotice.Visibility = _loaded && Presets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DeviceNotice.Text = ViewModel.SettingsNotice;
        DeviceNotice.Visibility = DeviceNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionsChanged?.Invoke(this, EventArgs.Empty);
    }
}
