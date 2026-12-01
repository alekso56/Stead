using System.ComponentModel;
using System.Windows.Input;
using Rmb.Host.Core;

namespace Rmb.Host.Presentation;

public sealed class BannerViewModel : INotifyPropertyChanged
{
    private readonly PresentationContext _context = new();
    private readonly ViewModelCommand _disconnect;
    private bool _isVisible;
    private string _text = string.Empty;

    public BannerViewModel(IHostEngine engine)
    {
        _disconnect = new ViewModelCommand(engine.PauseAsync, () => IsVisible);
        engine.Changed += OnEngineChanged;
        ApplySnapshot(engine.Current);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsVisible => _isVisible;

    public string Text => _text;

    public ICommand Disconnect => _disconnect;

    private void OnEngineChanged(HostSnapshot snapshot) => _context.Run(() => ApplySnapshot(snapshot));

    private void ApplySnapshot(HostSnapshot snapshot)
    {
        var visible = snapshot.Sessions.Count > 0;
        var text = visible ? TrayStates.ConnectedText(snapshot.Sessions) : string.Empty;
        var visibilityChanged = _isVisible != visible;
        var textChanged = _text != text;

        _isVisible = visible;
        _text = text;

        if (visibilityChanged)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
            _disconnect.RaiseCanExecuteChanged();
        }

        if (textChanged)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        }
    }
}
