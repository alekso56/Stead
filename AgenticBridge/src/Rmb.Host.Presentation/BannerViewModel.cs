using System.ComponentModel;
using System.Windows.Input;
using Rmb.Host.Core;

namespace Rmb.Host.Presentation;

public sealed class BannerViewModel : INotifyPropertyChanged
{
    private static readonly TimeSpan ConnectionOpening = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PointerCloseDelay = TimeSpan.FromSeconds(1);
    private readonly PresentationContext _context = new();
    private readonly TimeProvider _clock;
    private readonly ViewModelCommand _disconnect;
    private ITimer? _connectionTimer;
    private ITimer? _pointerTimer;
    private bool _isVisible;
    private bool _isOpen;
    private bool _pointerInside;
    private bool _toggledOpen;
    private string _text = string.Empty;

    public BannerViewModel(IHostEngine engine, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _disconnect = new ViewModelCommand(engine.PauseAsync, () => IsVisible);
        engine.Changed += OnEngineChanged;
        ApplySnapshot(engine.Current, initial: true);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsVisible => _isVisible;

    public string Text => _text;

    public ICommand Disconnect => _disconnect;

    /// <summary>The buttons and the name pill are out (contract M3k-C1 §2).</summary>
    public bool IsOpen
    {
        get => _isOpen;
        private set
        {
            if (_isOpen != value)
            {
                _isOpen = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOpen)));
            }
        }
    }

    public void PointerEntered()
    {
        if (!IsVisible)
        {
            return;
        }

        _pointerInside = true;
        StopTimer(ref _pointerTimer);
        IsOpen = true;
    }

    public void PointerLeft()
    {
        _pointerInside = false;
        StopTimer(ref _pointerTimer);
        if (!IsVisible)
        {
            return;
        }

        ITimer? timer = null;
        timer = _clock.CreateTimer(_ => _context.Run(() =>
        {
            if (_pointerTimer != timer)
            {
                return;
            }

            StopTimer(ref _pointerTimer);
            if (!_pointerInside && !_toggledOpen && _connectionTimer is null)
            {
                IsOpen = false;
            }
        }), null, PointerCloseDelay, Timeout.InfiniteTimeSpan);
        _pointerTimer = timer;
    }

    public void ToggleOpen()
    {
        if (IsVisible)
        {
            _toggledOpen = !_toggledOpen;
            IsOpen = _toggledOpen || _pointerInside;
        }
    }

    public void Close()
    {
        _toggledOpen = false;
        StopTimer(ref _connectionTimer);
        StopTimer(ref _pointerTimer);
        IsOpen = false;
    }

    private void OpenForConnection()
    {
        ITimer? timer = null;
        timer = _clock.CreateTimer(_ => _context.Run(() =>
        {
            if (_connectionTimer != timer)
            {
                return;
            }

            StopTimer(ref _connectionTimer);
            if (!_pointerInside && !_toggledOpen)
            {
                IsOpen = false;
            }
        }), null, ConnectionOpening, Timeout.InfiniteTimeSpan);
        _connectionTimer = timer;
        IsOpen = true;
    }

    private static void StopTimer(ref ITimer? timer)
    {
        timer?.Dispose();
        timer = null;
    }

    private void OnEngineChanged(HostSnapshot snapshot) => _context.Run(() => ApplySnapshot(snapshot));

    private void ApplySnapshot(HostSnapshot snapshot, bool initial = false)
    {
        var visible = snapshot.Sessions.Count > 0;
        var text = visible ? TrayStates.ConnectedText(snapshot.Sessions) : string.Empty;
        var visibilityChanged = _isVisible != visible;
        var textChanged = _text != text;

        _isVisible = visible;
        _text = text;

        if (visibilityChanged && !visible)
        {
            _pointerInside = false;
            Close();
        }

        if (visibilityChanged)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
            _disconnect.RaiseCanExecuteChanged();
        }

        if (textChanged)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        }

        if (visibilityChanged && visible && !initial)
        {
            OpenForConnection();
        }
    }
}
