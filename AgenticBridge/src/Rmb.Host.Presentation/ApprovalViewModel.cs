using System.ComponentModel;
using System.Windows.Input;
using Rmb.Host.Control;

namespace Rmb.Host.Presentation;

public sealed class ApprovalViewModel : INotifyPropertyChanged
{
    private readonly PresentationContext _context = new();
    private readonly TimedPrompt<ApprovalDecision> _prompt;
    private readonly ViewModelCommand _allowOnce;
    private readonly ViewModelCommand _allowUntilDisconnect;
    private readonly ViewModelCommand _allowAlways;
    private readonly ViewModelCommand _deny;
    private string _deniesInText;
    private bool _couldAnswer;

    public ApprovalViewModel(ApprovalRequest request, TimeSpan timeout, TimeProvider clock)
    {
        var device = request.Caller.DeviceName;
        Title = $"{device} wants to {ToolCallText.ApprovalAction(request.Server, request.Tool)}";
        Where = ToolCallText.ApprovalWhere(request.Server, request.Tool, request.WorkingDirectory);
        Details = ToolCallText.Details(request.Server, request.Tool, request.Arguments);
        CanGrant = request.Server != "servers" && request.Scope is not null;
        if (CanGrant && request.Scope is { } scope)
        {
            var names = scope.IsWholeTool ? request.Tool : JoinCommandNames(scope.Commands);
            ScopeText = scope.IsWholeTool
                ? $"Covers every {request.Tool} request from {device}."
                : $"Also covers later {names} commands, nothing else.";
            AllowUntilDisconnectText = $"Allow {names} until {device} disconnects";
            AllowAlwaysText = $"Always allow {names} for {device}";
        }
        else
        {
            ScopeText = "This request can only be allowed once.";
        }

        _prompt = new TimedPrompt<ApprovalDecision>(clock, timeout, ApprovalDecision.Deny);
        _deniesInText = _prompt.DeniesInText;
        _couldAnswer = _prompt.CanAnswer;
        _allowOnce = CreateDecisionCommand(ApprovalDecision.AllowOnce);
        _allowUntilDisconnect = CreateDecisionCommand(ApprovalDecision.AllowUntilDisconnect, requiresScope: true);
        _allowAlways = CreateDecisionCommand(ApprovalDecision.AllowAlways, requiresScope: true);
        _deny = CreateDecisionCommand(ApprovalDecision.Deny);
        _prompt.Changed += () => _context.Run(UpdatePrompt);
        _prompt.Start();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; }

    public string Where { get; }

    public string Details { get; }

    public string DeniesInText => _deniesInText;

    public ICommand AllowOnce => _allowOnce;

    public ICommand AllowUntilDisconnect => _allowUntilDisconnect;

    public ICommand Deny => _deny;

    public bool CanGrant { get; }

    public string ScopeText { get; }

    public string AllowUntilDisconnectText { get; } = string.Empty;

    public string AllowAlwaysText { get; } = string.Empty;

    public ICommand AllowAlways => _allowAlways;

    public Task<ApprovalDecision> Result => _prompt.Result;

    private static string JoinCommandNames(IReadOnlyList<string> commands) =>
        commands.Count == 1 ? commands[0] : $"{string.Join(", ", commands.Take(commands.Count - 1))} and {commands[^1]}";

    private ViewModelCommand CreateDecisionCommand(ApprovalDecision decision, bool requiresScope = false) =>
        new(() => _prompt.Answer(decision), () => (!requiresScope || CanGrant) && _prompt.CanAnswer);

    private void UpdatePrompt()
    {
        var text = _prompt.DeniesInText;
        if (text != _deniesInText)
        {
            _deniesInText = text;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DeniesInText)));
        }

        var canAnswer = _prompt.CanAnswer;
        if (canAnswer != _couldAnswer)
        {
            _couldAnswer = canAnswer;
            _allowOnce.RaiseCanExecuteChanged();
            _allowUntilDisconnect.RaiseCanExecuteChanged();
            _allowAlways.RaiseCanExecuteChanged();
            _deny.RaiseCanExecuteChanged();
        }
    }
}
