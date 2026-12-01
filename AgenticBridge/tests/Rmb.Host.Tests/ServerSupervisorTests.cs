using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Rmb.Host.Servers;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>R6, S13, S16: configured stdio and HTTP servers on the Host. Contract M2c-C1 §1.2.</summary>
public sealed class ServerSupervisorTests : IAsyncLifetime
{
    private const string PlantedKey = "sk-PlantedConfigKey0123456789abcdef";
    private const string PlantedArgument = "--token=PlantedArgumentValue77";

    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-servers-").FullName;
    private readonly List<Process> _started = [];
    private ServerSupervisor _supervisor = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string PidFile => Path.Combine(_workspace, "pid.txt");

    public ValueTask InitializeAsync()
    {
        _supervisor = new ServerSupervisor();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task T_R6_07_a_stdio_server_starts_with_its_environment_and_its_tools_work()
    {
        await using var server = await _supervisor.StartAsync(Fixture(), Ct);

        var echo = await server.Client.CallToolAsync("echo", new Dictionary<string, object?> { ["text"] = "hi" }, cancellationToken: Ct);
        var env = await server.Client.CallToolAsync("env_check", new Dictionary<string, object?> { ["name"] = "RMB_PLANTED_KEY" }, cancellationToken: Ct);

        Assert.Equal("echo: hi", ToolResults.Text(echo));
        Assert.Equal("set", ToolResults.Text(env));
        Assert.NotNull(server.ProcessId);
        Assert.Equal(server.ProcessId, await ReadPidAsync());
    }

    [Fact]
    public async Task T_R6_08_a_local_http_server_is_reached_with_its_headers()
    {
        var port = FreePort();
        var fixture = Process.Start(new ProcessStartInfo(RepositoryPaths.FeatureServer, ["--http", port.ToString()])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        _started.Add(fixture);
        await WaitForPortAsync(port);

        await using var server = await _supervisor.StartAsync(
            new ConfiguredServer("web", "http", Url: $"http://127.0.0.1:{port}/mcp", Headers: new() { ["Authorization"] = "Bearer " + PlantedKey }),
            Ct);
        var echo = await server.Client.CallToolAsync("echo", new Dictionary<string, object?> { ["text"] = "over http" }, cancellationToken: Ct);

        Assert.Equal("echo: over http", ToolResults.Text(echo));
        Assert.Null(server.ProcessId);
    }

    [Fact]
    public async Task T_S13_01_disposing_a_running_server_ends_its_process()
    {
        var server = await _supervisor.StartAsync(Fixture(), Ct);
        var pid = server.ProcessId!.Value;

        await server.DisposeAsync();

        await AssertExitedAsync(pid, TimeSpan.FromSeconds(8));
    }

    [Fact]
    public async Task T_S13_02_disposing_the_supervisor_ends_every_process_in_its_job()
    {
        var first = await _supervisor.StartAsync(Fixture("first"), Ct);
        var second = await _supervisor.StartAsync(Fixture("second"), Ct);
        int[] pids = [first.ProcessId!.Value, second.ProcessId!.Value];

        _supervisor.Dispose();

        foreach (var pid in pids)
        {
            await AssertExitedAsync(pid, TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task T_S13_03_a_server_over_its_memory_limit_is_stopped_and_reported()
    {
        var stopped = new TaskCompletionSource<(string Name, string Reason)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _supervisor.ServerStopped += (name, reason) => stopped.TrySetResult((name, reason));
        await using var server = await _supervisor.StartAsync(Fixture() with { MemoryLimitMb = 150 }, Ct);
        var pid = server.ProcessId!.Value;

        var call = server.Client.CallToolAsync("allocate", new Dictionary<string, object?> { ["megabytes"] = 600 }, cancellationToken: Ct).AsTask();
        var (name, reason) = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);

        Assert.Equal("fixture", name);
        Assert.Equal("memory", reason);
        await AssertExitedAsync(pid, TimeSpan.FromSeconds(5));
        await Record.ExceptionAsync(() => call.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    [Fact]
    public async Task T_S16_01_a_server_that_cannot_start_is_reported_without_its_secrets()
    {
        var missing = new ConfiguredServer(
            "broken", "stdio", Command: Path.Combine(_workspace, "does-not-exist.exe"), Args: [PlantedArgument],
            Env: new() { ["API_KEY"] = PlantedKey });

        var exception = await Assert.ThrowsAsync<ServerUnavailableException>(() => _supervisor.StartAsync(missing, Ct));

        Assert.Contains("broken", exception.Message);
        AssertNoSecrets(exception.ToString());
    }

    [Fact]
    public async Task T_S16_01_a_server_that_exits_before_initializing_is_reported_without_its_secrets()
    {
        var quitter = new ConfiguredServer(
            "quitter", "stdio", Command: "cmd.exe", Args: ["/c", "exit", "3", PlantedArgument], Env: new() { ["API_KEY"] = PlantedKey });
        var stopwatch = Stopwatch.StartNew();

        var exception = await Assert.ThrowsAsync<ServerUnavailableException>(() => _supervisor.StartAsync(quitter, Ct));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"Took {stopwatch.Elapsed}");
        Assert.Contains("quitter", exception.Message);
        AssertNoSecrets(exception.ToString());
    }

    [Fact]
    public async Task T_S16_01_an_unreachable_http_server_is_reported_without_its_headers()
    {
        var server = new ConfiguredServer("web", "http", Url: $"http://127.0.0.1:{FreePort()}/mcp", Headers: new() { ["Authorization"] = "Bearer " + PlantedKey });

        var exception = await Assert.ThrowsAsync<ServerUnavailableException>(() => _supervisor.StartAsync(server, Ct));

        Assert.Contains("web", exception.Message);
        AssertNoSecrets(exception.ToString());
    }

    [Fact]
    public void T_S16_02_secret_values_cover_environment_headers_and_longer_arguments()
    {
        var server = new ConfiguredServer(
            "x", "stdio", Command: "x.exe", Args: ["-v", PlantedArgument], Env: new() { ["API_KEY"] = PlantedKey },
            Headers: new() { ["X-Token"] = "header-secret-1" });

        var secrets = server.SecretValues().ToArray();

        Assert.Contains(PlantedKey, secrets);
        Assert.Contains(PlantedArgument, secrets);
        Assert.Contains("header-secret-1", secrets);
        Assert.DoesNotContain("-v", secrets);
    }

    public async ValueTask DisposeAsync()
    {
        _supervisor.Dispose();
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
            Directory.Delete(_workspace, recursive: true);
        }
        catch (IOException)
        {
            // A process may hold a file for a moment.
        }
    }

    private ConfiguredServer Fixture(string name = "fixture") =>
        new(name, "stdio", Command: RepositoryPaths.FeatureServer, Args: [],
            Env: new() { ["RMB_FIXTURE_PID_FILE"] = PidFile, ["RMB_PLANTED_KEY"] = PlantedKey });

    private async Task<int> ReadPidAsync()
    {
        for (var attempt = 0; attempt < 50 && !File.Exists(PidFile); attempt++)
        {
            await Task.Delay(100, Ct);
        }

        return int.Parse(await File.ReadAllTextAsync(PidFile, Ct));
    }

    private static void AssertNoSecrets(string text)
    {
        Assert.DoesNotContain(PlantedKey, text);
        Assert.DoesNotContain("PlantedArgumentValue77", text);
    }

    private static async Task AssertExitedAsync(int pid, TimeSpan limit)
    {
        var stopwatch = Stopwatch.StartNew();
        while (IsRunning(pid))
        {
            Assert.True(stopwatch.Elapsed < limit, $"Process {pid} still running after {limit}");
            await Task.Delay(100, Ct);
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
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
