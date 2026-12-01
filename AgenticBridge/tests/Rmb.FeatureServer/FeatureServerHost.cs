using System.Runtime.InteropServices;
using System.Globalization;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Rmb.FeatureServer;

public static class FeatureServerHost
{
    public static async Task<int> RunStdioAsync()
    {
        await using var server = McpServer.Create(new StdioServerTransport("feature-server"), CreateOptions());
        await server.RunAsync();
        return 0;
    }

    public static async Task<int> RunHttpAsync(int port)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        builder.Services.AddMcpServer(options => Configure(options)).WithHttpTransport();
        var app = builder.Build();
        app.MapMcp("/mcp");
        await app.RunAsync();
        return 0;
    }

    public static McpServerOptions CreateOptions() => Configure(new McpServerOptions());

    private static McpServerOptions Configure(McpServerOptions options)
    {
        options.ServerInfo = new Implementation { Name = "feature-server", Version = "1.0" };
        options.ToolCollection = [];
        options.ResourceCollection = [];
        options.PromptCollection = [];
        options.ToolCollection.Add(McpServerTool.Create(
            (string text) => $"echo: {text}",
            new McpServerToolCreateOptions { Name = "echo", Description = "Echoes text.", ReadOnly = true }));
        options.ToolCollection.Add(McpServerTool.Create(Slow, new McpServerToolCreateOptions
        {
            Name = "slow",
            Description = "Reports progress every 200 ms for the given number of steps.",
            ReadOnly = true,
        }));
        options.ToolCollection.Add(McpServerTool.Create(Sample, new McpServerToolCreateOptions
        {
            Name = "sample",
            Description = "Asks the client to sample a message.",
            ReadOnly = true,
        }));
        options.ToolCollection.Add(McpServerTool.Create(Elicit, new McpServerToolCreateOptions
        {
            Name = "elicit",
            Description = "Asks the user a question through the client.",
            ReadOnly = true,
        }));
        options.ToolCollection.Add(McpServerTool.Create(AddTool, new McpServerToolCreateOptions
        {
            Name = "add_tool",
            Description = "Adds the tool 'extra' and announces the change.",
            ReadOnly = true,
        }));
        options.ToolCollection.Add(McpServerTool.Create(
            (int megabytes) => Allocate(megabytes),
            new McpServerToolCreateOptions { Name = "allocate", Description = "Allocates and touches memory.", ReadOnly = true }));
        options.ToolCollection.Add(McpServerTool.Create(
            (string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } ? "set" : "not set",
            new McpServerToolCreateOptions { Name = "env_check", Description = "Says whether an environment variable is set.", ReadOnly = true }));
        options.ResourceCollection.Add(McpServerResource.Create(
            () => "fixture readme",
            new McpServerResourceCreateOptions { UriTemplate = "fixture://notes/readme", Name = "readme", Description = "Fixture readme", MimeType = "text/plain" }));
        options.ResourceCollection.Add(McpServerResource.Create(
            (string name) => $"note {name}",
            new McpServerResourceCreateOptions { UriTemplate = "fixture://notes/{name}", Name = "note", Description = "A note by name" }));
        options.PromptCollection.Add(McpServerPrompt.Create(
            (string name) => $"Hello, {name}",
            new McpServerPromptCreateOptions { Name = "greet", Description = "Greets someone." }));
        return options;
    }

    private static async Task<string> Slow(int steps, IProgress<ProgressNotificationValue> progress, CancellationToken cancellationToken)
    {
        if (Environment.GetEnvironmentVariable("RMB_FIXTURE_COUNT_FILE") is { Length: > 0 } countFile)
        {
            await File.AppendAllTextAsync(countFile, "call" + Environment.NewLine, cancellationToken);
        }

        for (var step = 1; step <= steps; step++)
        {
            await Task.Delay(200, cancellationToken);
            progress.Report(new ProgressNotificationValue { Progress = step, Total = steps });
        }

        return $"slow done {steps}";
    }

    private static async Task<CallToolResult> Sample(string prompt, McpServer server, CancellationToken cancellationToken)
    {
        try
        {
            // Sampling is deprecated from protocol 2026-07-28 (SEP-2577) but still used by older clients; R12 tests its pass-through.
#pragma warning disable MCP9005
            var response = await server.AsSamplingChatClient().GetResponseAsync(prompt, cancellationToken: cancellationToken);
#pragma warning restore MCP9005
            return Text("sampled: " + response.Text);
        }
        catch (Exception exception) when (exception is McpException or InvalidOperationException)
        {
            return Text("sampling failed: " + exception.Message, isError: true);
        }
    }

    private static async Task<CallToolResult> Elicit(string question, McpServer server, CancellationToken cancellationToken)
    {
        try
        {
            var result = await server.ElicitAsync(
                new ElicitRequestParams
                {
                    Message = question,
                    RequestedSchema = new ElicitRequestParams.RequestSchema
                    {
                        Properties = { ["answer"] = new ElicitRequestParams.StringSchema() },
                    },
                },
                cancellationToken);
            return result.IsAccepted && result.Content is { } content && content.TryGetValue("answer", out var answer)
                ? Text("answer: " + answer)
                : Text("elicitation " + result.Action);
        }
        catch (Exception exception) when (exception is McpException or InvalidOperationException)
        {
            return Text("elicitation failed: " + exception.Message, isError: true);
        }
    }

    private static async Task<string> AddTool(McpServer server, CancellationToken cancellationToken)
    {
        var tools = server.ServerOptions.ToolCollection!;
        if (!tools.Any(tool => tool.ProtocolTool.Name == "extra"))
        {
            tools.Add(McpServerTool.Create(() => "extra", new McpServerToolCreateOptions { Name = "extra", ReadOnly = true }));
        }

        await server.SendNotificationAsync(NotificationMethods.ToolListChangedNotification, cancellationToken);
        return "added";
    }

    // Unmanaged memory, so the Windows job limit is reached before .NET's own heap limit (change request from M2c-T1, contract M2c-C3).
    private static readonly List<nint> Retained = [];

    private static unsafe string Allocate(int megabytes)
    {
        for (var index = 0; index < megabytes; index++)
        {
            var block = NativeMemory.Alloc(1024 * 1024);
            new Span<byte>(block, 1024 * 1024).Fill(1);
            lock (Retained)
            {
                Retained.Add((nint)block);
            }
        }

        return string.Create(CultureInfo.InvariantCulture, $"allocated {megabytes} MB");
    }

    private static CallToolResult Text(string text, bool isError = false) =>
        new() { IsError = isError, Content = [new TextContentBlock { Text = text }] };
}