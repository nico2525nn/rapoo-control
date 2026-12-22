using System.Windows.Input;

namespace RapooControl.Services;

/// <summary>An always-enabled command for the tray menu.</summary>
public sealed class RelayCommand(Action execute) : ICommand
{
    event EventHandler? ICommand.CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => execute();
}
