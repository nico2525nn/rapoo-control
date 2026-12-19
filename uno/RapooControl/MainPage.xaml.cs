using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RapooControl.Localization;
using RapooControl.Services;
using RapooControl.ViewModels;
using RapooControl.Views;

namespace RapooControl;

public sealed partial class MainPage : Page
{
    private static readonly Dictionary<string, StringKey> Titles = new()
    {
        ["overview"] = StringKey.Overview, ["dpi"] = StringKey.Dpi, ["sensor"] = StringKey.Sensor,
        ["buttons"] = StringKey.Buttons, ["profiles"] = StringKey.Profiles, ["settings"] = StringKey.Settings,
    };

    private IConfigPageActions? _activeActions;
    private bool _runningAction;
    private string _tag = "overview";

    public MainViewModel ViewModel => App.Instance.ViewModel;

    public UIElement TitleBarDragRegion => WindowDragArea;

    public MainPage()
    {
        InitializeComponent();
        LocalizationService.Instance.LanguageChanged += (_, _) =>
        {
            UpdateTitle();
            LocalizationService.Instance.ApplyTypography(this);
        };
        Loaded += (_, _) =>
        {
            LocalizationService.Instance.ApplyTypography(this);
            if (NavView.SelectedItem is null)
            {
                NavView.SelectedItem = NavView.MenuItems[0];
            }
            NavigateTo("overview");
            UpdateActionButtons();
        };
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag })
        {
            NavigateTo(tag);
        }
    }

    private void UpdateTitle() => PageTitle.Text = LocalizationService.Instance.Get(Titles.GetValueOrDefault(_tag, StringKey.Overview));

    private void NavigateTo(string tag)
    {
        _tag = tag;
        UpdateTitle();
        var type = tag switch
        {
            "dpi" => typeof(DpiPage),
            "sensor" => typeof(SensorPage),
            "buttons" => typeof(ButtonsPage),
            "profiles" => typeof(ProfilesPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(OverviewPage),
        };
        if (ContentFrame.CurrentSourcePageType != type)
        {
            ContentFrame.Navigate(type);
        }
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        if (_activeActions is not null)
        {
            _activeActions.ActionsChanged -= PageActionsChanged;
        }
        if (e.Content is FrameworkElement page)
        {
            LocalizationService.Instance.ApplyTypography(page);
            // Uno realizes the page's visual tree after the Navigated event.
            DispatcherQueue.TryEnqueue(() => LocalizationService.Instance.ApplyTypography(page));
        }
        _activeActions = ContentFrame.Content as IConfigPageActions;
        if (_activeActions is not null)
        {
            _activeActions.ActionsChanged += PageActionsChanged;
        }
        UpdateActionButtons();
    }

    private void PageActionsChanged(object? sender, EventArgs e) => UpdateActionButtons();

    private void UpdateActionButtons()
    {
        PageCommands.Visibility = _activeActions is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyButton.Visibility = _activeActions?.HasApply == false ? Visibility.Collapsed : Visibility.Visible;
        ReloadButton.IsEnabled = !_runningAction && _activeActions?.CanReload == true;
        ApplyButton.IsEnabled = !_runningAction && _activeActions?.CanApply == true;
    }

    private async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_activeActions is { CanReload: true } page)
        {
            await RunActionAsync(page.ReloadAsync);
        }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_activeActions is { CanApply: true } page)
        {
            await RunActionAsync(page.ApplyAsync);
        }
    }

    private async Task RunActionAsync(Func<Task> action)
    {
        if (_runningAction)
        {
            return;
        }

        _runningAction = true;
        UpdateActionButtons();
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            ViewModel.SetError(ex);
        }
        finally
        {
            _runningAction = false;
            UpdateActionButtons();
        }
    }
}
