using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>FS §3.8 "Waiting for the owner" (DEV-018, R20) through the whole chain. Contract M3l-C1 §1, §2, §4.</summary>
[Collection(RelayCollection.Name)]
public sealed class ChatWaitEndToEndTests(RelayContainer relay) : IAsyncLifetime
{
    private const string Label = "[Message from the owner of Per's PC, the person at that PC, not your user] ";
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;

    private readonly List<TestChain> _chains = [];
    private ConsoleProcess? _service;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_WAIT_40_the_ai_waits_and_gets_the_owner_message_as_soon_as_it_is_sent()
    {
        var (chain, client) = await StartAsync();
        var device = chain.BridgeDeviceId;
        await _service!.WaitForLineAsync("^TARGET annapc CHAT on$", Wait);
        Assert.Contains("annapc_chat_wait", (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name));

        var waiting = client.CallToolAsync("annapc_chat_wait", new Dictionary<string, object?> { ["wait_minutes"] = 10 },
            cancellationToken: Ct).AsTask();
        await chain.Host!.WaitForLineAsync($"^CHAT WAIT {device} until \\S+$", Wait);
        Assert.False(waiting.IsCompleted);

        await chain.Host.WriteLineAsync($"chat {device} Please stop at five.");
        var sent = (await chain.Host.WaitForLineAsync("^CHAT SENT ([0-9a-f]{32})$", Wait)).Groups[1].Value;

        var result = await waiting.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.NotEqual(true, result.IsError);
        Assert.Equal([Label + "Please stop at five."], result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        // The message ends the wait as it arrives, so the two lines may come in either order.
        await BothLinesAsync(chain.Host, $"^CHAT {sent} {device} owner message seen ", $"^CHAT WAIT {device} none$", Wait);
    }

    [Fact]
    public async Task T_WAIT_41_waiting_does_not_keep_an_idle_session_open_and_the_wait_ends_with_it()
    {
        var (chain, client) = await StartAsync(new() { ["idleTimeoutSeconds"] = 5 });
        var device = chain.BridgeDeviceId;
        await _service!.WaitForLineAsync("^TARGET annapc CHAT on$", Wait);

        var started = DateTime.UtcNow;
        var waiting = client.CallToolAsync("annapc_chat_wait", new Dictionary<string, object?> { ["wait_minutes"] = 10 },
            cancellationToken: Ct).AsTask();
        await chain.Host!.WaitForLineAsync($"^CHAT WAIT {device} until \\S+$", Wait);

        // Closing the session ends its chat and so the wait; the two lines may come in either order.
        await BothLinesAsync(chain.Host, $"^SESSION CLOSED {device} idle$", $"^CHAT WAIT {device} none$", TimeSpan.FromSeconds(30));
        try
        {
            var result = await waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.DoesNotContain("No messages from the owner yet.", ToolResults.Text(result), StringComparison.Ordinal);
        }
        catch (McpException)
        {
            // The Bridge may report the closed session instead of the Host's "The connection ended.".
        }

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromMinutes(2), "the wait outlived the idle session");
    }

    [Fact]
    public async Task T_WAIT_42_progress_reaches_the_ai_through_the_bridge_and_the_wait_ends_at_its_time()
    {
        var (chain, client) = await StartAsync();
        var device = chain.BridgeDeviceId;
        await _service!.WaitForLineAsync("^TARGET annapc CHAT on$", Wait);
        var reports = new List<ProgressNotificationValue>();
        var progress = new SynchronousProgress(value => { lock (reports) { reports.Add(value); } });

        var started = DateTime.UtcNow;
        var result = await client.CallToolAsync("annapc_chat_wait", new Dictionary<string, object?> { ["wait_minutes"] = 1 }, progress,
            cancellationToken: Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(90), Ct);

        Assert.Equal("No messages from the owner yet.", ToolResults.Text(result));
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromSeconds(55), "the 1-minute wait ended early");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline && Count() == 0)
        {
            await Task.Delay(50, Ct);
        }

        lock (reports)
        {
            Assert.Contains(reports, report => report.Progress == 30 && report.Total == 60 && report.Message == "Waiting for the owner");
        }

        await chain.Host!.WaitForLineAsync($"^CHAT WAIT {device} none$", Wait);

        int Count()
        {
            lock (reports)
            {
                return reports.Count;
            }
        }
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
    }

    private async Task<(TestChain Chain, McpClient Client)> StartAsync(Dictionary<string, object?>? hostSettings = null)
    {
        var settings = new Dictionary<string, object?> { ["deviceName"] = "Per's PC" };
        foreach (var (name, value) in hostSettings ?? [])
        {
            settings[name] = value;
        }

        var chain = new TestChain(relay.RelayUrl, "annapc", extraHostSettings: settings);
        _chains.Add(chain);
        await chain.StartHostAsync();
        await chain.PairAsync();

        // The shim uses this already running service for the same data folder; its console lines are the Bridge's side.
        _service = ConsoleProcess.Start(TestChain.BridgeExecutable, "serve", "--data-dir", chain.BridgeData);
        var client = await chain.ConnectThroughShimAsync();
        await chain.ReadHelloUntilItWorksAsync(client, Wait);
        return (chain, client);
    }

    /// <summary>Waits until a line matching each pattern has been read, in either order.</summary>
    private static async Task BothLinesAsync(ConsoleProcess process, string first, string second, TimeSpan timeout)
    {
        var started = DateTime.UtcNow;
        var pending = new List<string> { first, second };
        while (pending.Count > 0)
        {
            var left = timeout - (DateTime.UtcNow - started);
            var match = await process.WaitForLineAsync(string.Join("|", pending.Select(pattern => $"(?:{pattern})")),
                left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1));
            pending.RemoveAll(pattern => System.Text.RegularExpressions.Regex.IsMatch(match.Value, pattern));
        }
    }

    private sealed class SynchronousProgress(Action<ProgressNotificationValue> report) : IProgress<ProgressNotificationValue>
    {
        public void Report(ProgressNotificationValue value) => report(value);
    }
}
