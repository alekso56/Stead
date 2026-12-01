using System.Windows.Input;

namespace Rmb.Host.Presentation;

internal sealed class ViewModelCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;
    private bool _running;

    internal ViewModelCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    internal ViewModelCommand(Func<Task> execute, Func<bool>? canExecute = null)
    {
        _execute = async () => await RunAsync(execute);
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_running && (_canExecute?.Invoke() ?? true);

    public void Execute(object? parameter)
    {
        if (CanExecute(parameter))
        {
            _execute();
        }
    }

    internal void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

    private async Task RunAsync(Func<Task> execute)
    {
        _running = true;
        var waiting = false;
        try
        {
            var task = execute();
            waiting = !task.IsCompleted;
            if (waiting)
            {
                RaiseCanExecuteChanged();
            }

            await task;
        }
        finally
        {
            _running = false;
            if (waiting)
            {
                RaiseCanExecuteChanged();
            }
        }
    }
}
