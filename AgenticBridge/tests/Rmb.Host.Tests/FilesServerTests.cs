using System.Diagnostics;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Rmb.Host.Files;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>R6 and N7 (M1 part): the built-in Files server, read-only. Contract M1-C1.</summary>
public sealed class FilesServerTests : IAsyncLifetime
{
    private const string HelloContent = "Hello from the target";
    private const string SecretContent = "SECRET-OUTSIDE-THE-SHARE";

    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-files-").FullName;
    private InMemoryMcp _connection = null!;

    private string Shared => Path.Combine(_workspace, "shared");

    private string Outside => Path.Combine(_workspace, "outside");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(Shared, "docs"));
        Directory.CreateDirectory(Outside);
        await File.WriteAllTextAsync(Path.Combine(Shared, "hello.txt"), HelloContent, Ct);
        await File.WriteAllTextAsync(Path.Combine(Shared, "docs", "plan.txt"), "plan", Ct);
        await File.WriteAllTextAsync(Path.Combine(Outside, "secret.txt"), SecretContent, Ct);

        _connection = await InMemoryMcp.StartAsync(FilesServer.CreateServerOptions(new SharedFolders([Shared])), Ct);
    }

    [Fact]
    public async Task T_R6_01_lists_and_reads_inside_a_shared_folder()
    {
        var roots = await CallAsync("list_folder", ("path", ""));
        var listing = await CallAsync("list_folder", ("path", Shared));
        var content = await CallAsync("read_file", ("path", Path.Combine(Shared, "hello.txt")));
        var search = await CallAsync("search_files", ("path", Shared), ("pattern", "*.txt"));
        var info = await CallAsync("file_info", ("path", Path.Combine(Shared, "hello.txt")));

        AssertSucceeded(roots);
        Assert.Contains(Shared, ToolResults.Text(roots), StringComparison.OrdinalIgnoreCase);
        AssertSucceeded(listing);
        Assert.Contains("hello.txt", ToolResults.Text(listing));
        Assert.Contains("docs", ToolResults.Text(listing));
        AssertSucceeded(content);
        Assert.Equal(HelloContent, ToolResults.Text(content));
        AssertSucceeded(search);
        Assert.Contains("hello.txt", ToolResults.Text(search));
        Assert.Contains("plan.txt", ToolResults.Text(search));
        AssertSucceeded(info);
        Assert.Contains("hello.txt", ToolResults.Text(info));
    }

    [Fact]
    public async Task T_R6_02_refuses_an_absolute_path_outside_the_share()
    {
        await AssertRefusedAsync("read_file", Path.Combine(Outside, "secret.txt"));
        await AssertRefusedAsync("list_folder", Outside);
    }

    [Fact]
    public async Task T_R6_02_refuses_parent_folder_traversal()
    {
        await AssertRefusedAsync("read_file", Shared + @"\..\outside\secret.txt");
        await AssertRefusedAsync("search_files", Shared + @"\..", ("pattern", "*.txt"));
    }

    [Fact]
    public async Task T_R6_02_refuses_a_junction_that_points_outside_the_share()
    {
        var junction = Path.Combine(Shared, "escape");
        RunCmd($"mklink /J \"{junction}\" \"{Outside}\"");

        await AssertRefusedAsync("read_file", Path.Combine(junction, "secret.txt"));
        await AssertRefusedAsync("list_folder", junction);
    }

    [Fact]
    public async Task T_R6_02_refuses_a_symbolic_link_that_points_outside_the_share()
    {
        var link = Path.Combine(Shared, "link.txt");
        try
        {
            File.CreateSymbolicLink(link, Path.Combine(Outside, "secret.txt"));
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            Assert.Skip("Creating symbolic links needs Developer Mode or the privilege to create them: " + exception.Message);
        }

        await AssertRefusedAsync("read_file", link);
    }

    [Fact]
    public async Task T_R6_02_refuses_files_over_10_MB()
    {
        var large = Path.Combine(Shared, "large.txt");
        await using (var stream = File.Create(large))
        {
            stream.SetLength(10L * 1024 * 1024 + 1);
        }

        var result = await CallAsync("read_file", ("path", large));

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task T_R6_03_offers_only_read_tools_in_M1()
    {
        var tools = await _connection.Client.ListToolsAsync(cancellationToken: Ct);

        var names = tools.Select(tool => tool.ProtocolTool.Name).Order().ToArray();
        Assert.Equal(["file_info", "list_folder", "read_file", "search_files"], names);
        Assert.All(tools, tool => Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint, $"{tool.ProtocolTool.Name} must be marked read-only"));
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        RemoveLinks(Shared);
        Directory.Delete(_workspace, recursive: true);
    }

    private async Task<CallToolResult> CallAsync(string tool, params (string Name, object? Value)[] arguments) =>
        await _connection.Client.CallToolAsync(
            tool,
            arguments.ToDictionary(argument => argument.Name, argument => argument.Value),
            cancellationToken: Ct);

    private async Task AssertRefusedAsync(string tool, string path, params (string Name, object? Value)[] extra)
    {
        CallToolResult result;
        try
        {
            result = await CallAsync(tool, [("path", path), .. extra]);
        }
        catch (McpException)
        {
            return;
        }

        Assert.True(result.IsError, $"{tool} on {path} must be refused");
        Assert.DoesNotContain(SecretContent, ToolResults.Text(result));
    }

    private static void AssertSucceeded(CallToolResult result) =>
        Assert.True(result.IsError != true, "Expected success but got: " + ToolResults.Text(result));

    private static void RunCmd(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "cmd failed: " + process.StandardError.ReadToEnd());
    }

    // Delete links first so deleting the workspace never follows them into the outside folder.
    private static void RemoveLinks(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null)
            {
                entry.Delete();
            }
        }
    }
}
