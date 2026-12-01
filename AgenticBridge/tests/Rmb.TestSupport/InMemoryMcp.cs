using System.IO.Pipelines;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Rmb.TestSupport;

/// <summary>Runs an MCP server and a connected client in memory, joined by two pipes.</summary>
public sealed class InMemoryMcp : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serverRun;

    private InMemoryMcp(McpClient client, Task serverRun)
    {
        Client = client;
        _serverRun = serverRun;
    }

    public McpClient Client { get; }

    public static async Task<InMemoryMcp> StartAsync(McpServerOptions serverOptions, CancellationToken cancellationToken, McpClientOptions? clientOptions = null)
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();

        var serverTransport = new StreamServerTransport(
            inputStream: clientToServer.Reader.AsStream(),
            outputStream: serverToClient.Writer.AsStream());
        var server = McpServer.Create(serverTransport, serverOptions);

        var stopSource = new CancellationTokenSource();
        var serverRun = server.RunAsync(stopSource.Token);

        var clientTransport = new StreamClientTransport(
            serverInput: clientToServer.Writer.AsStream(),
            serverOutput: serverToClient.Reader.AsStream());
        var client = await McpClient.CreateAsync(clientTransport, clientOptions, cancellationToken: cancellationToken);

        var connection = new InMemoryMcp(client, serverRun);
        connection._stop.Token.Register(stopSource.Cancel);
        return connection;
    }

    public static McpServerOptions ServerWithTools(params McpServerTool[] tools)
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "test-server", Version = "1.0" },
            ToolCollection = [],
        };
        foreach (var tool in tools)
        {
            options.ToolCollection.Add(tool);
        }

        return options;
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        _stop.Cancel();
        try
        {
            await _serverRun;
        }
        catch (OperationCanceledException)
        {
            // Expected when the server is stopped.
        }

        _stop.Dispose();
    }
}
