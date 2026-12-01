using ModelContextProtocol.Protocol;
using Rmb.Host.Terminal;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>DEV-007: Terminal commands run in the owner's first shared folder. Contract M3bG-C1 §1.1, §1.2.</summary>
public sealed class TerminalWorkingFolderTests : IAsyncLifetime
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-terminal-folder-").FullName;
    private readonly List<InMemoryMcp> _connections = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_D7_01_without_a_folder_the_command_runs_in_the_default_folder()
    {
        var share = Directory.CreateDirectory(Path.Combine(_workspace, "share")).FullName;
        var terminal = await StartAsync(new TerminalOptions(DefaultWorkingDirectory: share));

        var result = await RunAsync(terminal, "(Get-Location).Path");

        Assert.True(result.IsError != true, ToolResults.Text(result));
        Assert.Equal(share, FirstLine(result), ignoreCase: true);
    }

    [Fact]
    public async Task T_D7_02_a_relative_folder_is_resolved_against_the_default_folder()
    {
        var share = Directory.CreateDirectory(Path.Combine(_workspace, "share")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(share, "sub")).FullName;
        var terminal = await StartAsync(new TerminalOptions(DefaultWorkingDirectory: share));

        var result = await RunAsync(terminal, "(Get-Location).Path", ("workingDirectory", "sub"));

        Assert.True(result.IsError != true, ToolResults.Text(result));
        Assert.Equal(sub, FirstLine(result), ignoreCase: true);
    }

    [Fact]
    public async Task T_D7_03_a_missing_default_folder_is_created_but_a_missing_requested_folder_is_not()
    {
        var home = Path.Combine(_workspace, "data", "terminal");
        var terminal = await StartAsync(new TerminalOptions(DefaultWorkingDirectory: home));

        var result = await RunAsync(terminal, "(Get-Location).Path");

        Assert.True(result.IsError != true, ToolResults.Text(result));
        Assert.True(Directory.Exists(home));
        Assert.Equal(home, FirstLine(result), ignoreCase: true);

        var missing = Path.Combine(_workspace, "not-there");
        var refused = await RunAsync(terminal, "(Get-Location).Path", ("workingDirectory", missing));

        Assert.True(refused.IsError);
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public async Task T_D7_04_the_tool_description_names_the_first_shared_folder_when_a_default_is_set()
    {
        var terminal = await StartAsync(new TerminalOptions(DefaultWorkingDirectory: _workspace));

        var tools = await terminal.Client.ListToolsAsync(cancellationToken: Ct);

        var tool = Assert.Single(tools);
        Assert.Equal(
            "Run a Windows PowerShell command. Without workingDirectory it runs in the owner's first shared folder.",
            tool.Description);
    }

    [Fact]
    public void T_D7_05_resolve_working_directory_rules()
    {
        var share = Path.Combine(_workspace, "share");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.Equal(share, TerminalServer.ResolveWorkingDirectory(null, share));
        Assert.Equal(share, TerminalServer.ResolveWorkingDirectory("", share));
        Assert.Equal(Path.Combine(share, "sub"), TerminalServer.ResolveWorkingDirectory("sub", share));
        Assert.Equal(Path.GetFullPath(Path.Combine(share, "..", "other")), TerminalServer.ResolveWorkingDirectory(@"..\other", share));
        Assert.Equal(@"C:\Elsewhere", TerminalServer.ResolveWorkingDirectory(@"C:\Elsewhere", share));
        Assert.Equal(profile, TerminalServer.ResolveWorkingDirectory(null, null));
        Assert.Equal(Path.Combine(profile, "sub"), TerminalServer.ResolveWorkingDirectory("sub", null));
    }

    [Fact]
    public void T_D7_06_the_default_terminal_directory_is_the_first_shared_folder_or_a_data_subfolder()
    {
        var first = Path.Combine(_workspace, "first");
        var second = Path.Combine(_workspace, "second");
        var data = Path.Combine(_workspace, "data");
        var relay = new Uri("wss://relay.example/v1/ws");

        var shared = new HostSettings(relay, "Test PC", data, [first + "\\", second]);
        var none = new HostSettings(relay, "Test PC", data, []);

        Assert.Equal(first, shared.DefaultTerminalDirectory(), ignoreCase: true);
        Assert.Equal(Path.Combine(data, "terminal"), none.DefaultTerminalDirectory(), ignoreCase: true);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }

        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch (IOException)
        {
            // A finished process may hold the folder for a moment.
        }
    }

    private static string FirstLine(CallToolResult result) =>
        ToolResults.Text(result).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];

    private async Task<InMemoryMcp> StartAsync(TerminalOptions options)
    {
        var connection = await InMemoryMcp.StartAsync(TerminalServer.CreateServerOptions(options), Ct);
        _connections.Add(connection);
        return connection;
    }

    private static Task<CallToolResult> RunAsync(InMemoryMcp terminal, string command, params (string Name, object? Value)[] extra)
    {
        var arguments = extra.ToDictionary(argument => argument.Name, argument => argument.Value);
        arguments["command"] = command;
        return terminal.Client.CallToolAsync("run_command", arguments, cancellationToken: Ct).AsTask();
    }
}
