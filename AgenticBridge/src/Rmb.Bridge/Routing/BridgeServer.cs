using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Bridge.Images;
using Rmb.Bridge.Naming;

namespace Rmb.Bridge.Routing;

/// <summary>Presents every shared server of every paired target as one MCP server toward the AI app.</summary>
public sealed class BridgeServer : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly ToolNameRegistry _naming;
    private readonly BridgeClientSessions _clients = new();
    private readonly Dictionary<(string TargetAlias, string ServerName), RemoteServer> _servers = new();
    private readonly HashSet<(string TargetAlias, string ServerName)> _knownServers = new();
    private readonly HashSet<string> _targets = new(StringComparer.Ordinal);
    private readonly Func<CancellationToken, Task>? _waitForCatalogs;
    private readonly Func<string, Func<bool>, CancellationToken, Task<TargetAvailability>>? _waitForTarget;
    private volatile bool _offerChatInstructions;
    private bool _disposed;

    public BridgeServer(ToolNameRegistry naming) : this(naming, null) { }

    public BridgeServer(ToolNameRegistry naming, Func<CancellationToken, Task>? waitForCatalogs)
        : this(naming, waitForCatalogs, null) { }

    public BridgeServer(ToolNameRegistry naming, Func<CancellationToken, Task>? waitForCatalogs,
        Func<string, Func<bool>, CancellationToken, Task<TargetAvailability>>? waitForTarget)
    {
        ArgumentNullException.ThrowIfNull(naming);
        _naming = naming;
        _waitForCatalogs = waitForCatalogs;
        _waitForTarget = waitForTarget;
    }

    public void TrackTarget(string targetAlias)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _targets.Add(targetAlias);
        }
    }

    /// <summary>Registers a connected remote client and takes ownership of it.</summary>
    public void AddRemoteServer(string targetAlias, string serverName, McpClient client) =>
        AddRemoteServer(targetAlias, serverName, client, CancellationToken.None);

    public void AddRemoteServer(string targetAlias, string serverName, McpClient client, CancellationToken disconnected)
    {
        ArgumentNullException.ThrowIfNull(targetAlias);
        ArgumentNullException.ThrowIfNull(serverName);
        ArgumentNullException.ThrowIfNull(client);

        var remote = new RemoteServer(client, disconnected);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _servers.Add((targetAlias, serverName), remote);
            _knownServers.Add((targetAlias, serverName));
            _targets.Add(targetAlias);

            // These registrations belong to the remote client and end with its session.
            client.RegisterNotificationHandler(NotificationMethods.ProgressNotification, remote.ForwardProgressAsync);
            foreach (var method in BridgeClientSessions.ListChangedMethods)
            {
                client.RegisterNotificationHandler(method, (_, _) => new ValueTask(_clients.BroadcastListChangesAsync()));
            }
        }

        _ = _clients.BroadcastListChangesAsync();
        _ = WatchRemoteAsync(remote);
    }

    public async ValueTask RemoveRemoteServerAsync(string targetAlias, string serverName, McpClient client)
    {
        var key = (targetAlias, serverName);
        RemoteServer remote;
        lock (_gate)
        {
            if (!_servers.TryGetValue(key, out var registered) || registered.Client != client || registered.IsRemoving)
            {
                return;
            }

            // Keep the stopped entry until the old MCP session has finished servicing callbacks.
            remote = registered;
            remote.IsRemoving = true;
        }

        try
        {
            await StopRemoteAsync(remote).ConfigureAwait(false);
            await client.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _servers.Remove(key);
            }
        }
    }

    /// <summary>Enables server-to-client requests for a target connection.</summary>
    public McpClientOptions CreateRemoteClientOptions(string targetAlias, string serverName)
    {
        ArgumentNullException.ThrowIfNull(targetAlias);
        ArgumentNullException.ThrowIfNull(serverName);

        // The tunnel supports bidirectional requests. Keep them on the initialize-era protocol so
        // a callback refusal reaches the target's running handler as a JSON-RPC error.
        var options = new McpClientOptions
        {
            ProtocolVersion = "2025-11-25",
            Capabilities = new ClientCapabilities
            {
                Elicitation = new ElicitationCapability { Form = new(), Url = new() },
            },
        };
        // Sampling is deprecated as of MCP 2026-07-28 (SEP-2577), but R12 requires forwarding it for older clients.
#pragma warning disable MCP9005
        options.Capabilities.Sampling = new SamplingCapability();
        options.Handlers.SamplingHandler = (parameters, _, token) => ForwardSamplingAsync(targetAlias, serverName, parameters, token);
#pragma warning restore MCP9005
        options.Handlers.ElicitationHandler = (parameters, token) => ForwardElicitationAsync(targetAlias, serverName, parameters, token);
        return options;
    }

    /// <summary>Whether new MCP sessions get the chat instructions (contract M3j-C1 §7.3).</summary>
    public bool OfferChatInstructions
    {
        get => _offerChatInstructions;
        set => _offerChatInstructions = value;
    }

    /// <summary>Called each time an AI app asks for the tool list, before the list is gathered (contract M3m-C1 §2, DEV-020).</summary>
    public Action? ToolsListed { get; set; }

    /// <summary>Copies images between the PCs; null: the image tools are passed through (contract M3n-C1 §6.2).</summary>
    public ImageTransfer? Images { get; set; }

    public McpServerOptions CreateServerOptions() => new()
    {
        ServerInfo = new Implementation { Name = "remote-mcp-bridge", Version = "1.0.0" },
        ServerInstructions = BridgeInstructions.For(OfferChatInstructions, Images is not null),
        Capabilities = new ServerCapabilities
        {
            Tools = new ToolsCapability { ListChanged = true },
            Prompts = new PromptsCapability { ListChanged = true },
            Resources = new ResourcesCapability { ListChanged = true },
        },
        Handlers = new McpServerHandlers
        {
            ListToolsHandler = ListToolsAsync,
            CallToolHandler = CallToolAsync,
            ListPromptsHandler = ListPromptsAsync,
            GetPromptHandler = GetPromptAsync,
            ListResourcesHandler = ListResourcesAsync,
            ListResourceTemplatesHandler = ListResourceTemplatesAsync,
            ReadResourceHandler = ReadResourceAsync,
        },
        Filters = new McpServerFilters
        {
            Message = new McpMessageFilters { IncomingFilters = [_clients.TrackConnectedClients] },
        },
    };

    public async ValueTask DisposeAsync()
    {
        RemoteServer[] servers;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            servers = _servers.Values.Where(server => !server.IsRemoving).ToArray();
            _servers.Clear();
        }

        _clients.Clear();
        await Task.WhenAll(servers.Select(server => server.StopAsync())).ConfigureAwait(false);
        var clients = servers.Select(server => server.Client).Distinct<McpClient>(ReferenceEqualityComparer.Instance);
        await Task.WhenAll(clients.Select(client => client.DisposeAsync().AsTask())).ConfigureAwait(false);
    }

    private async Task WatchRemoteAsync(RemoteServer remote)
    {
        try
        {
            await remote.Client.Completion.WaitAsync(remote.Disconnected).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (remote.Disconnected.IsCancellationRequested)
        {
            // A tunnel can signal the loss before the MCP transport observes it.
        }

        await StopRemoteAsync(remote).ConfigureAwait(false);
    }

    private async Task StopRemoteAsync(RemoteServer remote)
    {
        if (remote.TryBeginStop())
        {
            await remote.StopAsync().ConfigureAwait(false);
            _ = _clients.BroadcastListChangesAsync();
        }
    }

    private async ValueTask<ListToolsResult> ListToolsAsync(RequestContext<ListToolsRequestParams> _, CancellationToken cancellationToken)
    {
        ToolsListed?.Invoke();
        return new() { Tools = await DiscoverToolsAsync(null, cancellationToken).ConfigureAwait(false) };
    }

    private async ValueTask<CallToolResult> CallToolAsync(
        RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        var parameters = request.Params
            ?? throw InvalidParams("Tool call parameters are required.");

        try
        {
            var (address, server) = await ResolveToolRouteAsync(parameters.Name, cancellationToken).ConfigureAwait(false);
            var forwarded = new CallToolRequestParams
            {
                Name = address.ToolName,
                Arguments = parameters.Arguments,
                Meta = parameters.Meta,
                InputResponses = parameters.InputResponses,
                RequestState = parameters.RequestState,
            };
            Task<CallToolResult> ForwardAsync() => ForwardRequestAsync(server, address.TargetAlias, request.Server, forwarded,
                token => server.Client.CallToolAsync(forwarded, token), cancellationToken);
            return Images is { } images && ImageCopyTools.Handles(address.ServerName, address.ToolName)
                ? await ImageCopyTools.CallAsync(images, address.TargetAlias, forwarded, ForwardAsync, cancellationToken).ConfigureAwait(false)
                : await ForwardAsync().ConfigureAwait(false);
        }
        catch (TargetUnavailableException exception)
        {
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = exception.Message }],
            };
        }
    }

    private async Task<(RemoteToolAddress Address, RemoteServer Server)> ResolveToolRouteAsync(
        string name, CancellationToken cancellationToken)
    {
        try
        {
            return await ResolveAsync(DiscoverToolsAsync).ConfigureAwait(false);
        }
        catch (TargetUnavailableException exception) when (_waitForTarget is not null)
        {
            var availability = await _waitForTarget(exception.Alias, HasWorkingServer, cancellationToken).ConfigureAwait(false);
            if (availability == TargetAvailability.Offline)
            {
                throw;
            }

            if (availability == TargetAvailability.Paused)
            {
                throw new TargetUnavailableException(exception.Alias, paused: true);
            }

            return await ResolveAsync((tool, token) => DiscoverToolsAsync(tool, token, waitForCatalogs: false))
                .ConfigureAwait(false);
        }

        async Task<(RemoteToolAddress, RemoteServer)> ResolveAsync(
            Func<string, CancellationToken, Task<List<Tool>>> discover)
        {
            var address = await ResolveNameAsync(name, "tool", discover, cancellationToken).ConfigureAwait(false);
            return (address, FindServer(address.TargetAlias, address.ServerName, requireKnownServer: false));
        }

        bool HasWorkingServer()
        {
            if (!_naming.TryResolve(name, out var address))
            {
                return SnapshotServers(name).Length > 0;
            }

            lock (_gate)
            {
                return _servers.TryGetValue((address.TargetAlias, address.ServerName), out var server) && !server.IsOffline;
            }
        }
    }

    private async ValueTask<ListPromptsResult> ListPromptsAsync(RequestContext<ListPromptsRequestParams> _, CancellationToken cancellationToken) =>
        new() { Prompts = await DiscoverPromptsAsync(null, cancellationToken).ConfigureAwait(false) };

    private async ValueTask<GetPromptResult> GetPromptAsync(RequestContext<GetPromptRequestParams> request, CancellationToken cancellationToken)
    {
        var parameters = request.Params ?? throw InvalidParams("Prompt parameters are required.");
        var address = await ResolveNameAsync(parameters.Name, "prompt", DiscoverPromptsAsync, cancellationToken).ConfigureAwait(false);
        var server = FindServer(address.TargetAlias, address.ServerName, requireKnownServer: false);
        var forwarded = new GetPromptRequestParams
        {
            Name = address.ToolName,
            Arguments = parameters.Arguments,
            Meta = parameters.Meta,
            InputResponses = parameters.InputResponses,
            RequestState = parameters.RequestState,
        };
        return await ForwardRequestAsync(server, address.TargetAlias, request.Server, forwarded,
            token => server.Client.GetPromptAsync(forwarded, token), cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<ListResourcesResult> ListResourcesAsync(
        RequestContext<ListResourcesRequestParams> _, CancellationToken cancellationToken) =>
        new()
        {
            Resources = await DiscoverAsync(null, capabilities => capabilities.Resources is not null,
                (client, token) => client.ListResourcesAsync(cancellationToken: token),
                (alias, server, item) => ExposeResource(alias, server, item.ProtocolResource), cancellationToken).ConfigureAwait(false),
        };

    private async ValueTask<ListResourceTemplatesResult> ListResourceTemplatesAsync(
        RequestContext<ListResourceTemplatesRequestParams> _, CancellationToken cancellationToken) =>
        new()
        {
            ResourceTemplates = await DiscoverAsync(null, capabilities => capabilities.Resources is not null,
                (client, token) => client.ListResourceTemplatesAsync(cancellationToken: token),
                (alias, server, item) => ExposeTemplate(alias, server, item.ProtocolResourceTemplate), cancellationToken).ConfigureAwait(false),
        };

    private async ValueTask<ReadResourceResult> ReadResourceAsync(
        RequestContext<ReadResourceRequestParams> request, CancellationToken cancellationToken)
    {
        var parameters = request.Params ?? throw InvalidParams("Resource read parameters are required.");
        if (!BridgeResourceUri.TryParse(parameters.Uri, out var resource))
        {
            throw InvalidParams($"Invalid Bridge resource URI '{parameters.Uri}'.");
        }

        var server = FindServer(resource.TargetAlias, resource.ServerName, requireKnownServer: true);
        var forwarded = new ReadResourceRequestParams
        {
            Uri = resource.OriginalUri,
            Meta = parameters.Meta,
            InputResponses = parameters.InputResponses,
            RequestState = parameters.RequestState,
        };
        var result = await ForwardRequestAsync(server, resource.TargetAlias, request.Server, forwarded,
            token => server.Client.ReadResourceAsync(forwarded, token), cancellationToken).ConfigureAwait(false);
        foreach (var contents in result.Contents)
        {
            contents.Uri = parameters.Uri;
        }

        return result;
    }

    private static async Task<TResult> ForwardRequestAsync<TResult>(
        RemoteServer server, string targetAlias, McpServer session, RequestParams parameters,
        Func<CancellationToken, ValueTask<TResult>> send, CancellationToken cancellationToken)
    {
        try
        {
            return await server.ForwardAsync(session, parameters, send, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsDisconnect(server, exception, cancellationToken))
        {
            throw new TargetUnavailableException(targetAlias, inner: exception);
        }
    }

    private async Task<RemoteToolAddress> ResolveNameAsync(
        string? name, string kind, Func<string, CancellationToken, Task> discover, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw InvalidParams($"A {kind} name is required.");
        }

        if (_naming.TryResolve(name, out var address))
        {
            return address;
        }

        if (!ToolNameRegistry.IsExposedName(name))
        {
            throw InvalidParams($"Unknown {kind} '{name}'.");
        }

        // A client may call before listing, including after the target that exposed the name has gone offline.
        ThrowIfOfflineName(name);
        await discover(name, cancellationToken).ConfigureAwait(false);
        if (_naming.TryResolve(name, out address))
        {
            return address;
        }

        ThrowIfOfflineName(name);
        throw InvalidParams($"Unknown {kind} '{name}'.");
    }

    private void ThrowIfOfflineName(string name)
    {
        lock (_gate)
        {
            var matching = _knownServers.Where(key => MatchesServerPrefix(name, key)).Take(2).ToArray();
            if (matching is [var key] && (!_servers.TryGetValue(key, out var server) || server.IsOffline))
            {
                throw new TargetUnavailableException(key.TargetAlias);
            }

            if (matching.Length == 0)
            {
                var targets = _targets.Where(alias => name.StartsWith(ToolNameRegistry.GetTargetPrefix(alias), StringComparison.Ordinal))
                    .Take(2).ToArray();
                if (targets is [var alias] && !_knownServers.Any(key => key.TargetAlias == alias))
                {
                    // Pairings can be loaded before the target has ever sent a catalog.
                    throw new TargetUnavailableException(alias);
                }
            }
        }
    }

    private RemoteServer FindServer(string targetAlias, string serverName, bool requireKnownServer)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var key = (targetAlias, serverName);
            if (!_targets.Contains(targetAlias)
                || (requireKnownServer && !_knownServers.Contains(key) && _knownServers.Any(known => known.TargetAlias == targetAlias)))
            {
                throw InvalidParams($"Unknown server '{serverName}' on target '{targetAlias}'.");
            }

            if (!_servers.TryGetValue(key, out var server) || server.IsOffline)
            {
                throw new TargetUnavailableException(targetAlias);
            }

            return server;
        }
    }

    private Task<List<Tool>> DiscoverToolsAsync(string? name, CancellationToken cancellationToken) =>
        DiscoverToolsAsync(name, cancellationToken, waitForCatalogs: true);

    private Task<List<Tool>> DiscoverToolsAsync(string? name, CancellationToken cancellationToken, bool waitForCatalogs) =>
        DiscoverAsync(name, capabilities => capabilities.Tools is not null,
            (client, token) => client.ListToolsAsync(cancellationToken: token),
            (alias, server, tool) => ExposeTool(alias, server,
                Images is { } images && ImageCopyTools.Handles(server, tool.Name)
                    ? ImageCopyTools.Adapt(tool.ProtocolTool, images)
                    : tool.ProtocolTool), cancellationToken, waitForCatalogs);

    private Task<List<Prompt>> DiscoverPromptsAsync(string? name, CancellationToken cancellationToken) =>
        DiscoverAsync(name, capabilities => capabilities.Prompts is not null,
            (client, token) => client.ListPromptsAsync(cancellationToken: token),
            (alias, server, prompt) => ExposePrompt(alias, server, prompt.ProtocolPrompt), cancellationToken);

    private async Task<List<TResult>> DiscoverAsync<TItem, TResult>(
        string? name, Func<ServerCapabilities, bool> supports,
        Func<McpClient, CancellationToken, ValueTask<IList<TItem>>> list,
        Func<string, string, TItem, TResult> expose, CancellationToken cancellationToken, bool waitForCatalogs = true)
    {
        var servers = SnapshotServers(name);
        if (waitForCatalogs && _waitForCatalogs is not null && (name is null || servers.Length == 0))
        {
            await _waitForCatalogs(cancellationToken).ConfigureAwait(false);
            servers = SnapshotServers(name);
        }

        // Fetch catalogs independently so a disconnected target cannot hold up requests to another target.
        var catalogs = await Task.WhenAll(servers.Select(async entry =>
        {
            var (key, server) = entry;
            try
            {
                if (server.IsOffline || server.Client.ServerCapabilities is not { } capabilities || !supports(capabilities))
                {
                    return (Key: key, Items: (IList<TItem>)[]);
                }

                var items = await server.SendAsync(token => list(server.Client, token), cancellationToken).ConfigureAwait(false);
                return (Key: key, Items: items);
            }
            catch (Exception exception) when (IsDisconnect(server, exception, cancellationToken))
            {
                return (Key: key, Items: (IList<TItem>)[]);
            }
        })).ConfigureAwait(false);

        var results = new List<TResult>();
        foreach (var (key, items) in catalogs)
        {
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(expose(key.TargetAlias, key.ServerName, item));
            }
        }

        return results;
    }

    private KeyValuePair<(string TargetAlias, string ServerName), RemoteServer>[] SnapshotServers(string? name)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _servers.Where(entry => !entry.Value.IsOffline && (name is null || MatchesServerPrefix(name, entry.Key))).ToArray();
        }
    }

    private static bool MatchesServerPrefix(string name, (string TargetAlias, string ServerName) key) =>
        name.StartsWith(ToolNameRegistry.GetServerPrefix(key.TargetAlias, key.ServerName), StringComparison.Ordinal);

    // Sampling is deprecated as of MCP 2026-07-28 (SEP-2577), but R12 requires forwarding it for older clients.
#pragma warning disable MCP9005
    private async ValueTask<CreateMessageResult> ForwardSamplingAsync(
        string targetAlias, string serverName, CreateMessageRequestParams? parameters, CancellationToken cancellationToken)
    {
        if (parameters is null)
        {
            throw InvalidParams("Sampling parameters are required.");
        }

        var caller = FindCallbackCaller(targetAlias, serverName);
        if (caller?.Session.ClientCapabilities?.Sampling is null)
        {
            throw NotSupported("Sampling");
        }

        using var forwarding = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, caller.CancellationToken);
        return await caller.Session.SampleAsync(parameters, forwarding.Token).ConfigureAwait(false);
    }
#pragma warning restore MCP9005

    private async ValueTask<ElicitResult> ForwardElicitationAsync(
        string targetAlias, string serverName, ElicitRequestParams? parameters, CancellationToken cancellationToken)
    {
        if (parameters is null)
        {
            throw InvalidParams("Elicitation parameters are required.");
        }

        var caller = FindCallbackCaller(targetAlias, serverName);
        if (caller?.Session.ClientCapabilities?.Elicitation is not { } supported
            || (parameters.Mode == "url" ? supported.Url is null : supported.Form is null))
        {
            throw NotSupported("Elicitation");
        }

        using var forwarding = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, caller.CancellationToken);
        return await caller.Session.ElicitAsync(parameters, forwarding.Token).ConfigureAwait(false);
    }

    private RemoteServer.ActiveRequest? FindCallbackCaller(string targetAlias, string serverName)
    {
        lock (_gate)
        {
            return _servers.TryGetValue((targetAlias, serverName), out var server) && !server.IsOffline
                ? server.GetLatestRequest()
                : null;
        }
    }

    private Tool ExposeTool(string alias, string server, Tool tool) => new()
    {
        Name = _naming.GetExposedName(new RemoteToolAddress(alias, server, tool.Name)),
        Title = tool.Title,
        Description = Describe(alias, server, tool.Description),
        InputSchema = tool.InputSchema,
        OutputSchema = tool.OutputSchema,
        Annotations = tool.Annotations,
        Icons = tool.Icons,
        Meta = tool.Meta,
    };

    private Prompt ExposePrompt(string alias, string server, Prompt prompt) => new()
    {
        Name = _naming.GetExposedName(new RemoteToolAddress(alias, server, prompt.Name)),
        Title = prompt.Title,
        Description = Describe(alias, server, prompt.Description),
        Arguments = prompt.Arguments,
        Icons = prompt.Icons,
        Meta = prompt.Meta,
    };

    private static Resource ExposeResource(string alias, string server, Resource resource) => new()
    {
        Uri = BridgeResourceUri.Expose(alias, server, resource.Uri),
        Name = resource.Name,
        Title = resource.Title,
        Description = Describe(alias, server, resource.Description),
        MimeType = resource.MimeType,
        Annotations = resource.Annotations,
        Size = resource.Size,
        Icons = resource.Icons,
        Meta = resource.Meta,
    };

    private static ResourceTemplate ExposeTemplate(string alias, string server, ResourceTemplate template) => new()
    {
        UriTemplate = BridgeResourceUri.ExposeTemplate(alias, server, template.UriTemplate),
        Name = template.Name,
        Title = template.Title,
        Description = Describe(alias, server, template.Description),
        MimeType = template.MimeType,
        Annotations = template.Annotations,
        Icons = template.Icons,
        Meta = template.Meta,
    };

    private static string Describe(string alias, string server, string? description) =>
        $"[{alias} · {server}] {description}";

    private static bool IsDisconnect(RemoteServer server, Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && (exception is ClientTransportClosedException or IOException
            || (server.IsOffline && exception is McpException or OperationCanceledException or InvalidOperationException));

    private static McpProtocolException InvalidParams(string message) => new(message, McpErrorCode.InvalidParams);

    private static McpProtocolException NotSupported(string feature) =>
        new($"{feature} is not supported by the calling AI client.", McpErrorCode.MethodNotFound);

    private sealed class TargetUnavailableException(string alias, bool paused = false, Exception? inner = null)
        : McpException(paused
            ? $"Target '{alias}' is paused by its owner. Try again when they resume sharing."
            : $"Target '{alias}' is offline.", inner)
    {
        public string Alias { get; } = alias;
    }
}

