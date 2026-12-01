using System.ComponentModel;
using System.Windows.Input;
using Rmb.Host.Core;
using Rmb.RelayClient;

namespace Rmb.Host.Presentation;

public sealed class PairingViewModel : INotifyPropertyChanged
{
    private readonly TimeProvider _clock;
    private readonly PresentationContext _context = new();
    private readonly ViewModelCommand _accept;
    private readonly ViewModelCommand _deny;
    private Countdown? _codeCountdown;
    private PairingCode? _currentCode;
    private string _codeText = string.Empty;
    private string _codeToCopy = string.Empty;
    private string _timeLeftText = string.Empty;
    private string _requestTitle = string.Empty;
    private string _numberText = string.Empty;
    private string _deniesInText = string.Empty;
    private TimedPrompt<bool>? _requestPrompt;
    private bool _couldAnswer;
    private bool _couldCopyCode;

    public PairingViewModel(TimeProvider clock)
    {
        _clock = clock;
        _accept = new ViewModelCommand(() => _requestPrompt?.Answer(true), () => CanAnswer);
        _deny = new ViewModelCommand(() => _requestPrompt?.Answer(false), () => CanAnswer);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string CodeText => _codeText;

    /// <summary>The code's digits for the clipboard.</summary>
    public string CodeToCopy => _codeToCopy;

    public bool CanCopyCode =>
        _codeToCopy.Length != 0 && _currentCode is { } code && code.ExpiresAt > _clock.GetUtcNow();

    public string TimeLeftText => _timeLeftText;

    public string RequestTitle => _requestTitle;

    public string NumberText => _numberText;

    public string DeniesInText => _deniesInText;

    public ICommand Accept => _accept;

    public ICommand Deny => _deny;

    private bool CanAnswer => _requestPrompt?.CanAnswer == true;

    public void ShowCode(PairingCode code)
    {
        _codeCountdown?.Dispose();

        var countdown = new Countdown(_clock, () => code.ExpiresAt - _clock.GetUtcNow(),
            () => _context.Run(() => UpdateCodeTime(code)));
        _codeCountdown = countdown;
        _currentCode = code;
        _codeToCopy = string.Concat(code.Code.Where(character => !char.IsWhiteSpace(character)));
        UpdateText(ref _codeText, GroupDigits(_codeToCopy, 4), nameof(CodeText));
        // A new offer resets the copy feedback even if the digits repeat.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CodeToCopy)));
        UpdateCodeTime(code);
        countdown.Start();
    }

    public void ClearCode()
    {
        _codeCountdown?.Dispose();
        _codeCountdown = null;
        _currentCode = null;
        UpdateText(ref _codeToCopy, string.Empty, nameof(CodeToCopy));
        UpdateText(ref _codeText, string.Empty, nameof(CodeText));
        UpdateText(ref _timeLeftText, string.Empty, nameof(TimeLeftText));
        UpdateCanCopyCode();
    }

    public async Task<bool> ShowRequestAsync(PairingRequest request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var previous = _requestPrompt;
        var prompt = new TimedPrompt<bool>(_clock, timeout, denied: false);
        _requestPrompt = prompt;
        prompt.Changed += () => _context.Run(() => UpdateRequest(prompt));
        previous?.Answer(false);

        using var registration = cancellationToken.UnsafeRegister(static state => ((TimedPrompt<bool>)state!).Answer(false), prompt);
        UpdateText(ref _requestTitle, $"{request.DeviceName} wants to connect", nameof(RequestTitle));
        UpdateText(ref _numberText, GroupDigits(request.Number, 3), nameof(NumberText));
        UpdateRequest(prompt);
        prompt.Start();
        return await prompt.Result.ConfigureAwait(false);
    }

    private void UpdateCodeTime(PairingCode code)
    {
        if (!ReferenceEquals(code, _currentCode))
        {
            return;
        }

        var remaining = code.ExpiresAt - _clock.GetUtcNow();
        var text = remaining <= TimeSpan.Zero ? "This code has expired." : $"{Countdown.Format(remaining)} left";
        UpdateText(ref _timeLeftText, text, nameof(TimeLeftText));
        UpdateCanCopyCode();
    }

    private void UpdateCanCopyCode()
    {
        var canCopy = CanCopyCode;
        if (_couldCopyCode != canCopy)
        {
            _couldCopyCode = canCopy;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanCopyCode)));
        }
    }

    private void UpdateRequest(TimedPrompt<bool> prompt)
    {
        if (!ReferenceEquals(prompt, _requestPrompt))
        {
            return;
        }

        UpdateText(ref _deniesInText, prompt.DeniesInText, nameof(DeniesInText));
        var canAnswer = CanAnswer;
        if (_couldAnswer != canAnswer)
        {
            _couldAnswer = canAnswer;
            _accept.RaiseCanExecuteChanged();
            _deny.RaiseCanExecuteChanged();
        }
    }

    private void UpdateText(ref string field, string text, string propertyName)
    {
        if (field != text)
        {
            field = text;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    private static string GroupDigits(string text, int groupSize) =>
        text.Length == 2 * groupSize ? text.Insert(groupSize, " ") : text;
}
