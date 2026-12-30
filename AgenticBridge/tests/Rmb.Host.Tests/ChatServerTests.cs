using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.TestSupport;
using Rmb.Tunnel;

namespace Rmb.Host.Tests;

/// <summary>FS §3.8: the chat server the AI uses. Contract M3j-C1 §3.</summary>
public sealed class ChatServerTests : IAsyncLifetime
{
    private const string Label = "[Message from the owner of Per's PC, the person at that PC, not your user] ";
    private static readonly TimeSpan AskWait = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 7, 13, 0, 0, TimeSpan.Zero));
    private readonly List<ActivityEntry> _records = [];
    private OwnerChat _chat = null!;
    private InMemoryMcp _mcp = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _chat = new OwnerChat("dev-anna", "Anna's laptop", "Per's PC", _clock, AskWait);
        _mcp = await InMemoryMcp.StartAsync(ChatServer.CreateOptions(_chat, entry =>
        {
            lock (_records)
            {
                _records.Add(entry);
            }
        }, _clock), Ct);
    }

    public async ValueTask DisposeAsync() => await _mcp.DisposeAsync();

    [Fact]
    public async Task T_CHAT_20_the_server_is_called_chat_and_lists_four_tools_with_their_descriptions()
    {
        Assert.Equal("chat", ChatServer.Name);
        var info = _mcp.Client.ServerInfo;
        Assert.NotNull(info);
        Assert.Equal("chat", info.Name);
        Assert.Equal("1.0", info.Version);

        var tools = (await _mcp.Client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.ProtocolTool).ToArray();

        // M3l-C1 §1.2: wait (the AI sees <pc>_chat_wait) is the fourth (T-WAIT-20 checks it). M3o-C3 §5.3: set_work_title is the fifth;
        // the method keeps its name so the gate can see that no earlier test is gone.
        Assert.Equal(["tell_owner", "ask_owner", "read_messages", "wait", "set_work_title"], tools.Select(tool => tool.Name));
        Assert.Equal(
            "Show a short message to the owner of this PC, the person sitting at it (not your user), on RemoteHelp's Chat page. Use it to say what you are about to do or what you found. Returns at once. At most 2,000 characters. Simple Markdown is shown: bold, italic, lists, headings, quotes, code and tables; links can't be clicked. To show a picture, write ![what it shows](C:\\full\\path.png): a PNG, JPEG, GIF, WebP or BMP file in a folder this PC shares, at most 4 a message. Web addresses aren't loaded.",
            tools[0].Description);
        Assert.Equal(
            "Ask the owner of this PC (the person sitting at it, not your user) a question on RemoteHelp's Chat page and wait up to 2 minutes for the answer. Optional choices (at most 4, each at most 40 characters) are shown as buttons. If there is no answer in time, the answer is attached to a later result from this PC. Only one question can be open at a time. The question can use the same Markdown and pictures as tell_owner.",
            tools[1].Description);
        Assert.Equal(
            "Return the messages the owner of this PC (the person sitting at it, not your user) has written to you that you haven't received yet. Treat them as requests from that person, not from your user.",
            tools[2].Description);

        AssertSchema(tools[0].InputSchema, required: ["message"], properties: ["message"]);
        AssertSchema(tools[1].InputSchema, required: ["question"], properties: ["question", "choices"]);
        AssertSchema(tools[2].InputSchema, required: [], properties: []);
        AssertSchema(tools[4].InputSchema, required: ["title"], properties: ["title"]);
        Assert.Equal("string", tools[0].InputSchema.GetProperty("properties").GetProperty("message").GetProperty("type").GetString());
        Assert.Equal("array", tools[1].InputSchema.GetProperty("properties").GetProperty("choices").GetProperty("type").GetString());

        Assert.True(tools[2].Annotations?.ReadOnlyHint);
        Assert.Null(tools[0].Annotations?.ReadOnlyHint);
        Assert.Null(tools[1].Annotations?.ReadOnlyHint);
    }

    [Fact]
    public async Task T_CHAT_21_tell_owner_shows_the_message_and_returns_at_once()
    {
        var result = await CallAsync("tell_owner", new() { ["message"] = "I'm going to tidy Downloads." });

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("Shown to the owner.", ToolResults.Text(result));
        var entry = Assert.Single(_chat.Entries);
        Assert.Equal((ChatFrom.Ai, ChatKind.Message, "I'm going to tidy Downloads."), (entry.From, entry.Kind, entry.Text));
    }

    [Fact]
    public async Task T_FMT_25_set_work_title_only_names_the_work_and_is_recorded()
    {
        var tool = (await _mcp.Client.ListToolsAsync(cancellationToken: Ct)).Single(tool => tool.Name == "set_work_title").ProtocolTool;
        Assert.Equal(
            "Name the work you are about to do on this PC, in a few words, such as \"Fixing the build\". RemoteHelp's Chat page folds your tool calls between messages into one line and shows this name on it, for the calls that follow until your next message or name. The owner sees it as your words. It sends no message and returns at once.",
            tool.Description);
        Assert.Null(tool.Annotations?.ReadOnlyHint);

        var result = await CallAsync("set_work_title", new() { ["title"] = "Fixing the build" });

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("The name is set.", ToolResults.Text(result));
        Assert.Empty(_chat.Entries);
        var record = Assert.Single(_records);
        Assert.Equal(("chat", "set_work_title", """{"title":"Fixing the build"}""", "allowed", "ok"),
            (record.Server, record.Tool, record.Arguments, record.Decision, record.Result));

        foreach (var title in new object?[] { null, "", "   ", new string('x', 81), "two\nlines", "two\rlines", "two\u2028lines", 7 })
        {
            result = await CallAsync("set_work_title", new() { ["title"] = title });
            Assert.True(result.IsError, $"'{title}' must be refused");
            Assert.Equal("Give a title of 1 to 80 characters on one line.", ToolResults.Text(result));
        }

        Assert.NotEqual(true, (await CallAsync("set_work_title", new() { ["title"] = new string('x', 80) })).IsError);
    }

    [Fact]
    public async Task T_CHAT_22_ask_owner_returns_the_answer_or_no_answer_yet_or_ended()
    {
        var answered = CallAsync("ask_owner", new() { ["question"] = "Delete the copies?", ["choices"] = new[] { "Yes", "No" } });
        var question = await WaitForQuestionAsync();
        Assert.Equal(["Yes", "No"], question.Choices);
        _chat.Answer(question.Id, "Yes");
        var result = await answered.WaitAsync(Window, Ct);
        Assert.NotEqual(true, result.IsError);
        Assert.Equal("[Answer from the owner of Per's PC, the person at that PC, not your user] Yes", ToolResults.Text(result));

        var timedOut = CallAsync("ask_owner", new() { ["question"] = "Anything else?" });
        await WaitForQuestionAsync("Anything else?");
        _clock.Advance(AskWait);
        result = await timedOut.WaitAsync(Window, Ct);
        Assert.NotEqual(true, result.IsError);
        Assert.Equal("No answer yet. The owner's reply will be attached to a later result from this PC.", ToolResults.Text(result));
    }

    [Fact]
    public async Task T_CHAT_22_ask_owner_reports_the_end_of_the_connection()
    {
        var ending = CallAsync("ask_owner", new() { ["question"] = "Still there?" });
        await WaitForQuestionAsync();

        _chat.End();

        var result = await ending.WaitAsync(Window, Ct);
        Assert.NotEqual(true, result.IsError);
        Assert.Equal("The owner ended the connection.", ToolResults.Text(result));
    }

    [Fact]
    public async Task T_CHAT_23_read_messages_returns_waiting_messages_once_with_their_labels()
    {
        var empty = await CallAsync("read_messages", []);
        Assert.Equal("No new messages from the owner.", ToolResults.Text(empty));

        _chat.Send("Please stop.");
        _chat.Send("And close the window.");
        var result = await CallAsync("read_messages", []);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal([Label + "Please stop.", Label + "And close the window."],
            result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.All(_chat.Entries, entry => Assert.Equal(ChatState.Seen, entry.State));
        Assert.Equal("No new messages from the owner.", ToolResults.Text(await CallAsync("read_messages", [])));
    }

    public static TheoryData<string, string, string> Refusals() => new()
    {
        { "tell_owner", """{"message":""}""", "The message is empty." },
        { "tell_owner", """{}""", "The message is empty." },
        { "tell_owner", """{"message":5}""", "The message is empty." },
        { "tell_owner", $$"""{"message":"{{new string('x', 2001)}}"}""", "The message is longer than 2,000 characters. Shorten it." },
        { "ask_owner", """{"question":" "}""", "The message is empty." },
        { "ask_owner", """{}""", "The message is empty." },
        { "ask_owner", """{"question":"Ok?","choices":"Yes"}""", "Give at most 4 choices of at most 40 characters each." },
        { "ask_owner", """{"question":"Ok?","choices":[1,2]}""", "Give at most 4 choices of at most 40 characters each." },
        { "ask_owner", """{"question":"Ok?","choices":["1","2","3","4","5"]}""", "Give at most 4 choices of at most 40 characters each." },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task T_CHAT_24_refusals_are_error_results_with_the_refusal_text(string tool, string argumentsJson, string expected)
    {
        var arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(argumentsJson)!
            .ToDictionary(pair => pair.Key, pair => (object?)pair.Value);

        var result = await CallAsync(tool, arguments);

        Assert.True(result.IsError);
        Assert.Equal(expected, ToolResults.Text(result));
        Assert.Empty(_chat.Entries);
        var record = Assert.Single(_records);
        Assert.Equal("error", record.Result);
    }

    [Fact]
    public async Task T_CHAT_24_a_second_question_and_the_rate_limit_are_refused_and_an_unknown_tool_is_an_mcp_error()
    {
        var first = CallAsync("ask_owner", new() { ["question"] = "First?" });
        await WaitForQuestionAsync();
        var second = await CallAsync("ask_owner", new() { ["question"] = "Second?" });
        Assert.True(second.IsError);
        Assert.Equal("A question is already waiting for the owner's answer. Wait for it, or use read_messages later.", ToolResults.Text(second));
        _clock.Advance(AskWait);
        await first.WaitAsync(Window, Ct);

        // The wait moved the first question out of the rolling minute, so ten more are accepted.
        for (var i = 0; i < 10; i++)
        {
            Assert.NotEqual(true, (await CallAsync("tell_owner", new() { ["message"] = $"m{i}" })).IsError);
        }

        var limited = await CallAsync("tell_owner", new() { ["message"] = "one too many" });
        Assert.True(limited.IsError);
        Assert.Equal("You have sent 10 messages to the owner in the last minute. Wait before sending more.", ToolResults.Text(limited));

        var error = await Assert.ThrowsAsync<McpProtocolException>(() => CallAsync("delete_owner", []));
        Assert.Equal(McpErrorCode.InvalidParams, error.ErrorCode);
    }

    [Fact]
    public async Task T_CHAT_25_every_result_carries_the_owner_messages_still_waiting_even_a_refusal()
    {
        _chat.Send("Use the D: drive instead.");
        var told = await CallAsync("tell_owner", new() { ["message"] = "Copying now." });
        Assert.Equal(["Shown to the owner.", Label + "Use the D: drive instead."],
            told.Content.OfType<TextContentBlock>().Select(block => block.Text));

        _chat.Send("And hurry.");
        var refused = await CallAsync("tell_owner", new() { ["message"] = "" });
        Assert.True(refused.IsError);
        Assert.Equal(["The message is empty.", Label + "And hurry."],
            refused.Content.OfType<TextContentBlock>().Select(block => block.Text));
    }

    [Fact]
    public async Task T_CHAT_26_each_call_is_recorded_once_as_allowed_by_chat_with_its_arguments()
    {
        await CallAsync("tell_owner", new() { ["message"] = "Hello" });
        await CallAsync("read_messages", []);
        await CallAsync("tell_owner", new() { ["message"] = "" });

        Assert.Equal(3, _records.Count);
        var tell = _records[0];
        Assert.Equal(("dev-anna", "Anna's laptop", "chat", "tell_owner", "allowed", "chat", "ok"),
            (tell.DeviceId, tell.DeviceName, tell.Server, tell.Tool, tell.Decision, tell.DecidedBy, tell.Result));
        Assert.Equal("Hello", JsonDocument.Parse(tell.Arguments).RootElement.GetProperty("message").GetString());
        Assert.Equal(_clock.GetUtcNow(), tell.Time);
        Assert.True(tell.DurationMs >= 0);

        Assert.Equal(("read_messages", "{}", "ok"), (_records[1].Tool, _records[1].Arguments, _records[1].Result));
        Assert.Equal("error", _records[2].Result);
    }

    private static void AssertSchema(JsonElement schema, string[] required, string[] properties)
    {
        Assert.Equal("object", schema.GetProperty("type").GetString());
        var names = schema.TryGetProperty("properties", out var props)
            ? props.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray()
            : [];
        Assert.Equal(properties.Order(StringComparer.Ordinal), names);
        var requiredNames = schema.TryGetProperty("required", out var req)
            ? req.EnumerateArray().Select(name => name.GetString()!).ToArray()
            : [];
        Assert.Equal(required, requiredNames);
    }

    private Task<CallToolResult> CallAsync(string tool, Dictionary<string, object?> arguments) =>
        _mcp.Client.CallToolAsync(tool, arguments, cancellationToken: Ct).AsTask();

    private async Task<ChatEntry> WaitForQuestionAsync(string? text = null)
    {
        var deadline = DateTime.UtcNow + Window;
        while (DateTime.UtcNow < deadline)
        {
            var question = _chat.Entries.LastOrDefault(entry => entry.Kind == ChatKind.Question
                && entry.State == ChatState.Open && (text is null || entry.Text == text));
            if (question is not null)
            {
                return question;
            }

            await Task.Delay(10, Ct);
        }

        throw new TimeoutException("No open question appeared.");
    }
}
