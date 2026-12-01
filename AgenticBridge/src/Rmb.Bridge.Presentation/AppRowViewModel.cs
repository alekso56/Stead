using System.ComponentModel;
using System.Windows.Input;
using Rmb.Bridge.Connect;

namespace Rmb.Bridge.Presentation;

public sealed class AppRowViewModel : INotifyPropertyChanged
{
    private readonly ViewModelCommand _connect;
    private readonly ViewModelCommand _undo;
    private readonly Action<AppRowViewModel, bool>? _changeConnection;
    private AppState _state = AppState.NotFound;

    public AppRowViewModel()
    {
        _connect = new ViewModelCommand(() => CanConnect, () => _changeConnection?.Invoke(this, true));
        _undo = new ViewModelCommand(() => CanUndo, () => _changeConnection?.Invoke(this, false));
    }

    internal AppRowViewModel(AiApp app, AppState state, Action<AppRowViewModel, bool> changeConnection) : this()
    {
        App = app;
        _state = state;
        _changeConnection = changeConnection;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AiApp App { get; }

    public string Name => App switch
    {
        AiApp.ClaudeDesktop => "Claude Desktop",
        AiApp.ClaudeCode => "Claude Code",
        AiApp.ChatGpt => "ChatGPT desktop",
        _ => throw new InvalidOperationException("Unknown app."),
    };

    public string StateText => _state switch
    {
        AppState.Connected => $"Connected · restart {Name} to load it",
        AppState.NotConnected => "Not connected",
        AppState.NotFound => "App not found on this PC",
        _ => throw new InvalidOperationException("Unknown app connection state."),
    };

    public bool CanConnect => _state == AppState.NotConnected;

    public bool CanUndo => _state == AppState.Connected;

    public ICommand Connect => _connect;

    public ICommand Undo => _undo;

    internal void UpdateState(AppState state)
    {
        if (_state == state)
        {
            return;
        }

        var couldConnect = CanConnect;
        var couldUndo = CanUndo;
        _state = state;
        Notify(nameof(StateText));
        if (couldConnect != CanConnect)
        {
            Notify(nameof(CanConnect));
            _connect.NotifyCanExecuteChanged();
        }

        if (couldUndo != CanUndo)
        {
            Notify(nameof(CanUndo));
            _undo.NotifyCanExecuteChanged();
        }
    }

    private void Notify(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
