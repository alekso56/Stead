using System.Windows.Input;

namespace Rmb.Bridge.Presentation;

internal sealed class ViewModelCommand(Func<bool> canExecute, Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canExecute();

    public void Execute(object? parameter)
    {
        if (canExecute())
        {
            execute();
        }
    }

    internal void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
