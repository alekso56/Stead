using System.Windows;
using System.Windows.Threading;
using Rmb.Host.App.Views;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;

namespace Rmb.Host.App;

internal sealed class DesktopPrompts(
    Dispatcher dispatcher,
    HostSettings settings,
    TimeProvider clock,
    Action<Window> applyTheme,
    Action promptOpening) : IHostPrompts
{
    public Task<bool> AskPairingAsync(PairingRequest request, CancellationToken cancellationToken) =>
        dispatcher.InvokeAsync(() => ShowPairingAsync(request, cancellationToken), DispatcherPriority.Normal, cancellationToken)
            .Task.Unwrap();

    public Task<ApprovalDecision> AskApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken) =>
        dispatcher.InvokeAsync(() => ShowApprovalAsync(request, cancellationToken), DispatcherPriority.Normal, cancellationToken)
            .Task.Unwrap();

    private async Task<bool> ShowPairingAsync(PairingRequest request, CancellationToken cancellationToken)
    {
        var pairing = new PairingViewModel(clock);
        var timeout = TimeSpan.FromSeconds(Math.Min(settings.ConsentTimeoutSeconds, 180));
        var answer = pairing.ShowRequestAsync(request, timeout, cancellationToken);
        return await ShowUntilAnsweredAsync(new PairRequestWindow(pairing), answer, cancellationToken);
    }

    private async Task<ApprovalDecision> ShowApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        var approval = new ApprovalViewModel(request, TimeSpan.FromSeconds(settings.ApprovalTimeoutSeconds), clock);
        return await ShowUntilAnsweredAsync(new ApprovalWindow(approval), approval.Result, cancellationToken);
    }

    private async Task<T> ShowUntilAnsweredAsync<T>(Window window, Task<T> answer, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            promptOpening();
            applyTheme(window);
            window.Show();
            return await answer.WaitAsync(cancellationToken);
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
        }
    }
}
