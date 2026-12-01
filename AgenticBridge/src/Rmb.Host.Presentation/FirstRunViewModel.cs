using System.ComponentModel;
using System.Windows.Input;

namespace Rmb.Host.Presentation;

public sealed class FirstRunViewModel : INotifyPropertyChanged
{
    private readonly ViewModelCommand _next;

    public FirstRunViewModel()
    {
        Notices =
        [
            new Notice("This is my PC, or its owner agrees",
                "Only install this with the agreement of the person who owns this PC."),
            new Notice("I understand what the AI can see",
                "What you share is read by an AI from Anthropic or OpenAI, and results go to them. The AI can be misled by what it reads, so you approve every change it wants to make."),
            new Notice("I know what is recorded",
                "Every action is kept in a log on this PC for 90 days, with passwords and keys removed. You can look at it or save it at any time."),
        ];

        _next = new ViewModelCommand(() => Completed?.Invoke(), () => RemainingCount == 0);
        foreach (var notice in Notices)
        {
            notice.PropertyChanged += OnNoticeChanged;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static string CancelTitle => "Stop setting up?";

    public static string CancelMessage =>
        "Nothing is shared until you finish. If you stop now, Remote help closes and asks again the next time you open it.";

    public static string KeepSettingUpText => "Keep setting up";

    public static string CloseAppText => "Close Remote help";

    public event Action? Completed;

    public IReadOnlyList<Notice> Notices { get; }

    public ICommand Next => _next;

    public string RemainingText => RemainingCount switch
    {
        0 => string.Empty,
        1 => "1 point still needs a tick.",
        var count => $"{count} points still need a tick.",
    };

    private int RemainingCount => Notices.Count(notice => !notice.IsTicked);

    private void OnNoticeChanged(object? sender, PropertyChangedEventArgs args)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RemainingText)));
        _next.RaiseCanExecuteChanged();
    }
}
