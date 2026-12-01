using System.ComponentModel;
using System.Text.RegularExpressions;

namespace Rmb.Bridge.Presentation;

/// <summary>Outcome of a pairing attempt, including the reason for a refusal.</summary>
public sealed record PairOutcome(bool Paired, string? Reason);

/// <summary>Claims a code for an alias and reports the number to compare with the owner.</summary>
public delegate Task<PairOutcome> PairFunction(string code, string alias, IProgress<string> confirmationNumber, CancellationToken cancellationToken);

public sealed partial class AddPcViewModel(PairFunction pair) : INotifyPropertyChanged
{
    private string _code = string.Empty;
    private string _alias = string.Empty;
    private string _confirmText = string.Empty;
    private string _resultText = string.Empty;
    private ConfirmationProgress? _activePairing;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Code
    {
        get => _code;
        set => SetInput(ref _code, value, nameof(Code));
    }

    public string Alias
    {
        get => _alias;
        set => SetInput(ref _alias, value, nameof(Alias));
    }

    public bool CanPair => _activePairing is null && PairingCodePattern().IsMatch(NormalizedCode) && AliasPattern().IsMatch(Alias);

    public string ConfirmText => _confirmText;

    public string ResultText => _resultText;

    private string NormalizedCode => string.Concat(Code.Where(character => !char.IsWhiteSpace(character)));

    public async Task PairAsync(CancellationToken cancellationToken)
    {
        if (!CanPair)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var code = NormalizedCode;
        var alias = Alias;
        var progress = new ConfirmationProgress(this, SynchronizationContext.Current);
        _activePairing = progress;
        try
        {
            Notify(nameof(CanPair));
            SetText(ref _confirmText, string.Empty, nameof(ConfirmText));
            SetText(ref _resultText, string.Empty, nameof(ResultText));

            var outcome = await pair(code, alias, progress, cancellationToken);
            SetText(ref _resultText, Describe(outcome), nameof(ResultText));
        }
        finally
        {
            _activePairing = null;
            if (CanPair)
            {
                Notify(nameof(CanPair));
            }
        }
    }

    private void SetInput(ref string field, string value, string propertyName)
    {
        // A binding can supply null when clearing a field.
        value ??= string.Empty;
        if (field == value)
        {
            return;
        }

        var couldPair = CanPair;
        field = value;
        Notify(propertyName);
        if (couldPair != CanPair)
        {
            Notify(nameof(CanPair));
        }
    }

    private void SetText(ref string field, string value, string propertyName)
    {
        if (field != value)
        {
            field = value;
            Notify(propertyName);
        }
    }

    private void Notify(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static string Describe(PairOutcome outcome) => outcome.Paired ? "Paired" : outcome.Reason switch
    {
        "unknown" => "That code doesn't exist. Check the digits.",
        "expired" => "That code has expired. Ask for a new one.",
        "used" or "invalidated" or "owner_offline" => "Their PC isn't connected right now.",
        "denied" => "They declined.",
        "rate_limited" => "Too many tries. Wait a while and try again.",
        "timeout" => "Pairing timed out. Ask for a new code.",
        _ => "Could not pair. Try again.",
    };

    [GeneratedRegex(@"\A[0-9]{8}\z")]
    private static partial Regex PairingCodePattern();

    [GeneratedRegex(@"\A[a-z0-9]{1,8}\z")]
    private static partial Regex AliasPattern();

    private sealed class ConfirmationProgress(AddPcViewModel viewModel, SynchronizationContext? context) : IProgress<string>
    {
        public void Report(string number)
        {
            if (context is null || ReferenceEquals(context, SynchronizationContext.Current))
            {
                ShowNumber(number);
            }
            else
            {
                context.Send(_ => ShowNumber(number), null);
            }
        }

        private void ShowNumber(string number)
        {
            if (!ReferenceEquals(viewModel._activePairing, this))
            {
                return;
            }

            // The pairing service returns six ASCII digits. Keep their leading zeros.
            var formatted = number is { Length: 6 } ? number.Insert(3, " ") : number;
            viewModel.SetText(ref viewModel._confirmText, $"Tell them this number: {formatted}", nameof(ConfirmText));
        }
    }
}
