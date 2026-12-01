using System.ComponentModel;

namespace Rmb.Bridge.Presentation;

/// <summary>The localhost HTTP endpoint on the Advanced page.</summary>
public sealed class AdvancedViewModel : INotifyPropertyChanged
{
    internal const string TokenNotice = "Copy the token now. It won't be shown again.";

    private readonly Func<(string Url, string Token)>? _enableEndpoint;
    private readonly Action? _disableEndpoint;
    private readonly Action<string>? _copyToken;
    private readonly ViewModelCommand _copy;
    private string? _url;
    private string? _token;

    public AdvancedViewModel()
    {
        _copy = new ViewModelCommand(() => Token is not null, CopyToken);
    }

    internal AdvancedViewModel(
        string? url,
        Func<(string Url, string Token)> enableEndpoint,
        Action disableEndpoint,
        Action<string> copyToken) : this()
    {
        _url = url;
        _enableEndpoint = enableEndpoint;
        _disableEndpoint = disableEndpoint;
        _copyToken = copyToken;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsEnabled
    {
        get => _url is not null;
        set
        {
            if (value == IsEnabled)
            {
                return;
            }

            if (_enableEndpoint is null || _disableEndpoint is null)
            {
                throw new InvalidOperationException("The local HTTP endpoint is unavailable.");
            }

            var previousToken = _token;
            if (value)
            {
                (_url, _token) = _enableEndpoint();
            }
            else
            {
                _disableEndpoint();
                _url = null;
                _token = null;
            }

            Notify(nameof(IsEnabled));
            Notify(nameof(Url));
            if (previousToken != _token)
            {
                NotifyTokenChanged();
            }
        }
    }

    public string? Url => _url;

    /// <summary>The token from the current enable operation, until its one-time display is dismissed.</summary>
    public string? Token => _token;

    internal System.Windows.Input.ICommand Copy => _copy;

    internal void DismissToken()
    {
        if (_token is not null)
        {
            _token = null;
            NotifyTokenChanged();
        }
    }

    private void CopyToken()
    {
        if (Token is { } token && _copyToken is not null)
        {
            _copyToken(token);
            DismissToken();
        }
    }

    private void NotifyTokenChanged()
    {
        Notify(nameof(Token));
        _copy.NotifyCanExecuteChanged();
    }

    private void Notify(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
