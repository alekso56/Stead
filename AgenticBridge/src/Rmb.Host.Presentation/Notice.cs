using System.ComponentModel;

namespace Rmb.Host.Presentation;

public sealed class Notice : INotifyPropertyChanged
{
    private bool _isTicked;

    public Notice() : this(string.Empty, string.Empty)
    {
    }

    internal Notice(string title, string text)
    {
        Title = title;
        Text = text;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; }

    public string Text { get; }

    public bool IsTicked
    {
        get => _isTicked;
        set
        {
            if (_isTicked == value)
            {
                return;
            }

            _isTicked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsTicked)));
        }
    }
}
