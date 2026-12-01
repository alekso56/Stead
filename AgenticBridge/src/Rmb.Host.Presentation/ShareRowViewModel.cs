using System.ComponentModel;
using System.Windows.Input;

namespace Rmb.Host.Presentation;

public sealed class ShareRowViewModel : INotifyPropertyChanged
{
    private readonly ViewModelCommand _toggle;
    private string _name;
    private string _stateText = string.Empty;
    private string _sourcesText = string.Empty;
    private bool _canToggle;
    private bool _isShared;

    public ShareRowViewModel() : this(string.Empty, string.Empty)
    {
    }

    internal ShareRowViewModel(string name, string kind, Func<Task>? toggle = null)
    {
        _name = name;
        Kind = kind;
        _toggle = toggle is null
            ? new ViewModelCommand(() => { }, () => false)
            : new ViewModelCommand(toggle, () => CanToggle);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name => _name;

    public string Kind { get; }

    public string StateText => _stateText;

    public string SourcesText => _sourcesText;

    public bool CanToggle => _canToggle;

    public bool IsShared => _isShared;

    public ICommand Toggle => _toggle;

    /// <summary>Opens the Edit window for a server the owner or the AI added; null for other rows (M3f-C1 §5.2).</summary>
    public ICommand? Edit { get; internal set; }

    internal void Update(string name, string stateText, string sourcesText, bool canToggle, bool isShared)
    {
        var nameChanged = _name != name;
        var stateChanged = _stateText != stateText;
        var sourcesChanged = _sourcesText != sourcesText;
        var canToggleChanged = _canToggle != canToggle;
        var isSharedChanged = _isShared != isShared;

        _name = name;
        _stateText = stateText;
        _sourcesText = sourcesText;
        _canToggle = canToggle;
        _isShared = isShared;

        NotifyIfChanged(nameChanged, nameof(Name));
        NotifyIfChanged(stateChanged, nameof(StateText));
        NotifyIfChanged(sourcesChanged, nameof(SourcesText));
        NotifyIfChanged(canToggleChanged, nameof(CanToggle));
        NotifyIfChanged(isSharedChanged, nameof(IsShared));
        if (canToggleChanged)
        {
            _toggle.RaiseCanExecuteChanged();
        }
    }

    internal void SetCanToggle(bool canToggle) => Update(Name, StateText, SourcesText, canToggle, IsShared);

    private void NotifyIfChanged(bool changed, string propertyName)
    {
        if (changed)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
