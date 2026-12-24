using System.Diagnostics;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>DEV-021 through the executables: a PC nobody sits at stays set up. Contract M3n-C1 §2, §3.4.</summary>
[Collection(RelayCollection.Name)]
public sealed class UnattendedEndToEndTests(RelayContainer relay) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;

    // Calls that asked would wait for this long; calls that didn't ask finish well within it.
    private static readonly TimeSpan Unasked = TimeSpan.FromSeconds(30);

    private TestChain? _chain;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConsoleProcess Host => _chain!.Host!;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_KEEP_40_it_survives_the_idle_timeout_a_pause_and_a_restart()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true, ["idleTimeoutSeconds"] = 5, ["approvalTimeoutSeconds"] = 90 });
        await Host.WriteLineAsync("no-ask keep");
        await Host.WaitForLineAsync("^UNATTENDED ON 1 -$", Wait);
        await RunUnaskedAsync(client, "Write-Output 'before'", "before");

        await Host.WaitForLineAsync($"^SESSION CLOSED {_chain!.BridgeDeviceId} idle$", Wait);
        await RunUnaskedAsync(client, "Write-Output 'after idle'", "after idle");

        await Host.WriteLineAsync("disconnect");
        await Host.WaitForLineAsync("^SHARING PAUSED$", Wait);
        await AssertStateAsync("keep");
        Assert.NotEqual(TestChain.HelloContent, await _chain.ReadHelloExpectingFailureAsync(client));
        await Host.WriteLineAsync("resume");
        await Host.WaitForLineAsync("^SHARING RESUMED$", Wait);
        await RunUnaskedAsync(client, "Write-Output 'after pause'", "after pause");

        await _chain.StopHostAsync();
        await _chain.StartHostAsync();
        await AssertStateAsync("keep");
        await RunUnaskedAsync(client, "Write-Output 'after restart'", "after restart");
    }

    [Fact]
    public async Task T_KEEP_41_only_chosen_servers_are_covered_and_stop_lasts()
    {
        var client = await StartAsync(new()
        {
            ["terminalEnabled"] = true,
            ["filesWritable"] = true,
            ["approvalTimeoutSeconds"] = 90,
        });
        var file = Path.Combine(_chain!.SharedFolder, "notes.txt");

        await Host.WriteLineAsync("no-ask keep");
        await Host.WaitForLineAsync("^UNATTENDED ON 1 -$", Wait);
        await AssertAskedAsync(() => WriteAsync(client, file, "one"), "files write_file");
        Assert.False(File.Exists(file));

        await Host.WriteLineAsync("no-ask keep files");
        await Host.WaitForLineAsync("^UNATTENDED ON 1 files$", Wait);
        var asked = AskedCount();
        var written = await WriteAsync(client, file, "two").WaitAsync(Unasked, Ct);
        Assert.True(written.IsError != true, ToolResults.Text(written));
        Assert.Equal("two", (await File.ReadAllTextAsync(file, Ct)).TrimStart('\uFEFF'));
        Assert.Equal(asked, AskedCount());

        await Host.WriteLineAsync("no-ask off");
        await Host.WaitForLineAsync("^UNATTENDED OFF$", Wait);
        await AssertAskedAsync(() => RunAsync(client, "Write-Output 'asked'"), "terminal run_command");

        await _chain.StopHostAsync();
        await _chain.StartHostAsync();
        await AssertStateAsync("off");
        await _chain.ReadHelloUntilItWorksAsync(client, Wait);
        await AssertAskedAsync(() => RunAsync(client, "Write-Output 'asked again'"), "terminal run_command");
    }

    [Fact]
    public async Task T_KEEP_42_a_device_that_was_removed_and_paired_again_asks()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true, ["approvalTimeoutSeconds"] = 90 });
        await Host.WriteLineAsync("no-ask keep");
        await Host.WaitForLineAsync("^UNATTENDED ON 1 -$", Wait);
        await RunUnaskedAsync(client, "Write-Output 'covered'", "covered");

        await Host.WriteLineAsync($"remove {_chain!.BridgeDeviceId}");
        await Host.WaitForLineAsync("^UNATTENDED ON 0 -$", Wait);
        await PairAgainAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, Wait);
        await AssertAskedAsync(() => RunAsync(client, "Write-Output 'asked'"), "terminal run_command");

        await Host.WriteLineAsync($"no-ask include {_chain.BridgeDeviceId}");
        await Host.WaitForLineAsync("^UNATTENDED ON 1 -$", Wait);
        await RunUnaskedAsync(client, "Write-Output 'included'", "included");
    }

    [Fact]
    public async Task T_KEEP_43_a_damaged_state_or_unshared_terminal_means_asking()
    {
        var client = await StartAsync(new() { ["terminalEnabled"] = true, ["approvalTimeoutSeconds"] = 90 });
        await Host.WriteLineAsync("no-ask keep");
        await Host.WaitForLineAsync("^UNATTENDED ON 1 -$", Wait);
        await _chain!.StopHostAsync();
        var state = Path.Combine(_chain.HostData, "unattended.json");
        Assert.True(File.Exists(state));
        await File.WriteAllTextAsync(state, """{"devices":["*"],"servers":[]}""", Ct);

        await _chain.StartHostAsync();

        await AssertStateAsync("off");
        await _chain.ReadHelloUntilItWorksAsync(client, Wait);
        await AssertAskedAsync(() => RunAsync(client, "Write-Output 'asked'"), "terminal run_command");
    }

    public async ValueTask DisposeAsync()
    {
        if (_chain is not null)
        {
            await _chain.DisposeAsync();
        }
    }

    private async Task<McpClient> StartAsync(Dictionary<string, object?> hostSettings)
    {
        _chain = new TestChain(relay.RelayUrl, extraHostSettings: hostSettings);
        await _chain.StartHostAsync();
        await _chain.PairAsync();
        var client = await _chain.ConnectThroughShimAsync();
        await _chain.ReadHelloUntilItWorksAsync(client, Wait);
        return client;
    }

    // The Bridge keeps its identity, so the device ID is the one that was removed.
    private async Task PairAgainAsync()
    {
        var stopwatch = Stopwatch.StartNew();
        while (TestChain.AnyJsonFileContains(_chain!.BridgeData, _chain.HostDeviceId))
        {
            Assert.True(stopwatch.Elapsed < Wait, "the Bridge still stores the removed PC");
            await Task.Delay(200, Ct);
        }

        await Host.WriteLineAsync("pair");
        var code = (await Host.WaitForLineAsync(@"^PAIRING CODE: (\d{8})$", Wait)).Groups[1].Value;
        await using var bridge = ConsoleProcess.Start(TestChain.BridgeExecutable, "pair", code, "--alias", _chain.Alias, "--data-dir", _chain.BridgeData);
        await Host.WaitForLineAsync($"^PAIR REQUEST {_chain.BridgeDeviceId} CONFIRM ", Wait);
        await Host.WriteLineAsync("accept");
        await bridge.WaitForLineAsync("^PAIRED ", Wait);
        Assert.Equal(0, await bridge.WaitForExitAsync(Wait));
    }

    private async Task AssertStateAsync(string expected)
    {
        await Host.WriteLineAsync("no-ask");
        await Host.WaitForLineAsync($"^NO ASK STATE {expected}$", Wait);
    }

    private Task<CallToolResult> RunAsync(McpClient client, string command) => client.CallToolAsync(
        $"{_chain!.Alias}_terminal_run_command", new Dictionary<string, object?> { ["command"] = command }, cancellationToken: Ct).AsTask();

    private Task<CallToolResult> WriteAsync(McpClient client, string path, string content) => client.CallToolAsync(
        $"{_chain!.Alias}_files_write_file", new Dictionary<string, object?> { ["path"] = path, ["content"] = content }, cancellationToken: Ct).AsTask();

    // Every line since the Host started is kept, so compare counts.
    private int AskedCount() => Host.DrainOutput().Count(line => Regex.IsMatch(line, @"^APPROVAL \d+ [0-9a-f]{32} "));

    // Retries while the Bridge reconnects; no attempt may ask the owner.
    private async Task RunUnaskedAsync(McpClient client, string command, string expected)
    {
        var asked = AskedCount();
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var result = await RunAsync(client, command).WaitAsync(Unasked, Ct);
                if (result.IsError != true)
                {
                    Assert.Contains(expected, ToolResults.Text(result));
                    Assert.Equal(asked, AskedCount());
                    return;
                }
            }
            catch (McpException) when (stopwatch.Elapsed < Wait)
            {
                // The session is reconnecting.
            }

            Assert.True(stopwatch.Elapsed < Wait, $"{command} never ran");
            await Task.Delay(500, Ct);
        }
    }

    private async Task AssertAskedAsync(Func<Task<CallToolResult>> call, string what)
    {
        var running = call();
        var match = await Host.WaitForLineAsync($@"^APPROVAL (\d+) {_chain!.BridgeDeviceId} {what} ", Wait);
        await Host.WriteLineAsync($"deny {match.Groups[1].Value}");
        Assert.True((await running.WaitAsync(Wait, Ct)).IsError);
    }
}
