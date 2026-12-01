using System.Net.WebSockets;
using System.Text.Json;

namespace Rmb.RelayClient;

public sealed class RelayClient : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly Task _run;
    private TaskCompletionSource<RelaySession> _connected = NewConnectionSignal();

    private RelayClient(
        Uri relayUrl, DeviceIdentity identity, string deviceName,
        Func<RelaySession, RelayEvent, CancellationToken, ValueTask> onEvent, Action<string> report)
    {
        _run = RunAsync(relayUrl, identity, deviceName, onEvent, report);
    }

    public static RelayClient Start(
        Uri relayUrl, DeviceIdentity identity, string deviceName,
        Func<RelaySession, RelayEvent, CancellationToken, ValueTask> onEvent, Action<string> report)
    {
        ValidateSettings(relayUrl, deviceName);
        return new RelayClient(relayUrl, identity, deviceName, onEvent, report);
    }

    public static void ValidateSettings(Uri relayUrl, string deviceName)
    {
        ArgumentNullException.ThrowIfNull(relayUrl);
        if (!relayUrl.IsAbsoluteUri || relayUrl.Scheme is not ("ws" or "wss"))
        {
            throw new ArgumentException("The relay URL must be an absolute ws or wss URL.", nameof(relayUrl));
        }

        if (deviceName is null || deviceName.EnumerateRunes().Count() is < 1 or > 64)
        {
            throw new ArgumentException("The device name must contain 1 to 64 characters.", nameof(deviceName));
        }
    }

    public Task<RelaySession> WaitUntilConnectedAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return _connected.Task.WaitAsync(cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _run;
        }
        finally
        {
            _stop.Dispose();
        }
    }

    private async Task RunAsync(
        Uri relayUrl, DeviceIdentity identity, string deviceName,
        Func<RelaySession, RelayEvent, CancellationToken, ValueTask> onEvent, Action<string> report)
    {
        var cancellationToken = _stop.Token;
        var delay = TimeSpan.FromSeconds(1);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var session = new RelaySession(cancellationToken);
                var authenticated = false;
                try
                {
                    using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        deadline.CancelAfter(TimeSpan.FromSeconds(10));
                        await session.AuthenticateAsync(relayUrl, identity, deviceName, deadline.Token);
                    }

                    authenticated = true;
                    delay = TimeSpan.FromSeconds(1);
                    lock (_gate)
                    {
                        _connected.SetResult(session);
                    }

                    await onEvent(session, new RelayEvent.Connected(), cancellationToken);
                    await session.ReadEventsAsync(onEvent, cancellationToken);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    report("The relay connection timed out.");
                }
                catch (Exception exception) when (exception is IOException or WebSocketException or JsonException
                    or FormatException or KeyNotFoundException or InvalidOperationException)
                {
                    report($"Relay connection ended. {exception.Message}");
                }
                finally
                {
                    session.End();
                    if (authenticated)
                    {
                        lock (_gate)
                        {
                            _connected = NewConnectionSignal();
                        }

                        await onEvent(session, new RelayEvent.Disconnected(), cancellationToken);
                    }
                }

                await Task.Delay(delay, cancellationToken);
                delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal application shutdown.
        }
        finally
        {
            lock (_gate)
            {
                _connected.TrySetCanceled(cancellationToken);
            }
        }
    }

    private static TaskCompletionSource<RelaySession> NewConnectionSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

