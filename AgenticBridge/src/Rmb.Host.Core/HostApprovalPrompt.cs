using System.Collections.Concurrent;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Host.Control;

namespace Rmb.Host.Core;

// The console distinguishes approval deadlines from remote cancellation and reports saves to the owner.
internal interface IConsoleApprovalPrompt : IHostPrompts
{
    Task<ApprovalDecision> AskApprovalAsync(ApprovalRequest request, CancellationToken approvalCancellation,
        CancellationToken callCancellation);

    void FinishApproval(ApprovalRequest request, IReadOnlyList<ApprovalRule>? addedRules);
}

internal sealed class HostApprovalPrompt(IHostPrompts prompts, Action<int> pendingChanged, IGrantScopes scopes,
    ApprovalRuleStore rules, string defaultTerminalDirectory, Func<bool> runWithoutAsking, UnattendedStore unattended) : IHostedApprovalPrompt
{
    private readonly AsyncLocal<(CancellationToken Cancellation, SessionApprovals? Approvals)> _call = new();
    private readonly ConcurrentDictionary<ApprovalRequest, ApprovalRequest> _consoleRequests = new(ReferenceEqualityComparer.Instance);

    public IGrantScopes GrantScopes => scopes;

    public ApprovalRuleStore RuleStore => rules;

    public bool RunWithoutAsking => runWithoutAsking();

    public bool RunsUnattended(string deviceId, string server) => unattended.Covers(deviceId, server);

    public async ValueTask<CallToolResult> RunCallAsync(
        McpRequestHandler<CallToolRequestParams, CallToolResult> handler,
        RequestContext<CallToolRequestParams> request, SessionApprovals? approvals, OwnerChat? chat,
        CancellationToken cancellationToken)
    {
        _call.Value = (cancellationToken, approvals);
        var result = await handler(request, cancellationToken).ConfigureAwait(false);
        return chat?.AttachWaiting(result) ?? result;
    }

    public async Task<ApprovalDecision> AskAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var describedRequest = TerminalApproval.WithWorkingDirectory(request, defaultTerminalDirectory);
        var call = _call.Value;
        if (call.Approvals?.TryOpen() == false)
        {
            throw new InvalidOperationException("This secure session already has the maximum number of approval prompts open.");
        }

        pendingChanged(1);
        try
        {
            if (prompts is IConsoleApprovalPrompt consolePrompt)
            {
                // The console matches completion to the exact request instance it received.
                _consoleRequests[request] = describedRequest;
                return await consolePrompt.AskApprovalAsync(describedRequest, cancellationToken, call.Cancellation)
                    .WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return await prompts.AskApprovalAsync(describedRequest, cancellationToken).WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            pendingChanged(-1);
            call.Approvals?.Close();
        }
    }

    public void FinishApproval(ApprovalRequest request, IReadOnlyList<ApprovalRule>? addedRules)
    {
        if (prompts is IConsoleApprovalPrompt consolePrompt && _consoleRequests.TryRemove(request, out var describedRequest))
        {
            consolePrompt.FinishApproval(describedRequest, addedRules);
        }
    }
}
