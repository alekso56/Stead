using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.RelayClient;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>
/// One Host and one Bridge with temporary data folders, driven through their console contracts
/// (09 §2 and M2a-C1 §4). Removes processes, Windows device keys and folders afterwards.
/// </summary>
public sealed class TestChain(
    string relayUrl, string alias = "annapc", int? consentTimeoutSeconds = null,
    IReadOnlyDictionary<string, object?>? extraHostSettings = null, string? sharedBridgeData = null) : IAsyncDisposable
{
    public const string HelloContent = "Hello through the whole chain";
    public static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);

    private McpClient? _client;

    public string Alias { get; } = alias;

    public string Workspace { get; } = Directory.CreateTempSubdirectory("rmb-e2e-").FullName;

    public string SharedFolder => Path.Combine(Workspace, "shared");

    public string HostData => Path.Combine(Workspace, "host-data");

    /// <summary>The Bridge's data folder; another chain's when two Hosts share one Bridge (R15).</summary>
    public string BridgeData => sharedBridgeData ?? Path.Combine(Workspace, "bridge-data");

    public string HelloFile => Path.Combine(SharedFolder, "hello.txt");

    public ConsoleProcess? Host { get; private set; }

    /// <summary>The Bridge's device ID, as reported by the Host.</summary>
    public string BridgeDeviceId { get; private set; } = string.Empty;

    /// <summary>The Host's device ID, as reported by the Bridge.</summary>
    public string HostDeviceId { get; private set; } = string.Empty;

    public static string BridgeExecutable => RepositoryPaths.Executable("Rmb.Bridge.App", "Rmb.Bridge.exe");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task StartHostAsync()
    {
        Directory.CreateDirectory(SharedFolder);
        Directory.CreateDirectory(HostData);
        if (!File.Exists(HelloFile))
        {
            await File.WriteAllTextAsync(HelloFile, HelloContent, Ct);
        }

        var settingsFile = Path.Combine(Workspace, "host-settings.json");
        var settings = new Dictionary<string, object?>
        {
            ["relayUrl"] = relayUrl,
            ["deviceName"] = "Target PC",
            ["dataDirectory"] = HostData,
            ["sharedFolders"] = new[] { SharedFolder },
        };
        // An empty profile, so start-up discovery never reads the test runner's real app configuration
        // (change request from M3a-T3, contract M3a-C2). A test can replace it with its own profile.
        var emptyProfile = Path.Combine(Workspace, "empty-profile");
        Directory.CreateDirectory(emptyProfile);
        settings["discoveryProfile"] = emptyProfile;
        if (consentTimeoutSeconds is { } timeout)
        {
            settings["consentTimeoutSeconds"] = timeout;
        }

        foreach (var (name, value) in extraHostSettings ?? new Dictionary<string, object?>())
        {
            settings[name] = value;
        }

        await File.WriteAllTextAsync(settingsFile, JsonSerializer.Serialize(settings), Ct);
        Host = ConsoleProcess.Start(RepositoryPaths.Executable("Rmb.Host", "Rmb.Host.exe"), "--settings", settingsFile);
        await Host.WaitForLineAsync("^READY$", StartupTimeout);
    }

    public async Task StopHostAsync()
    {
        if (Host is not null)
        {
            await Host.DisposeAsync();
            Host = null;
        }
    }

    public async Task InitBridgeAsync()
    {
        var init = await ConsoleProcess.RunAsync(
            BridgeExecutable, StartupTimeout, "init", "--data-dir", BridgeData, "--relay-url", relayUrl, "--device-name", "Anna's laptop");
        Assert.True(init.ExitCode == 0, "init failed: " + init.Output);
    }

    /// <summary>Starts a pairing up to the point where both sides show their confirmation numbers.</summary>
    public async Task<PendingPairing> BeginPairingAsync()
    {
        await Host!.WriteLineAsync("pair");
        var code = (await Host.WaitForLineAsync(@"^PAIRING CODE: (\d{8})$", StartupTimeout)).Groups[1].Value;
        if (sharedBridgeData is null)
        {
            await InitBridgeAsync();
        }

        var bridge = ConsoleProcess.Start(BridgeExecutable, "pair", code, "--alias", Alias, "--data-dir", BridgeData);
        var request = await Host.WaitForLineAsync(@"^PAIR REQUEST ([0-9a-f]{32}) CONFIRM (\d{6}) (.+)$", StartupTimeout);
        var bridgeConfirm = (await bridge.WaitForLineAsync(@"^CONFIRM (\d{6})$", StartupTimeout)).Groups[1].Value;
        BridgeDeviceId = request.Groups[1].Value;
        return new PendingPairing(bridge, request.Groups[2].Value, bridgeConfirm, request.Groups[3].Value);
    }

    /// <summary>Pairs with consent: the numbers must match and the owner accepts.</summary>
    public async Task PairAsync()
    {
        await using var pending = await BeginPairingAsync();
        Assert.Equal(pending.HostConfirm, pending.BridgeConfirm);
        Assert.Equal("Anna's laptop", pending.BridgeName);

        await Host!.WriteLineAsync("accept");
        var paired = await pending.Bridge.WaitForLineAsync(@"^PAIRED ([0-9a-f]{32})$", StartupTimeout);
        Assert.Equal(0, await pending.Bridge.WaitForExitAsync(StartupTimeout));
        HostDeviceId = paired.Groups[1].Value;
        await Host.WaitForLineAsync($@"^PAIRED {BridgeDeviceId} ", StartupTimeout);
    }

    public async Task<McpClient> ConnectThroughShimAsync(McpClientOptions? clientOptions = null)
    {
        if (_client is not null)
        {
            await _client.DisposeAsync();
            _client = null;
        }

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "rmb",
            Command = RepositoryPaths.Executable("Rmb.Bridge.Shim", "rmb-mcp.exe"),
            Arguments = ["--data-dir", BridgeData],
        });
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        startup.CancelAfter(StartupTimeout);
        _client = await McpClient.CreateAsync(transport, clientOptions, cancellationToken: startup.Token);
        return _client;
    }

    public Task<CallToolResult> ReadHelloAsync(McpClient client, CancellationToken cancellationToken) =>
        client.CallToolAsync(
            $"{Alias}_files_read_file",
            new Dictionary<string, object?> { ["path"] = HelloFile },
            cancellationToken: cancellationToken).AsTask();

    /// <summary>Calls read_file until it succeeds; returns the time it took. Fails after the limit.</summary>
    public async Task<TimeSpan> ReadHelloUntilItWorksAsync(McpClient client, TimeSpan limit)
    {
        var stopwatch = Stopwatch.StartNew();
        var lastFailure = string.Empty;
        while (stopwatch.Elapsed < limit)
        {
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                attempt.CancelAfter(TimeSpan.FromSeconds(10));
                var result = await ReadHelloAsync(client, attempt.Token);
                if (result.IsError != true && ToolResults.Text(result) == HelloContent)
                {
                    return stopwatch.Elapsed;
                }

                lastFailure = ToolResults.Text(result);
            }
            catch (Exception exception) when (exception is McpException or OperationCanceledException && !Ct.IsCancellationRequested)
            {
                lastFailure = exception.Message;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        }

        throw new TimeoutException($"read_file did not succeed within {limit}. Last failure: {lastFailure}");
    }

    /// <summary>Returns the failure text of a call that must fail (tool error or MCP error).</summary>
    public async Task<string> ReadHelloExpectingFailureAsync(McpClient client)
    {
        try
        {
            var result = await ReadHelloAsync(client, Ct);
            Assert.True(result.IsError, "The call must fail, but returned: " + ToolResults.Text(result));
            return ToolResults.Text(result);
        }
        catch (McpException exception)
        {
            return exception.Message;
        }
    }

    /// <summary>S8: no file in either data folder holds private key material.</summary>
    public void AssertNoPrivateKeyMaterialOnDisk()
    {
        byte[] pkcs8 = [0x30, 0x81, 0x87, 0x02, 0x01, 0x00, 0x30, 0x13, 0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01];
        byte[] sec1 = [0x30, 0x77, 0x02, 0x01, 0x01, 0x04, 0x20];
        foreach (var folder in new[] { HostData, BridgeData })
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                var bytes = copy.ToArray();
                Assert.False(bytes.AsSpan().IndexOf(pkcs8) >= 0, $"{file} holds a PKCS#8 key");
                Assert.False(bytes.AsSpan().IndexOf(sec1) >= 0, $"{file} holds an EC private key");
                Assert.DoesNotContain("PRIVATE KEY", Encoding.ASCII.GetString(bytes));
            }
        }
    }

    /// <summary>True if any JSON file under the folder mentions the value.</summary>
    public static bool AnyJsonFileContains(string folder, string value) =>
        Directory.Exists(folder)
        && Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories)
            .Any(file => File.ReadAllText(file).Contains(value, StringComparison.OrdinalIgnoreCase));

    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            await _client.DisposeAsync();
        }

        await StopHostAsync();
        DeviceIdentity.Delete(HostData);
        if (sharedBridgeData is null)
        {
            await StopBridgeServicesForAsync(BridgeData);
            DeviceIdentity.Delete(BridgeData);
        }
        try
        {
            Directory.Delete(Workspace, recursive: true);
        }
        catch (IOException)
        {
            // Left for the OS temp cleanup if a process still holds a file.
        }
    }

    // The shim starts "Rmb.Bridge.exe serve" detached; stop the ones belonging to this data folder.
    public static async Task StopBridgeServicesForAsync(string dataDirectory)
    {
        var script =
            "Get-CimInstance Win32_Process -Filter \"Name='Rmb.Bridge.exe'\" | " +
            $"Where-Object {{ $_.CommandLine -like '*{dataDirectory.Replace("'", "''")}*' }} | " +
            "ForEach-Object { Stop-Process -Id $_.ProcessId -Force }";
        using var powershell = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        await powershell.WaitForExitAsync(CancellationToken.None);
    }
}

/// <summary>A pairing waiting for the owner's answer.</summary>
public sealed record PendingPairing(ConsoleProcess Bridge, string HostConfirm, string BridgeConfirm, string BridgeName) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Bridge.DisposeAsync();
}
