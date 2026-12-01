using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Host.Control;

namespace Rmb.Host.Core;

/// <summary>The caller-aware, approval-gated built-in server for AI-added servers.</summary>
internal sealed class ServersTools(HostEngine engine, Caller caller, ApprovalGate approvals)
{
    private readonly ConcurrentDictionary<RequestId, byte> _unsent = new();

    public McpServerOptions CreateOptions()
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "servers", Version = "1.0" },
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
        };
        options.Handlers.ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult
        {
            Tools = [Tool("list_servers", readOnly: true), Tool("add_server"), Tool("change_server"), Tool("remove_server")],
        });
        options.Handlers.CallToolHandler = CallAsync;
        options.Filters.Message.OutgoingFilters.Add(next => async (message, cancellationToken) =>
        {
            try
            {
                await next(message, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Await the actual response write before closing this very session. On a failed
                // write the caller has disconnected; the persisted change must still go live.
                RequestId? id = message.JsonRpcMessage switch
                {
                    JsonRpcResponse response => response.Id,
                    JsonRpcError error => error.Id,
                    _ => null,
                };
                if (id is { } sent && _unsent.TryRemove(sent, out _))
                {
                    engine.ServerResultSent();
                }
            }
        });
        return options;
    }

    public void ReleaseUnsentResults()
    {
        foreach (var id in _unsent.Keys)
        {
            if (_unsent.TryRemove(id, out _))
            {
                engine.ServerResultSent();
            }
        }
    }

    private async ValueTask<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        var parameters = request.Params ?? throw new McpProtocolException("Tool call parameters are required.", McpErrorCode.InvalidParams);
        if (parameters.Name == "list_servers")
        {
            return await approvals.ExecuteToolAsync(parameters, "servers", ServerPolicy.AllowReadOnly, caller,
                _ => ValueTask.FromResult(true), _ => ValueTask.FromResult(Text(engine.ListServersJson())), cancellationToken);
        }

        if (parameters.Name is not ("add_server" or "change_server" or "remove_server"))
        {
            throw new McpProtocolException("Unknown servers tool.", McpErrorCode.MethodNotFound);
        }

        ServerDraft? draft = null;
        string name;
        try
        {
            var json = JsonSerializer.SerializeToElement(parameters.Arguments ?? new Dictionary<string, JsonElement>());
            if (parameters.Name == "remove_server")
            {
                name = json.TryGetProperty("name", out var property) && property.ValueKind == JsonValueKind.String
                    ? property.GetString()! : string.Empty;
            }
            else
            {
                draft = ServerDraftJson.Read(json, inferKind: true);
                name = draft.Name;
            }
        }
        catch (JsonException exception)
        {
            return Text(exception.Message, error: true);
        }

        var validation = engine.CheckAiServerChange(parameters.Name, name, draft);
        if (!validation.Done)
        {
            return Problems(validation);
        }

        return await approvals.ExecuteToolAsync(parameters, "servers", ServerPolicy.AllowReadOnly, caller,
            _ => ValueTask.FromResult(false), token =>
            {
                token.ThrowIfCancellationRequested();
                var change = engine.ChangeAiServer(parameters.Name, name, draft, caller);
                if (!change.Done)
                {
                    return ValueTask.FromResult(Problems(change));
                }

                _unsent.TryAdd(request.JsonRpcRequest.Id, 0);
                var text = parameters.Name switch
                {
                    "add_server" => $"Added {name}. Its tools appear after the connection restarts, within a few seconds.",
                    "change_server" => $"Changed {name}. Its tools appear after the connection restarts, within a few seconds.",
                    _ => $"Removed {name}.",
                };
                return ValueTask.FromResult(Text(text));
            }, cancellationToken);
    }

    private static CallToolResult Problems(ServerChangeResult result) => Text(string.Join('\n', result.Problems.Select(problem => problem.Message)), error: true);

    private static CallToolResult Text(string text, bool error = false) => new()
    {
        IsError = error, Content = [new TextContentBlock { Text = text }],
    };

    private static Tool Tool(string name, bool readOnly = false)
    {
        var schema = name switch
        {
            "list_servers" => """{"type":"object","properties":{},"additionalProperties":false}""",
            "remove_server" => """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}""",
            _ => """
                {"type":"object","properties":{"name":{"type":"string"},"program":{"type":"string"},
                "arguments":{"type":"array","items":{"type":"string"}},"address":{"type":"string"},
                "workingDirectory":{"type":"string"},"environment":{"type":"object","additionalProperties":{"type":"string"}}},
                "required":["name"],"oneOf":[{"required":["program"],"not":{"required":["address"]}},
                {"required":["address"],"not":{"required":["program"]}}],"additionalProperties":false}
                """,
        };
        return new Tool
        {
            Name = name,
            Description = name switch
            {
                "list_servers" => "List shared servers. Details and variable names are included only for servers an AI added.",
                "add_server" => "Ask the owner to add and share a server on this PC. It runs with the owner's rights.",
                "change_server" => "Ask the owner to replace an AI-added server's complete configuration.",
                _ => "Ask the owner to remove an AI-added server.",
            },
            InputSchema = JsonSerializer.Deserialize<JsonElement>(schema),
            Annotations = new ToolAnnotations { ReadOnlyHint = readOnly },
        };
    }
}
