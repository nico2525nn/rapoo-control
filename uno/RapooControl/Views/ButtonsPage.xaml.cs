using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RapooControl.Device;
using RapooControl.Services;
using RapooControl.ViewModels;

namespace RapooControl.Views;

public sealed class ButtonAssignment(ButtonSlot slot, ButtonAction action) : INotifyPropertyChanged
{
    private static LocalizationService Loc => LocalizationService.Instance;

    public ButtonSlot Slot { get; } = slot;
    public ButtonAction Action { get; } = action;
    public string Name => Loc.IsJapanese ? Slot.NameJa : Slot.NameEn;
    public string ActionLabel => Loc.ActionLabel(Action);
    public string EditLabel => Loc.Format("{0}を変更", Name);
    public string ChangeLabel => Loc.T("変更");

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshLocalization() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

public sealed partial class ButtonsPage : Page, IConfigPageActions
{
    private sealed record Choice(string Type, string Label);

    private sealed record Key(byte Code, string Name);

    private Snapshot? _saved;
    private readonly Dictionary<int, ButtonAction> _draft = [];
    private MainViewModel ViewModel => App.Instance.ViewModel;
    public PageFeedback Feedback { get; } = new();
    public ObservableCollection<ButtonAssignment> Assignments { get; } = [];

    private bool HasMappings => _saved?.Generation == ViewModel.DeviceGeneration;
    private bool CanEdit => CanReload && HasMappings;
    public bool CanReload => !Feedback.IsBusy && ViewModel.CanConfigureDevice;
    public bool CanApply => CanEdit && _draft.Count > 0;
    public event EventHandler? ActionsChanged;

    public ButtonsPage()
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
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.Instance.Apply(this);
        foreach (var assignment in Assignments)
        {
            assignment.RefreshLocalization();
        }
        ViewModel.PropertyChanged += DeviceStatusChanged;
        UpdateControls();
        if (HasMappings && _draft.Count > 0)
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
            if (_draft.Count == 0 && ViewModel.FreshSnapshot is { } fresh && _saved?.Generation != fresh.Generation)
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
        ? Feedback.RunAsync(async () => Show(await ViewModel.Device.ApplyAsync(saved.Generation, new Changes(Buttons: Assignments.Select(a => new ButtonMapping(a.Slot, a.Action)).ToArray()))), PageFeedback.Applied)
        : Task.CompletedTask;

    private void Show(Snapshot snapshot)
    {
        _draft.Clear();
        _saved = snapshot;
        ShowDraft();
    }

    private void ShowDraft()
    {
        Assignments.Clear();
        foreach (var mapping in _saved?.Buttons ?? [])
        {
            Assignments.Add(new ButtonAssignment(mapping.Slot, _draft.GetValueOrDefault(mapping.Slot.Id, mapping.Action)));
        }
        UpdateControls();
    }

    private void SetDraft(ButtonSlot slot, ButtonAction action)
    {
        if (_saved!.Buttons.First(m => m.Slot.Id == slot.Id).Action == action)
        {
            _draft.Remove(slot.Id);
        }
        else
        {
            _draft[slot.Id] = action;
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEdit)
        {
            return;
        }
        _draft.Clear();
        foreach (var slot in _saved!.Model.Buttons)
        {
            SetDraft(slot, ButtonAction.Of(slot.DefaultType));
        }
        Feedback.Message = _draft.Count == 0 ? PageFeedback.NoChanges : string.Empty;
        ShowDraft();
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ButtonAssignment assignment } || !CanEdit)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        var current = assignment.Action;
        var choices = Protocol.Actions.Select(a => new Choice(a.Type, loc.ActionLabel(a.Raw)))
            .Append(new Choice("keyboard", loc.T("キーボード"))).ToArray();
        var actions = new ComboBox
        {
            Header = "アクション",
            PlaceholderText = "アクションを選択",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = choices,
            DisplayMemberPath = nameof(Choice.Label),
            SelectedItem = choices.FirstOrDefault(choice => choice.Type == current.Type),
        };
        var keyList = KeyChoices(current);
        var keys = new ComboBox
        {
            Header = "キー",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = keyList,
            DisplayMemberPath = nameof(Key.Name),
            SelectedItem = keyList.First(k => k.Code == current.Key),
        };
        var modifiers = new[] { KeyModifiers.Ctrl, KeyModifiers.Shift, KeyModifiers.Alt, KeyModifiers.Win }
            .Select(m => new CheckBox { Content = m.ToString(), Tag = m, IsChecked = current.Modifiers.HasFlag(m), MinWidth = 0 })
            .ToArray();
        var modifierRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Array.ForEach(modifiers, modifierRow.Children.Add);
        var keyboard = new StackPanel { Spacing = 8, Children = { keys, modifierRow } };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = assignment.Name,
            Content = new StackPanel { Spacing = 8, Children = { actions, keyboard } },
            PrimaryButtonText = "保存",
            CloseButtonText = "キャンセル",
        };
        loc.ApplyDialog(dialog);

        KeyModifiers Chosen() => modifiers.Where(m => m.IsChecked == true).Aggregate(KeyModifiers.None, (all, m) => all | (KeyModifiers)m.Tag);

        void UpdateEditor()
        {
            var isKeyboard = actions.SelectedItem is Choice { Type: "keyboard" };
            keyboard.Visibility = isKeyboard ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = actions.SelectedItem is Choice &&
                (!isKeyboard || keys.SelectedItem is Key { Code: > 0 } || Chosen() != KeyModifiers.None);
        }

        actions.SelectionChanged += (_, _) => UpdateEditor();
        keys.SelectionChanged += (_, _) => UpdateEditor();
        foreach (var modifier in modifiers)
        {
            modifier.Checked += (_, _) => UpdateEditor();
            modifier.Unchecked += (_, _) => UpdateEditor();
        }
        UpdateEditor();

        if (await dialog.ShowAsync() != ContentDialogResult.Primary || !CanEdit || actions.SelectedItem is not Choice choice)
        {
            return;
        }
        SetDraft(assignment.Slot, choice.Type == "keyboard" ? ButtonAction.Keyboard(Chosen(), ((Key)keys.SelectedItem).Code) : ButtonAction.Of(choice.Type));
        Feedback.Message = _draft.Count == 0 ? PageFeedback.NoChanges : string.Empty;
        ShowDraft();
    }

    /// <summary>"None" first, then every known key, plus the current key if the table lacks it.</summary>
    private static List<Key> KeyChoices(ButtonAction current)
    {
        var keys = Protocol.Keys.Select(k => new Key(k.Code, k.Name))
            .Prepend(new Key(0, LocalizationService.Instance.T("なし（修飾キーのみ）"))).ToList();
        if (keys.All(k => k.Code != current.Key))
        {
            keys.Add(new Key(current.Key, Protocol.KeyName(current.Key)));
        }
        return keys;
    }

    private void UpdateControls()
    {
        AssignmentList.Visibility = HasMappings ? Visibility.Visible : Visibility.Collapsed;
        AssignmentList.IsEnabled = ResetButton.IsEnabled = CanEdit;
        // The defaults are the VT9 Pro 4K's; other models' factory layouts are not known, so no reset offer for them.
        ResetButton.Visibility = _saved is null || _saved.Model.Support == Support.Verified ? Visibility.Visible : Visibility.Collapsed;
        DeviceNotice.Text = ViewModel.SettingsNotice;
        DeviceNotice.Visibility = DeviceNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionsChanged?.Invoke(this, EventArgs.Empty);
    }
}
