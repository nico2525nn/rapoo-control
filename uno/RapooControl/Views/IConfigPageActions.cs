namespace RapooControl.Views;

public interface IConfigPageActions
{
    bool CanReload { get; }
    bool CanApply { get; }

    /// <summary>False for pages that only reload (Settings); the shell then hides Apply.</summary>
    bool HasApply => true;
    event EventHandler? ActionsChanged;
    Task ReloadAsync();
    Task ApplyAsync();
}
