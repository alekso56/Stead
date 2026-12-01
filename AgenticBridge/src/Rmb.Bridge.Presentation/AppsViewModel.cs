using System.ComponentModel;
using Rmb.Bridge.Connect;

namespace Rmb.Bridge.Presentation;

public sealed class AppsViewModel : INotifyPropertyChanged
{
    private readonly AppConnector _connector;
    private string _lastMessage = string.Empty;

    public AppsViewModel(AppConnector connector)
    {
        _connector = connector;
        Rows = Array.AsReadOnly(new[] { CreateRow(AiApp.ClaudeDesktop), CreateRow(AiApp.ClaudeCode), CreateRow(AiApp.ChatGpt) });
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<AppRowViewModel> Rows { get; }

    public string LastMessage => _lastMessage;

    private AppRowViewModel CreateRow(AiApp app) => new(app, _connector.GetState(app), ChangeConnection);

    private void ChangeConnection(AppRowViewModel row, bool connect)
    {
        var result = connect ? _connector.Connect(row.App) : _connector.Disconnect(row.App);
        var message = result.Message;
        try
        {
            row.UpdateState(_connector.GetState(row.App));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            message += $" Could not check the app connection: {exception.Message}";
        }

        if (_lastMessage != message)
        {
            _lastMessage = message;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastMessage)));
        }
    }
}
