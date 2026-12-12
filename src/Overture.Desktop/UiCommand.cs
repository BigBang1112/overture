using System.Windows.Input;

namespace Overture.Desktop;

/// <summary>Exposes an action to XAML. Enabled state is bound separately to the feature's view model.</summary>
internal sealed class UiCommand(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter)
    {
        return true;
    }

    public void Execute(object? parameter)
    {
        execute();
    }
}
