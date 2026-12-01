using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Rmb.Host.Servers;

/// <summary>Starts configured MCP servers and owns the Windows job for stdio servers.</summary>
public sealed class ServerSupervisor : IDisposable
{
    private static readonly TimeSpan InitializationLimit = TimeSpan.FromSeconds(15);
    private readonly object _lock = new();
    private WindowsServerJob? _job;
    private bool _disposed;

    /// <summary>Reports an unexpected stdio server stop with its configured name and reason.</summary>
    public event Action<string, string>? ServerStopped;

    public Task<RunningServer> StartAsync(ConfiguredServer server, CancellationToken cancellationToken) =>
        StartAsync(server, new McpClientOptions(), cancellationToken);

    /// <summary>Starts a server with caller-provided MCP handlers and capabilities.</summary>
    public async Task<RunningServer> StartAsync(
        ConfiguredServer server, McpClientOptions clientOptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(InitializationLimit);

        StdioServerProcess? process = null;
        McpClient? client = null;
        HttpClient? httpClient = null;
        var failure = "could not start";
        try
        {
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                deadline.Token.ThrowIfCancellationRequested();
                if (server.Type == "stdio")
                {
                    process = (_job ??= new WindowsServerJob()).Start(server);
                }
            }

            IClientTransport transport;
            if (process is not null)
            {
                transport = new StreamClientTransport(process.Input, process.Output);
            }
            else if (server.Type == "http")
            {
                failure = "could not connect";
                (transport, httpClient) = CreateHttpTransport(server);
            }
            else
            {
                throw new ArgumentException("Unknown server type.");
            }

            failure = "did not initialize";
            // A blocked read on an anonymous pipe can outlive cancellation until the child exits.
            using (deadline.Token.UnsafeRegister(static state => ((StdioServerProcess?)state)?.AbortStartup(), process))
            {
                client = await McpClient.CreateAsync(transport, clientOptions, cancellationToken: deadline.Token).ConfigureAwait(false);
            }
            deadline.Token.ThrowIfCancellationRequested();
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }

            var running = new RunningServer(client, process, httpClient);
            if (process is not null)
            {
                _ = ObserveServerAsync(server.Name, running, process);
            }

            return running;
        }
        catch (Exception exception)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                failure = "initialization was cancelled";
            }
            else if (deadline.IsCancellationRequested || exception is TimeoutException)
            {
                failure = "did not initialize within the time limit";
            }
            else if (exception is Win32Exception windows)
            {
                failure += $" (Windows error {windows.NativeErrorCode.ToString(CultureInfo.InvariantCulture)})";
            }
            else if (IsConnectionRefused(exception))
            {
                failure = "connection refused";
            }

            try
            {
                try
                {
                    if (process is not null)
                    {
                        await process.StopAsync(allowGracefulExit: false).ConfigureAwait(false);
                    }
                }
                finally
                {
                    if (client is not null)
                    {
                        await client.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (Exception)
            {
                failure += " and cleanup failed";
            }
            finally
            {
                httpClient?.Dispose();
            }

            // The SDK, the OS and the server may include configuration values in their errors.
            throw new ServerUnavailableException($"Server '{server.Name}' {failure}.");
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _job?.Dispose();
            _job = null;
        }
    }

    private async Task ObserveServerAsync(string name, RunningServer running, StdioServerProcess process)
    {
        var reason = await process.Stopped.ConfigureAwait(false);
        try
        {
            if (reason is not null)
            {
                ServerStopped?.Invoke(name, reason);
            }
        }
        catch (Exception)
        {
            Trace.TraceError("A configured server stop handler failed.");
        }
        finally
        {
            try
            {
                await running.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                Trace.TraceError("Configured server cleanup failed.");
            }
        }
    }

    private static (HttpClientTransport Transport, HttpClient Client) CreateHttpTransport(ConfiguredServer server)
    {
        if (!Uri.TryCreate(server.Url, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttp ||
            endpoint.Host is not ("127.0.0.1" or "localhost" or "[::1]") || endpoint.UserInfo.Length != 0)
        {
            throw new ArgumentException("A local HTTP endpoint is required.");
        }

        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false };
        if (endpoint.Host == "localhost")
        {
            handler.ConnectCallback = ConnectToLocalhostAsync;
        }

        var httpClient = new HttpClient(handler);
        try
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint,
                Name = server.Name,
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = server.Headers,
            }, httpClient);
            return (transport, httpClient);
        }
        catch
        {
            httpClient.Dispose();
            throw;
        }
    }

    private static async ValueTask<Stream> ConnectToLocalhostAsync(
        SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        // Keep configured headers on the Host even if local name resolution is misconfigured.
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync([IPAddress.IPv6Loopback, IPAddress.Loopback], context.DnsEndPoint.Port, cancellationToken)
                .ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static bool IsConnectionRefused(Exception exception)
    {
        for (Exception? error = exception; error is not null; error = error.InnerException)
        {
            if (error is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
            {
                return true;
            }
        }

        return false;
    }
}
