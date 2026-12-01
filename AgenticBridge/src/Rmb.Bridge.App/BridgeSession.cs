using Microsoft.AspNetCore.Builder;
using Rmb.Bridge.Routing;

namespace Rmb.Bridge.App;

/// <summary>Controls the running service from the desktop without replacing its relay or named pipe.</summary>
internal sealed class BridgeSession(
    string directory, BridgeServer bridge, BridgeTargets targets, PairedTargetStore store, BridgePairing pairing)
    : IAsyncDisposable
{
    private readonly SemaphoreSlim _endpointChanges = new(1);
    private WebApplication? _http;
    private bool _disposed;

    internal string? HttpUrl { get; private set; }

    internal BridgePairing Pairing => pairing;

    internal (PairedTarget Target, bool Online, int PendingApprovals)[] Snapshot() => targets.Snapshot();

    internal Task ReloadAsync(CancellationToken cancellationToken) => targets.ReloadAsync(bridge, cancellationToken);

    internal async Task RenameAsync(string alias, string newAlias, CancellationToken cancellationToken)
    {
        if (newAlias.Length is < 1 or > 8
            || newAlias.Any(character => character is not (>= 'a' and <= 'z' or >= '0' and <= '9')))
        {
            throw new ArgumentException("Use 1–8 lowercase letters or digits for the short name.");
        }

        await store.RenameAsync(alias, newAlias, cancellationToken).ConfigureAwait(false);
        await ReloadAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task StartHttpAsync(HttpEndpointSettings settings, CancellationToken cancellationToken)
    {
        var endpoint = BridgeHttpEndpoint.Create(bridge, settings);
        try
        {
            await endpoint.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await endpoint.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _http = endpoint;
        HttpUrl = $"http://{settings.LoopbackHost}{BridgeHttpEndpoint.Path}";
    }

    internal async Task<(string Url, string Token)> EnableHttpAsync(CancellationToken cancellationToken)
    {
        await _endpointChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_http is not null)
            {
                throw new InvalidOperationException("The local HTTP endpoint is already running.");
            }

            var (settings, token) = HttpEndpointSettings.Create(directory, port: null);
            await StartHttpAsync(settings, cancellationToken).ConfigureAwait(false);
            try
            {
                settings.Save(directory);
            }
            catch
            {
                await StopHttpAsync().ConfigureAwait(false);
                throw;
            }

            return (HttpUrl!, token);
        }
        finally
        {
            _endpointChanges.Release();
        }
    }

    internal async Task DisableHttpAsync()
    {
        await _endpointChanges.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            HttpEndpointSettings.Disable(directory);
            await StopHttpAsync().ConfigureAwait(false);
        }
        finally
        {
            _endpointChanges.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _endpointChanges.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            await StopHttpAsync().ConfigureAwait(false);
        }
        finally
        {
            _endpointChanges.Release();
        }
    }

    private async Task StopHttpAsync()
    {
        if (_http is not { } endpoint)
        {
            return;
        }

        _http = null;
        HttpUrl = null;
        try
        {
            await endpoint.StopAsync().ConfigureAwait(false);
        }
        finally
        {
            await endpoint.DisposeAsync().ConfigureAwait(false);
        }
    }
}
