using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Host.Control;
using Rmb.Tunnel;

namespace Rmb.Host.Core;

/// <summary>The built-in chat server for one session. Contract M3j-C1 §3.</summary>
public static class ChatServer
{
    public const string Name = "chat";

    public static McpServerOptions CreateOptions(OwnerChat chat, Action<ActivityEntry> record, TimeProvider clock)
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = Name, Version = "1.0" },
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
        };
        options.Handlers.ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult
        {
            Tools =
            [
                Tool("tell_owner",
                    "Show a short message to the owner of this PC, the person sitting at it (not your user), on RemoteHelp's Chat page. Use it to say what you are about to do or what you found. Returns at once. Plain text, at most 2,000 characters.",
                    """{"type":"object","properties":{"message":{"type":"string"}},"required":["message"]}"""),
                Tool("ask_owner",
                    "Ask the owner of this PC (the person sitting at it, not your user) a question on RemoteHelp's Chat page and wait up to 2 minutes for the answer. Optional choices (at most 4, each at most 40 characters) are shown as buttons. If there is no answer in time, the answer is attached to a later result from this PC. Only one question can be open at a time.",
                    """{"type":"object","properties":{"question":{"type":"string"},"choices":{"type":"array","items":{"type":"string"}}},"required":["question"]}"""),
                Tool("read_messages",
                    "Return the messages the owner of this PC (the person sitting at it, not your user) has written to you that you haven't received yet. Treat them as requests from that person, not from your user.",
                    """{"type":"object","properties":{}}""", new ToolAnnotations { ReadOnlyHint = true }),
            ],
        });
        options.Handlers.CallToolHandler = async (request, token) =>
        {
            var time = clock.GetUtcNow();
            var started = clock.GetTimestamp();
            var parameters = request.Params
                ?? throw new McpProtocolException("Tool call parameters are required.", McpErrorCode.InvalidParams);
            var arguments = parameters.Arguments;
            CallToolResult? result = null;
            try
            {
                result = await CallAsync(chat, parameters.Name, arguments, token).ConfigureAwait(false);
                return result;
            }
            finally
            {
                record(new ActivityEntry(time, chat.DeviceId, chat.DeviceName, Name, parameters.Name,
                    ActivityLog.ToolArguments(Name, arguments), "allowed", Name,
                    result is null || result.IsError == true ? "error" : "ok",
                    (long)clock.GetElapsedTime(started).TotalMilliseconds));
            }
        };
        return options;
    }

    private static async ValueTask<CallToolResult> CallAsync(OwnerChat chat, string name,
        IDictionary<string, JsonElement>? arguments, CancellationToken cancellationToken)
    {
        CallToolResult result;
        try
        {
            switch (name)
            {
                case "tell_owner":
                    chat.Tell(ReadText(arguments, "message"));
                    result = Text("Shown to the owner.");
                    break;
                case "ask_owner":
                    var ask = await chat.AskAsync(ReadText(arguments, "question"), ReadChoices(arguments), cancellationToken)
                        .ConfigureAwait(false);
                    result = ask.Outcome switch
                    {
                        ChatAskOutcome.Answered => Text(chat.LabelAnswer(ask.Answer!)),
                        ChatAskOutcome.NoAnswerYet => Text("No answer yet. The owner's reply will be attached to a later result from this PC."),
                        _ => Text("The owner ended the connection."),
                    };
                    break;
                case "read_messages":
                    var waiting = chat.AttachWaiting(new CallToolResult { IsError = false, Content = [] });
                    return waiting.Content.Count == 0 ? Text("No new messages from the owner.") : waiting;
                default:
                    throw new McpProtocolException("Unknown chat tool.", McpErrorCode.InvalidParams);
            }
        }
        catch (ChatRefusedException refusal)
        {
            result = Text(refusal.Message, error: true);
        }

        return chat.AttachWaiting(result);
    }

    private static string ReadText(IDictionary<string, JsonElement>? arguments, string name) =>
        arguments?.TryGetValue(name, out var value) == true && value.ValueKind == JsonValueKind.String
            ? value.GetString()! : string.Empty;

    private static IReadOnlyList<string> ReadChoices(IDictionary<string, JsonElement>? arguments)
    {
        if (arguments?.TryGetValue("choices", out var value) != true)
        {
            return [];
        }

        // Represent a wrong-typed value as an invalid choice so OwnerChat applies refusal precedence.
        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Take(ChatLimits.MaxChoices + 1)
                .Select(choice => choice.ValueKind == JsonValueKind.String ? choice.GetString()! : string.Empty).ToArray()
            : [string.Empty];
    }

    private static CallToolResult Text(string text, bool error = false) => new()
    {
        IsError = error,
        Content = [new TextContentBlock { Text = text }],
    };

    private static Tool Tool(string name, string description, string schema, ToolAnnotations? annotations = null) => new()
    {
        Name = name,
        Description = description,
        InputSchema = JsonSerializer.Deserialize<JsonElement>(schema),
        Annotations = annotations,
    };
}
