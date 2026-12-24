using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

[assembly: InternalsVisibleTo("Rmb.Host.Core")]

namespace Rmb.Host.Control;

/// <summary>Server policy (M2b-C1 §1.1).</summary>
public enum ServerPolicy
{
    AllowReadOnly,
    AlwaysAsk,
    AlwaysAllow,
    DenyAll,
}

/// <summary>The owner's answer to an approval request (M2b-C1 §1.1).</summary>
public enum ApprovalDecision
{
    AllowOnce,
    AllowUntilDisconnect,
    Deny,
    AllowAlways,
}

/// <summary>The paired device making a call.</summary>
public sealed record Caller(string DeviceId, string DeviceName);

/// <summary>What the owner is asked to approve; arguments are not redacted.</summary>
public sealed record ApprovalRequest(Caller Caller, string Server, string Tool, string Arguments)
{
    /// <summary>What a grant or rule from this answer would cover; null means allow once only (M3bF-C1 §2.1).</summary>
    public GrantScope? Scope { get; init; } = GrantScope.WholeTool;

    /// <summary>The folder a Terminal command runs in, for the approval window; null when not known (M3bG-C1 §1.3).</summary>
    public string? WorkingDirectory { get; init; }
}

/// <summary>Asks the owner; the token is cancelled when the approval times out.</summary>
public interface IOwnerPrompt
{
    Task<ApprovalDecision> AskAsync(ApprovalRequest request, CancellationToken cancellationToken);
}

internal interface IHostedApprovalPrompt : IOwnerPrompt
{
    IGrantScopes GrantScopes { get; }
    ApprovalRuleStore RuleStore { get; }
    /// <summary>"Run commands without asking" is on (M3g-C1 §1).</summary>
    bool RunWithoutAsking { get; }
    /// <summary>"Keep it on until I turn it off" covers this device and server (M3n-C1 §2.1).</summary>
    bool RunsUnattended(string deviceId, string server);
    void FinishApproval(ApprovalRequest request, IReadOnlyList<ApprovalRule>? addedRules);
}

/// <summary>Applies policy and owner approvals in front of a shared server (M2b-C1 §1.2).</summary>
public sealed class ApprovalGate(IOwnerPrompt prompt, ActivityLog log, TimeProvider clock, TimeSpan approvalTimeout,
    IGrantScopes? scopes = null, ApprovalRuleStore? rules = null, Func<bool>? runWithoutAsking = null,
    Func<string, string, bool>? unattended = null)
{
    private readonly Func<bool>? _runWithoutAsking = runWithoutAsking;
    private const int MaxPromptArguments = 2_000;
    private readonly Lock _grantsLock = new();
    private readonly Dictionary<string, Dictionary<(string Server, string Tool), HashSet<string?>>> _grants = new(StringComparer.Ordinal);

    // Each relay attempt has its own session grants and uses the engine's shared rule store.
    internal ApprovalGate(IHostedApprovalPrompt prompt, ActivityLog log, TimeProvider clock, TimeSpan approvalTimeout)
        : this(prompt, log, clock, approvalTimeout, prompt.GrantScopes, prompt.RuleStore, () => prompt.RunWithoutAsking,
            prompt.RunsUnattended)
    {
    }

    /// <summary>Creates a link for one guarded server session and its inner client (M2c-C1 §2.1).</summary>
    public GatewayLink CreateLink() => new();

    public McpServerOptions CreateGuardedServerOptions(string serverName, McpClient inner, ServerPolicy policy, Caller caller,
        GatewayLink? link = null)
    {
        var capabilities = inner.ServerCapabilities;
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = serverName, Version = inner.ServerInfo?.Version ?? "1.0" },
            Capabilities = new ServerCapabilities
            {
                Tools = capabilities.Tools is { } tools ? new ToolsCapability { ListChanged = tools.ListChanged } : null,
                Resources = capabilities.Resources is { } resources ? new ResourcesCapability { ListChanged = resources.ListChanged } : null,
                Prompts = capabilities.Prompts is { } prompts ? new PromptsCapability { ListChanged = prompts.ListChanged } : null,
            },
        };

        if (capabilities.Tools is not null)
        {
            options.Handlers.ListToolsHandler = (request, cancellationToken) =>
                GatewayLink.ForwardAsync(link, request.Server, request.Params ?? new ListToolsRequestParams(), inner.ListToolsAsync,
                    cancellationToken);
            options.Handlers.CallToolHandler = (request, cancellationToken) =>
                CallAsync(request, serverName, inner, policy, caller, link, cancellationToken);
        }

        if (capabilities.Resources is not null)
        {
            options.Handlers.ListResourcesHandler = (request, cancellationToken) =>
                GatewayLink.ForwardAsync(link, request.Server, request.Params ?? new ListResourcesRequestParams(), inner.ListResourcesAsync,
                    cancellationToken);
            options.Handlers.ListResourceTemplatesHandler = (request, cancellationToken) =>
                GatewayLink.ForwardAsync(link, request.Server, request.Params ?? new ListResourceTemplatesRequestParams(),
                    inner.ListResourceTemplatesAsync, cancellationToken);
            options.Handlers.ReadResourceHandler = (request, cancellationToken) =>
                ReadResourceAsync(request, serverName, inner, policy, caller, link, cancellationToken);
        }

        if (capabilities.Prompts is not null)
        {
            options.Handlers.ListPromptsHandler = (request, cancellationToken) =>
                GatewayLink.ForwardAsync(link, request.Server, request.Params ?? new ListPromptsRequestParams(), inner.ListPromptsAsync,
                    cancellationToken);
            options.Handlers.GetPromptHandler = (request, cancellationToken) =>
                GatewayLink.ForwardAsync(link, request.Server,
                    request.Params ?? throw new McpProtocolException("Prompt parameters are required.", McpErrorCode.InvalidParams),
                    inner.GetPromptAsync, cancellationToken);
        }

        if (link is not null)
        {
            options.Filters.Message.IncomingFilters.Add(link.ObserveClient);
        }

        return options;
    }

    public void RevokeGrants(string deviceId)
    {
        lock (_grantsLock)
        {
            _grants.Remove(deviceId);
        }
    }

    private ValueTask<CallToolResult> CallAsync(
        RequestContext<CallToolRequestParams> request, string serverName, McpClient inner, ServerPolicy policy,
        Caller caller, GatewayLink? link, CancellationToken cancellationToken)
    {
        var parameters = request.Params
            ?? throw new McpProtocolException("Tool call parameters are required.", McpErrorCode.InvalidParams);
        return ExecuteToolAsync(parameters, serverName, policy, caller,
            token => IsReadOnlyAsync(inner, parameters.Name, token),
            token => GatewayLink.ForwardAsync(link, request.Server, parameters, inner.CallToolAsync, token), cancellationToken);
    }

    // Built-ins that need the caller's identity use the same gate without an inner MCP hop.
    internal async ValueTask<CallToolResult> ExecuteToolAsync(
        CallToolRequestParams parameters, string serverName, ServerPolicy policy, Caller caller,
        Func<CancellationToken, ValueTask<bool>> isReadOnly,
        Func<CancellationToken, ValueTask<CallToolResult>> execute, CancellationToken cancellationToken)
    {
        var time = clock.GetUtcNow();
        var started = clock.GetTimestamp();
        var shownArguments = ActivityLog.ShownArguments(serverName, parameters.Name, parameters.Arguments);
        var logArguments = ActivityLog.ToolArguments(serverName, shownArguments);
        var verdict = new Verdict(false, "policy");
        var result = "error";

        try
        {
            verdict = await DecideAsync(isReadOnly, policy, caller, serverName, parameters, shownArguments, cancellationToken)
                .ConfigureAwait(false);
            if (!verdict.Allowed)
            {
                result = "denied";
                return ErrorResult(verdict.DecidedBy == "timeout"
                    ? "Tool call denied because approval timed out."
                    : "Tool call denied.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var response = await execute(cancellationToken).ConfigureAwait(false);
            result = response.IsError == true ? "error" : "ok";
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ErrorResult(verdict.Allowed ? "Tool call cancelled." : "Tool call denied because it was cancelled.");
        }
        catch (GatewayLink.UnsupportedClientRequestException exception)
        {
            // With MCP 2026-07-28, the SDK can resolve the inner server's input request inside the tool call.
            return ErrorResult(exception.Message);
        }
        catch (Exception)
        {
            return ErrorResult(verdict.Allowed
                ? "The shared server failed to complete the tool call."
                : "Tool call denied because the approval check could not be completed.");
        }
        finally
        {
            if (serverName == "servers" && ApprovalRuleStore.IsServerChange(serverName, parameters.Name)
                && result == "ok" && parameters.Arguments?.TryGetValue("name", out var name) == true
                && name.ValueKind == JsonValueKind.String)
            {
                logArguments = name.GetString()!;
            }

            RecordCall(time, started, caller, serverName, parameters.Name, logArguments, verdict, result);
        }
    }

    private async ValueTask<ReadResourceResult> ReadResourceAsync(
        RequestContext<ReadResourceRequestParams> request, string serverName, McpClient inner, ServerPolicy policy,
        Caller caller, GatewayLink? link, CancellationToken cancellationToken)
    {
        var time = clock.GetUtcNow();
        var started = clock.GetTimestamp();
        var parameters = request.Params
            ?? throw new McpProtocolException("Resource read parameters are required.", McpErrorCode.InvalidParams);
        var verdict = new Verdict(policy != ServerPolicy.DenyAll, "policy");
        var result = "error";

        try
        {
            if (!verdict.Allowed)
            {
                result = "denied";
                throw new McpProtocolException("Resource read denied.", McpErrorCode.InvalidRequest);
            }

            var response = await GatewayLink.ForwardAsync(link, request.Server, parameters, inner.ReadResourceAsync, cancellationToken)
                .ConfigureAwait(false);
            result = "ok";
            return response;
        }
        finally
        {
            RecordCall(time, started, caller, serverName, RequestMethods.ResourcesRead, parameters.Uri, verdict, result);
        }
    }

    private void RecordCall(DateTimeOffset time, long started, Caller caller, string serverName, string operation,
        string arguments, Verdict verdict, string result)
    {
        var durationMs = Math.Max(0, (long)clock.GetElapsedTime(started).TotalMilliseconds);
        log.Record(new ActivityEntry(time, caller.DeviceId, caller.DeviceName, serverName, operation, arguments,
            verdict.Allowed ? "allowed" : "denied", verdict.DecidedBy, result, durationMs));
    }

    private async ValueTask<Verdict> DecideAsync(
        Func<CancellationToken, ValueTask<bool>> isReadOnly, ServerPolicy policy, Caller caller, string server, CallToolRequestParams parameters,
        IDictionary<string, JsonElement>? shownArguments, CancellationToken cancellationToken)
    {
        var serverChange = ApprovalRuleStore.IsServerChange(server, parameters.Name);
        if (policy == ServerPolicy.DenyAll)
        {
            return new Verdict(false, "policy");
        }

        if (_runWithoutAsking?.Invoke() == true && (server == "terminal" || serverChange))
        {
            return new Verdict(true, "mode");
        }

        if (unattended?.Invoke(caller.DeviceId, server) == true)
        {
            return new Verdict(true, "mode");
        }

        if (server == "servers")
        {
            policy = ServerPolicy.AllowReadOnly;
        }

        var scope = serverChange ? null : scopes is null ? GrantScope.WholeTool : scopes.ScopeFor(server, parameters.Name, parameters.Arguments switch
        {
            null => null,
            IReadOnlyDictionary<string, JsonElement> readOnly => readOnly,
            var mutable => new ReadOnlyDictionary<string, JsonElement>(mutable),
        });
        var address = (server, parameters.Name);
        Dictionary<(string Server, string Tool), HashSet<string?>>? grants = null;
        if (scope is not null)
        {
            if (rules?.Covers(caller.DeviceId, server, parameters.Name, scope) == true)
            {
                return new Verdict(true, "rule");
            }

            lock (_grantsLock)
            {
                if (!_grants.TryGetValue(caller.DeviceId, out grants))
                {
                    grants = [];
                    _grants.Add(caller.DeviceId, grants);
                }

                if (grants.TryGetValue(address, out var commands) && scope.IsCoveredBy(commands))
                {
                    return new Verdict(true, "grant");
                }
            }
        }

        if (!serverChange && (policy == ServerPolicy.AlwaysAllow || (policy == ServerPolicy.AllowReadOnly &&
            await isReadOnly(cancellationToken).ConfigureAwait(false))))
        {
            return new Verdict(true, "policy");
        }

        var arguments = shownArguments is null ? "{}" : JsonSerializer.Serialize(shownArguments);
        var preview = server == "servers" ? arguments : arguments[..Math.Min(arguments.Length, MaxPromptArguments)];
        var request = new ApprovalRequest(caller, server, parameters.Name, preview)
        {
            Scope = scope,
        };
        using var timeout = new CancellationTokenSource(approvalTimeout, clock);
        using var approval = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        IReadOnlyList<ApprovalRule>? addedRules = null;
        try
        {
            var answer = await prompt.AskAsync(request, approval.Token).WaitAsync(approval.Token).ConfigureAwait(false);
            approval.Token.ThrowIfCancellationRequested();
            addedRules = RememberApproval(request, answer, grants, cancellationToken);

            return new Verdict(answer is ApprovalDecision.AllowOnce or ApprovalDecision.AllowUntilDisconnect or ApprovalDecision.AllowAlways,
                "owner");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new Verdict(false, "timeout");
        }
        finally
        {
            (prompt as IHostedApprovalPrompt)?.FinishApproval(request, addedRules);
        }
    }

    private IReadOnlyList<ApprovalRule>? RememberApproval(ApprovalRequest request, ApprovalDecision answer,
        Dictionary<(string Server, string Tool), HashSet<string?>>? grants, CancellationToken cancellationToken)
    {
        if (request.Scope is not { } scope || grants is null
            || answer is not (ApprovalDecision.AllowUntilDisconnect or ApprovalDecision.AllowAlways))
        {
            return null;
        }

        lock (_grantsLock)
        {
            // A prompt that outlives a disconnect must not restore the revoked access.
            if (_grants.GetValueOrDefault(request.Caller.DeviceId) != grants || cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            if (answer == ApprovalDecision.AllowAlways && rules is not null)
            {
                return rules.Add(request.Caller, request.Server, request.Tool, scope);
            }

            var address = (request.Server, request.Tool);
            if (!grants.TryGetValue(address, out var commands))
            {
                commands = new HashSet<string?>(StringComparer.OrdinalIgnoreCase);
                grants.Add(address, commands);
            }

            if (scope.IsWholeTool)
            {
                commands.Add(null);
            }
            else
            {
                commands.UnionWith(scope.Commands);
            }

            return null;
        }
    }

    private static async ValueTask<bool> IsReadOnlyAsync(McpClient inner, string tool, CancellationToken cancellationToken)
    {
        var tools = await inner.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return tools.Any(candidate => candidate.Name == tool && candidate.ProtocolTool.Annotations?.ReadOnlyHint == true);
    }

    private static CallToolResult ErrorResult(string text) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = text }],
    };

    private readonly record struct Verdict(bool Allowed, string DecidedBy);
}
