using RapooControl.Localization;
using RapooControl.Services;
using RapooControl.ViewModels;

namespace RapooControl.Views;

/// <summary>
/// One page's status line. The message is kept as a <see cref="LocalizedText"/>
/// key, so a language switch re-renders it instead of leaving the old
/// language on a cached page.
/// </summary>
public sealed class PageFeedback : ObservableObject
{
    private readonly LocalizationService _loc;
    private LocalizedText? _message;
    private bool _isBusy;

    public PageFeedback()
        : this(LocalizationService.Instance)
    {
    }

    internal PageFeedback(LocalizationService localization)
    {
        _loc = localization;
        _loc.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Message));
            OnPropertyChanged(nameof(HasMessage));
        };
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string Message => _message is { } message ? _loc.Render(message) : string.Empty;

    public bool HasMessage => _message is not null;

    public void Show(StringKey key, params object?[] arguments) =>
        SetMessage(new LocalizedText(key, arguments));

    /// <summary>The message may be generic, so the exception itself goes to the log.</summary>
    public void ShowError(Exception exception)
    {
        AppLog.Failure("shown to the user", exception);
        SetMessage(_loc.ToLocalizedText(exception));
    }

    public void Clear() => SetMessage(null);

    private void SetMessage(LocalizedText? message)
    {
        if (_message == message)
        {
            return;
        }
        _message = message;
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
    }

    public async Task RunAsync(Func<Task> operation, StringKey? completed = null)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Show(StringKey.Working);
        try
        {
            await operation();
            if (completed is { } key)
            {
                Show(key);
            }
            else
            {
                Clear();
            }
        }
        catch (OperationCanceledException)
        {
            Clear(); // the user backed out, or the app is closing
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
