using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Rmb.Bridge.Routing;
using Rmb.Tunnel;

namespace Rmb.Bridge.App;

/// <summary>Controls the running service from the desktop without replacing its relay or named pipe.</summary>
internal sealed class BridgeSession(
    string directory, BridgeServer bridge, BridgeTargets targets, PairedTargetStore store, BridgePairing pairing)
    : IAsyncDisposable
{
    private readonly SemaphoreSlim _endpointChanges = new(1);
    private readonly Lock _settingsChanges = new();
    private WebApplication? _http;
    private bool _disposed;

    internal string? HttpUrl { get; private set; }

    internal BridgePairing Pairing => pairing;

    internal bool ChatWithOwners => bridge.OfferChatInstructions;

    internal string ImageFolder => bridge.Images?.Folder ?? BridgeImageSettings.Read(directory);

    internal BridgeChatLog ChatLog => targets.ChatLog;

    internal (PairedTarget Target, bool Online, int PendingApprovals, bool? UsesChat)[] Snapshot() => targets.Snapshot();

    internal (PairedTarget Target, IReadOnlyList<ChatEntry> Entries)? ReadChat(string alias) => targets.ReadChat(alias);

    internal (PairedTarget Target, IReadOnlyList<ChatEntry> Entries)? ReadChatForPeer(string deviceId) => targets.ReadChatForPeer(deviceId);

    internal void SetChat(bool on)
    {
        lock (_settingsChanges)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (ChatWithOwners != on)
            {
                BridgeChatSettings.Write(directory, on);
                targets.SetChat(bridge, on);
            }
        }
    }

    /// <summary>Saves another transfer folder and uses it from the next copy; returns why it can't be used, or null.</summary>
    internal string? SetImageFolder(string folder)
    {
        lock (_settingsChanges)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (BridgeImageSettings.Check(folder) is { } problem)
            {
                return problem;
            }

            try
            {
                BridgeImageSettings.Write(directory, folder);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                return $"Could not save the folder. {exception.Message}";
            }

            if (bridge.Images is { } images)
            {
                images.Folder = folder;
            }

            return null;
        }
    }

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
            lock (_settingsChanges)
            {
                _disposed = true;
            }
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
