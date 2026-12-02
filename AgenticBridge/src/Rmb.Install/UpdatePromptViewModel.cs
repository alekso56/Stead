using System.ComponentModel;
using System.Windows.Input;

namespace Rmb.Install;

/// <summary>The "update ready" card (M3c-C1 §2.5).</summary>
public sealed class UpdatePromptViewModel : INotifyPropertyChanged
{
    private readonly UpdateCoordinator _coordinator;
    private readonly UpdateCommand _restart;
    private readonly UpdateCommand _later;

    public UpdatePromptViewModel(UpdateCoordinator coordinator, string[] restartArguments, string? restartNote = null)
    {
        _coordinator = coordinator;
        RestartNote = restartNote ?? string.Empty;
        _restart = new UpdateCommand(() => _coordinator.ShouldPrompt, () =>
        {
            ErrorText = _coordinator.Apply(restartArguments)
                ? string.Empty
                : "The update could not be checked, so it was not installed. You can keep using this version.";
            Refresh();
        });
        _later = new UpdateCommand(() => IsVisible, () =>
        {
            _coordinator.Postpone();
            ErrorText = string.Empty;
            Refresh();
        });
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsVisible => _coordinator.ShouldPrompt || ErrorText.Length > 0;

    public string Title => "An update is ready";

    public string Body
    {
        get
        {
            var status = _coordinator.Status;
            if (status.Version is null)
            {
                return string.Empty;
            }
            return string.IsNullOrEmpty(status.Notes) ? $"Version {status.Version}." : $"Version {status.Version}. {status.Notes}";
        }
    }

    public string RestartText => "Restart to update";

    /// <summary>Shown below the body when not empty (M3i-C1 §5).</summary>
    public string RestartNote { get; }

    public ICommand Restart => _restart;

    public string LaterText => "Later";

    public ICommand Later => _later;

    public string ErrorText { get; private set; } = string.Empty;

    /// <summary>Re-reads the coordinator after a check.</summary>
    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Body)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ErrorText)));
        _restart.NotifyCanExecuteChanged();
        _later.NotifyCanExecuteChanged();
    }

    private sealed class UpdateCommand(Func<bool> canExecute, Action execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => canExecute();

        public void Execute(object? parameter)
        {
            if (CanExecute(parameter))
            {
                execute();
            }
        }

        public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
