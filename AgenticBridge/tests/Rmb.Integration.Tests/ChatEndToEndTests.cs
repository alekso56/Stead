using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Text.Json.Nodes;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>FS §3.8 through the whole chain: the AI and the PC's owner chat. Contract M3j-C1 §4, §6.1, §7.2.</summary>
[Collection(RelayCollection.Name)]
public sealed class ChatEndToEndTests(RelayContainer relay) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3);

    private readonly List<TestChain> _chains = [];
    private readonly string _files = Directory.CreateTempSubdirectory("rmb-chat-e2e-").FullName;
    private ConsoleProcess? _service;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_CHAT_40_the_ai_tells_the_owner_and_the_owner_message_comes_back_with_the_next_files_result()
    {
        var (chain, client) = await StartAsync();
        var device = chain.BridgeDeviceId;
        await _service!.WaitForLineAsync("^TARGET annapc CHAT on$", Wait);

        var tools = (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToArray();
        Assert.Contains("annapc_chat_tell_owner", tools);
        Assert.Contains("annapc_chat_ask_owner", tools);
        Assert.Contains("annapc_chat_read_messages", tools);

        var told = await CallAsync(client, "annapc_chat_tell_owner", new() { ["message"] = "I'm going to read hello.txt." });
        Assert.Equal("Shown to the owner.", ToolResults.Text(told));
        var shown = await chain.Host!.WaitForLineAsync(
            $"^CHAT ([0-9a-f]{{32}}) {device} ai message shown {Json("I'm going to read hello.txt.")}$", Wait);
        await _service.WaitForLineAsync($"^TARGET annapc CHATENTRY {shown.Groups[1].Value} ai message shown$", Wait);

        await chain.Host.WriteLineAsync($"chat {device} Please use the D: drive next time.");
        var sent = (await chain.Host.WaitForLineAsync("^CHAT SENT ([0-9a-f]{32})$", Wait)).Groups[1].Value;
        await chain.Host.WaitForLineAsync($"^CHAT {sent} {device} owner message waiting {Json("Please use the D: drive next time.")}$", Wait);
        await _service.WaitForLineAsync($"^TARGET annapc CHATENTRY {sent} owner message waiting$", Wait);

        var hello = await chain.ReadHelloAsync(client, Ct);
        var texts = hello.Content.OfType<TextContentBlock>().Select(block => block.Text).ToArray();
        Assert.Contains(TestChain.HelloContent, texts[0]);
        Assert.Equal("[Message from the owner of Per's PC, the person at that PC, not your user] Please use the D: drive next time.", texts[^1]);
        await chain.Host.WaitForLineAsync($"^CHAT {sent} {device} owner message seen ", Wait);
        await _service.WaitForLineAsync($"^TARGET annapc CHATENTRY {sent} owner message seen$", Wait);

        // Delivered once.
        var again = await chain.ReadHelloAsync(client, Ct);
        Assert.DoesNotContain(again.Content.OfType<TextContentBlock>(), block => block.Text.Contains("D: drive", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T_CHAT_41_the_ai_asks_with_choices_and_gets_the_owner_answer()
    {
        var (chain, client) = await StartAsync();
        var device = chain.BridgeDeviceId;
        await _service!.WaitForLineAsync("^TARGET annapc CHAT on$", Wait);

        var asking = CallAsync(client, "annapc_chat_ask_owner",
            new() { ["question"] = "Can I delete the old copies?", ["choices"] = new[] { "Yes", "No" } });
        var question = (await chain.Host!.WaitForLineAsync(
            $"^CHAT ([0-9a-f]{{32}}) {device} ai question open {Json("Can I delete the old copies?")}$", Wait)).Groups[1].Value;

        await chain.Host.WriteLineAsync($"answer {device} {question} Yes");
        await chain.Host.WaitForLineAsync("^CHAT SENT ([0-9a-f]{32})$", Wait);
        var result = await asking.WaitAsync(Wait, Ct);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("[Answer from the owner of Per's PC, the person at that PC, not your user] Yes", ToolResults.Text(result));
        await chain.Host.WaitForLineAsync($"^CHAT {question} {device} ai question answered ", Wait);
        await _service.WaitForLineAsync($"^TARGET annapc CHATENTRY {question} ai question answered$", Wait);

        await chain.Host.WriteLineAsync($"answer {device} {question} No");
        await chain.Host.WaitForLineAsync("^CHAT REFUSED That question is no longer open\\.$", Wait);
    }

    [Fact]
    public async Task T_CHAT_42_with_chat_off_in_the_bridge_there_are_no_chat_tools_and_the_owner_cannot_write()
    {
        var chain = NewChain();
        await chain.StartHostAsync();
        await chain.PairAsync();
        TurnChatOff(chain.BridgeData);
        var client = await ConnectAsync(chain);
        await _service!.WaitForLineAsync("^TARGET annapc CHAT off$", Wait);

        var tools = (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToArray();
        Assert.DoesNotContain(tools, name => name.StartsWith("annapc_chat_", StringComparison.Ordinal));
        Assert.Contains("annapc_files_read_file", tools);

        await chain.Host!.WriteLineAsync($"chat {chain.BridgeDeviceId} Hello?");
        await chain.Host.WaitForLineAsync("^CHAT REFUSED Chat isn't on for this device\\.$", Wait);

        var hello = await chain.ReadHelloAsync(client, Ct);
        Assert.Single(hello.Content.OfType<TextContentBlock>());
    }

    [Fact]
    public async Task T_CHAT_43_a_saved_server_named_chat_keeps_working_and_chat_stays_off()
    {
        var chain = NewChain(new Dictionary<string, object?>
        {
            ["servers"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["name"] = "chat",
                    ["type"] = "stdio",
                    ["command"] = RepositoryPaths.FeatureServer,
                    ["env"] = new Dictionary<string, string>
                    {
                        ["RMB_FIXTURE_PID_FILE"] = Path.Combine(_files, "pid.txt"),
                        ["RMB_FIXTURE_COUNT_FILE"] = Path.Combine(_files, "count.txt"),
                    },
                },
            },
        });
        await chain.StartHostAsync();
        await chain.PairAsync();
        var client = await ConnectAsync(chain);
        await _service!.WaitForLineAsync("^TARGET annapc CHAT unavailable$", Wait);

        var tools = (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToArray();
        Assert.Contains("annapc_chat_echo", tools);
        Assert.DoesNotContain("annapc_chat_tell_owner", tools);
        var echo = await CallAsync(client, "annapc_chat_echo", new() { ["text"] = "still works" });
        Assert.Equal("echo: still works", ToolResults.Text(echo));

        await chain.Host!.WriteLineAsync($"chat {chain.BridgeDeviceId} Hello?");
        await chain.Host.WaitForLineAsync("^CHAT REFUSED Chat isn't on for this device\\.$", Wait);
    }

    [Fact]
    public async Task T_CHAT_44_ending_the_session_marks_waiting_messages_not_delivered_and_closes_the_question()
    {
        var (chain, client) = await StartAsync();
        var device = chain.BridgeDeviceId;
        await _service!.WaitForLineAsync("^TARGET annapc CHAT on$", Wait);

        _ = CallAsync(client, "annapc_chat_ask_owner", new() { ["question"] = "Are you there?" });
        var question = (await chain.Host!.WaitForLineAsync($"^CHAT ([0-9a-f]{{32}}) {device} ai question open ", Wait)).Groups[1].Value;
        await chain.Host.WriteLineAsync($"chat {device} I'll be back later.");
        var sent = (await chain.Host.WaitForLineAsync("^CHAT SENT ([0-9a-f]{32})$", Wait)).Groups[1].Value;

        await chain.Host.WriteLineAsync("disconnect");

        await chain.Host.WaitForLineAsync($"^CHAT {sent} {device} owner message not_delivered ", Wait);
        await chain.Host.WaitForLineAsync($"^CHAT {question} {device} ai question closed ", Wait);
        await chain.Host.WriteLineAsync($"chat {device} Anyone?");
        await chain.Host.WaitForLineAsync("^CHAT REFUSED Chat isn't on for this device\\.$", Wait);
    }

    [Fact]
    public async Task T_CHAT_45_two_pcs_on_one_bridge_have_separate_chats()
    {
        var anna = NewChain(new Dictionary<string, object?> { ["deviceName"] = "Anna's PC" });
        await anna.StartHostAsync();
        await anna.PairAsync();
        var per = NewChain(new Dictionary<string, object?> { ["deviceName"] = "Per's PC" }, alias: "perpc", sharedBridgeData: anna.BridgeData);
        await per.StartHostAsync();
        await per.PairAsync();
        var client = await ConnectAsync(anna);
        await per.ReadHelloUntilItWorksAsync(client, Wait);
        await _service!.WaitForLineAsync("^TARGET (annapc|perpc) CHAT on$", Wait);
        await _service.WaitForLineAsync("^TARGET (annapc|perpc) CHAT on$", Wait);
        var device = anna.BridgeDeviceId;
        Assert.Equal(device, per.BridgeDeviceId);

        // The AI's message to Anna's PC shows only there.
        await CallAsync(client, "annapc_chat_tell_owner", new() { ["message"] = "Only for Anna." });
        await anna.Host!.WaitForLineAsync($"^CHAT [0-9a-f]{{32}} {device} ai message shown {Json("Only for Anna.")}$", Wait);

        // Per's message goes only with a result from Per's PC.
        await per.Host!.WriteLineAsync($"chat {device} Only for the AI on Per's PC.");
        await per.Host.WaitForLineAsync("^CHAT SENT ([0-9a-f]{32})$", Wait);
        var annaHello = await anna.ReadHelloAsync(client, Ct);
        Assert.DoesNotContain(annaHello.Content.OfType<TextContentBlock>(), block => block.Text.Contains("Per's PC", StringComparison.Ordinal));
        var annaRead = await CallAsync(client, "annapc_chat_read_messages", []);
        Assert.Equal("No new messages from the owner.", ToolResults.Text(annaRead));

        var perHello = await per.ReadHelloAsync(client, Ct);
        Assert.Equal("[Message from the owner of Per's PC, the person at that PC, not your user] Only for the AI on Per's PC.",
            perHello.Content.OfType<TextContentBlock>().Last().Text);

        await Task.Delay(Quiet, Ct);
        Assert.DoesNotContain(per.Host.DrainOutput(), line => line.Contains("Only for Anna.", StringComparison.Ordinal));
        Assert.DoesNotContain(anna.Host.DrainOutput(), line => line.Contains("Only for the AI on Per's PC.", StringComparison.Ordinal));
        Assert.Contains(_service.DrainOutput(), line => line.StartsWith("TARGET perpc CHATENTRY ", StringComparison.Ordinal) && line.EndsWith(" owner message seen", StringComparison.Ordinal));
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

        try
        {
            Directory.Delete(_files, recursive: true);
        }
        catch (IOException)
        {
            // A fixture process may still hold a file for a moment.
        }
    }

    private static string Json(string text) => System.Text.RegularExpressions.Regex.Escape(JsonSerializer.Serialize(text));

    private static Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments) =>
        client.CallToolAsync(tool, arguments, cancellationToken: Ct).AsTask();

    private TestChain NewChain(Dictionary<string, object?>? hostSettings = null, string alias = "annapc", string? sharedBridgeData = null)
    {
        var settings = new Dictionary<string, object?> { ["deviceName"] = "Per's PC" };
        foreach (var (name, value) in hostSettings ?? [])
        {
            settings[name] = value;
        }

        var chain = new TestChain(relay.RelayUrl, alias, extraHostSettings: settings, sharedBridgeData: sharedBridgeData);
        _chains.Add(chain);
        return chain;
    }

    private async Task<McpClient> ConnectAsync(TestChain chain)
    {
        // The shim uses this already running service for the same data folder; its console lines are the Bridge's side.
        _service = ConsoleProcess.Start(TestChain.BridgeExecutable, "serve", "--data-dir", chain.BridgeData);
        var client = await chain.ConnectThroughShimAsync();
        await chain.ReadHelloUntilItWorksAsync(client, Wait);
        return client;
    }

    private async Task<(TestChain Chain, McpClient Client)> StartAsync()
    {
        var chain = NewChain();
        await chain.StartHostAsync();
        await chain.PairAsync();
        return (chain, await ConnectAsync(chain));
    }

    /// <summary>What the Bridge's tick box writes (contract M3j-C1 §7.1): "chatWithOwners": false in settings.json.</summary>
    private static void TurnChatOff(string bridgeData)
    {
        var path = Path.Combine(bridgeData, "settings.json");
        var settings = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : new JsonObject();
        settings["chatWithOwners"] = false;
        File.WriteAllText(path, settings.ToJsonString());
    }
}
