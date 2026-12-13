using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>R22 (DEV-020): a shared server's tools come back without a new session. Contract M3m-C1 §3, §5.</summary>
[Collection(RelayCollection.Name)]
public sealed class ServerReopenEndToEndTests(RelayContainer relay) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;

    private readonly List<TestChain> _chains = [];
    private readonly List<Process> _started = [];
    private readonly string _files = Directory.CreateTempSubdirectory("rmb-reopen-files-").FullName;
    private ConsoleProcess? _service;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string PidFile => Path.Combine(_files, "pid.txt");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_REOPEN_40_a_stopped_stdio_server_comes_back_by_itself_in_the_same_session()
    {
        var changed = new SemaphoreSlim(0);
        var (chain, client) = await StartAsync(new Dictionary<string, object?>
        {
            ["name"] = "fixture",
            ["type"] = "stdio",
            ["command"] = RepositoryPaths.FeatureServer,
            ["env"] = new Dictionary<string, string> { ["RMB_FIXTURE_PID_FILE"] = PidFile },
        }, changed);
        await WaitUntilAsync(async () => (await ToolNamesAsync(client)).Contains("annapc_fixture_echo"), Wait, "the fixture's tools");
        var firstPid = await ReadPidAsync();
        var sessions = SessionsOpened(chain);
        File.Delete(PidFile);
        Drain(changed);

        using (var fixture = Process.GetProcessById(firstPid))
        {
            fixture.Kill(entireProcessTree: true);
        }

        await _service!.WaitForLineAsync("^TARGET annapc SERVER fixture down$", Wait);
        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(15), Ct), "No tools/list_changed reached the AI app when the server stopped");
        Assert.DoesNotContain("annapc_fixture_echo", await ToolNamesAsync(client));
        Drain(changed);

        await _service.WaitForLineAsync("^TARGET annapc SERVER fixture up$", TimeSpan.FromSeconds(30));
        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(15), Ct), "No tools/list_changed reached the AI app when the server came back");
        Assert.Contains("annapc_fixture_echo", await ToolNamesAsync(client));
        var echo = await client.CallToolAsync("annapc_fixture_echo", new Dictionary<string, object?> { ["text"] = "back" }, cancellationToken: Ct);
        Assert.Equal("echo: back", ToolResults.Text(echo));
        Assert.NotEqual(firstPid, await ReadPidAsync());

        Assert.Equal(sessions, SessionsOpened(chain));
    }

    [Fact]
    public async Task T_REOPEN_41_a_server_that_was_down_when_the_session_started_appears_when_it_works()
    {
        var port = FreePort();
        var (chain, client) = await StartAsync(new Dictionary<string, object?>
        {
            ["name"] = "web",
            ["type"] = "http",
            ["url"] = $"http://127.0.0.1:{port}/mcp",
        });
        await chain.Host!.WaitForLineAsync("^SERVER UNAVAILABLE web ", Wait);
        Assert.DoesNotContain(await ToolNamesAsync(client), name => name.StartsWith("annapc_web_", StringComparison.Ordinal));
        var sessions = SessionsOpened(chain);

        var fixture = Process.Start(new ProcessStartInfo(RepositoryPaths.FeatureServer, ["--http", port.ToString()])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        _started.Add(fixture);
        await WaitForPortAsync(port);

        await _service!.WaitForLineAsync("^TARGET annapc SERVER web up$", TimeSpan.FromSeconds(45));
        Assert.Contains("annapc_web_echo", await ToolNamesAsync(client));
        var echo = await client.CallToolAsync("annapc_web_echo", new Dictionary<string, object?> { ["text"] = "late" }, cancellationToken: Ct);
        Assert.Equal("echo: late", ToolResults.Text(echo));

        Assert.Equal(sessions, SessionsOpened(chain));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var chain in _chains)
        {
            await chain.DisposeAsync();
        }

        if (_service is not null)
        {
            await _service.DisposeAsync();
        }

        foreach (var process in _started)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            process.Dispose();
        }

        try
        {
            Directory.Delete(_files, recursive: true);
        }
        catch (IOException)
        {
            // A process may hold a file for a moment.
        }
    }

    private async Task<(TestChain Chain, McpClient Client)> StartAsync(Dictionary<string, object?> server, SemaphoreSlim? changed = null)
    {
        var chain = new TestChain(relay.RelayUrl, "annapc",
            extraHostSettings: new Dictionary<string, object?> { ["servers"] = new[] { server } });
        _chains.Add(chain);
        await chain.StartHostAsync();
        await chain.PairAsync();

        // The shim uses this already running service for the same data folder; its console lines are the Bridge's side.
        _service = ConsoleProcess.Start(TestChain.BridgeExecutable, "serve", "--data-dir", chain.BridgeData);
        McpClientOptions? options = null;
        if (changed is not null)
        {
            options = new McpClientOptions();
            options.Handlers.NotificationHandlers = [new(NotificationMethods.ToolListChangedNotification, (_, _) =>
            {
                changed.Release();
                return ValueTask.CompletedTask;
            })];
        }

        var client = await chain.ConnectThroughShimAsync(options);
        await chain.ReadHelloUntilItWorksAsync(client, Wait);
        return (chain, client);
    }

    private static async Task<HashSet<string>> ToolNamesAsync(McpClient client) =>
        (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToHashSet(StringComparer.Ordinal);

    private static int SessionsOpened(TestChain chain) =>
        chain.Host!.DrainOutput().Count(line => line.StartsWith("SESSION OPEN ", StringComparison.Ordinal));

    private static void Drain(SemaphoreSlim signal)
    {
        while (signal.Wait(0))
        {
        }
    }

    private async Task<int> ReadPidAsync()
    {
        await WaitUntilAsync(() => Task.FromResult(File.Exists(PidFile)), TimeSpan.FromSeconds(10), "the fixture's PID file");
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return int.Parse(await File.ReadAllTextAsync(PidFile, Ct));
            }
            catch (Exception exception) when (exception is IOException or FormatException && attempt < 20)
            {
                // The fixture may still be writing the file.
                await Task.Delay(100, Ct);
            }
        }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan limit, string what)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(stopwatch.Elapsed < limit, "Timed out waiting for " + what);
            await Task.Delay(200, Ct);
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitForPortAsync(int port)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, Ct);
                return;
            }
            catch (SocketException) when (stopwatch.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(200, Ct);
            }
        }
    }
}
