using ModelContextProtocol.Client;

namespace Rmb.Host.Servers;

/// <summary>A started server and the MCP client connected to it.</summary>
public sealed class RunningServer : IAsyncDisposable
{
    private readonly object _lock = new();
    private readonly StdioServerProcess? _process;
    private readonly HttpClient? _httpClient;
    private Task? _disposal;

    internal RunningServer(McpClient client, StdioServerProcess? process, HttpClient? httpClient)
    {
        Client = client;
        _process = process;
        _httpClient = httpClient;
    }

    public McpClient Client { get; }

    public int? ProcessId => _process?.Id;

    public ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            return new ValueTask(_disposal ??= DisposeServerAsync());
        }
    }

    private async Task DisposeServerAsync()
    {
        // Close stdin and start the grace period before waiting for the MCP transport to shut down.
        var stop = _process?.StopAsync(allowGracefulExit: true);
        try
        {
            await Client.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _httpClient?.Dispose();
            if (stop is not null)
            {
                await stop.ConfigureAwait(false);
            }
        }
    }
}
