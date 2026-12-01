using Rmb.Host.Control;
using Rmb.Host.Core;

namespace Rmb.Host;

internal sealed class ConsoleHostPrompts : IConsoleApprovalPrompt
{
    private readonly Lock _gate = new();
    private readonly Dictionary<long, PendingApproval> _pending = [];
    private readonly Dictionary<ApprovalRequest, (long Number, TaskCompletionSource Completed)> _remembering =
        new(ReferenceEqualityComparer.Instance);
    private PendingPairing? _pairing;
    private long _nextNumber;

    public async Task<bool> AskPairingAsync(PairingRequest request, CancellationToken cancellationToken)
    {
        var pending = new PendingPairing(cancellationToken);
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _pairing = pending;
            Console.WriteLine($"PAIR REQUEST {request.DeviceId} CONFIRM {request.Number} {request.DeviceName}");
        }

        try
        {
            return await pending.Answer.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            lock (_gate)
            {
                if (_pairing == pending)
                {
                    _pairing = null;
                }
            }
        }
    }

    public bool AnswerPairing(bool accept)
    {
        lock (_gate)
        {
            if (_pairing is { } pending && !pending.Cancellation.IsCancellationRequested && pending.Answer.TrySetResult(accept))
            {
                return true;
            }
        }

        Console.Error.WriteLine("There is no pairing request awaiting consent.");
        return false;
    }

    public Task<ApprovalDecision> AskApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken) =>
        AskApprovalAsync(request, cancellationToken, CancellationToken.None);

    public async Task<ApprovalDecision> AskApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken,
        CancellationToken callCancellation)
    {
        var pending = new PendingApproval(request, cancellationToken);
        long number;
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            number = ++_nextNumber;
            _pending.Add(number, pending);
            Console.WriteLine($"APPROVAL {number} {request.Caller.DeviceId} {request.Server} {request.Tool} {request.Arguments}");
        }

        using var registration = cancellationToken.Register(() => Cancel(number, callCancellation));
        return await pending.Answer.Task;
    }

    public Task AnswerAsync(long number, ApprovalDecision decision)
    {
        lock (_gate)
        {
            if (!_pending.TryGetValue(number, out var pending) || pending.Cancellation.IsCancellationRequested)
            {
                Console.Error.WriteLine($"No approval {number} is awaiting an answer.");
                return Task.CompletedTask;
            }

            _pending.Remove(number);
            if (decision == ApprovalDecision.AllowAlways && pending.Request.Scope is not null)
            {
                var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _remembering.Add(pending.Request, (number, completed));
                pending.Answer.SetResult(decision);
                return completed.Task;
            }

            var outcome = decision switch
            {
                ApprovalDecision.AllowOnce or ApprovalDecision.AllowAlways => "ALLOWED once",
                ApprovalDecision.AllowUntilDisconnect => pending.Request.Scope is null ? "ALLOWED once" : "ALLOWED session",
                _ => "DENIED owner",
            };
            Console.WriteLine($"APPROVAL {number} {outcome}");
            pending.Answer.SetResult(decision);
            return Task.CompletedTask;
        }
    }

    public void FinishApproval(ApprovalRequest request, IReadOnlyList<ApprovalRule>? addedRules)
    {
        lock (_gate)
        {
            if (!_remembering.Remove(request, out var remembered))
            {
                return;
            }

            try
            {
                if (addedRules is null)
                {
                    Console.Error.WriteLine($"Approval {remembered.Number} did not save rules.");
                    return;
                }

                foreach (var rule in addedRules)
                {
                    Console.WriteLine($"RULE ADDED {rule.Id} {rule.Server} {rule.Tool} {rule.Command ?? "*"}");
                }

                Console.WriteLine($"APPROVAL {remembered.Number} ALLOWED always");
            }
            finally
            {
                remembered.Completed.SetResult();
            }
        }
    }

    private void Cancel(long number, CancellationToken callCancellation)
    {
        lock (_gate)
        {
            if (_pending.Remove(number, out var pending))
            {
                if (!callCancellation.IsCancellationRequested)
                {
                    Console.WriteLine($"APPROVAL {number} DENIED timeout");
                }

                pending.Answer.SetCanceled(pending.Cancellation);
            }
        }
    }

    private sealed record PendingApproval(ApprovalRequest Request, CancellationToken Cancellation)
    {
        public TaskCompletionSource<ApprovalDecision> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record PendingPairing(CancellationToken Cancellation)
    {
        public TaskCompletionSource<bool> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
