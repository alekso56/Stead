using System.Diagnostics;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Rmb.Host.Files;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>N7: Files write tools, only when the owner turns writing on. Contract M2b-C1 §3.</summary>
public sealed class FilesWriteTests : IAsyncLifetime
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-files-write-").FullName;
    private InMemoryMcp _writable = null!;
    private InMemoryMcp _readOnly = null!;

    private string Shared => Path.Combine(_workspace, "shared");

    private string Outside => Path.Combine(_workspace, "outside");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Shared);
        Directory.CreateDirectory(Outside);
        await File.WriteAllTextAsync(Path.Combine(Shared, "existing.txt"), "existing", Ct);
        await File.WriteAllTextAsync(Path.Combine(Outside, "keep.txt"), "keep", Ct);
        _writable = await InMemoryMcp.StartAsync(FilesServer.CreateServerOptions(new SharedFolders([Shared]), allowWrite: true), Ct);
        _readOnly = await InMemoryMcp.StartAsync(FilesServer.CreateServerOptions(new SharedFolders([Shared])), Ct);
    }

    [Fact]
    public async Task T_N7_01_write_tools_exist_only_when_writing_is_allowed_and_none_deletes()
    {
        var readOnlyNames = (await _readOnly.Client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).Order().ToArray();
        var writable = await _writable.Client.ListToolsAsync(cancellationToken: Ct);

        Assert.Equal(["file_info", "list_folder", "read_file", "search_files"], readOnlyNames);
        Assert.Equal(
            ["create_folder", "file_info", "list_folder", "move", "read_file", "search_files", "write_file"],
            writable.Select(tool => tool.Name).Order().ToArray());
        Assert.All(
            writable.Where(tool => tool.Name is "create_folder" or "move" or "write_file"),
            tool => Assert.False(tool.ProtocolTool.Annotations?.ReadOnlyHint ?? false, $"{tool.Name} must not be marked read-only"));
        Assert.DoesNotContain(writable, tool => tool.Name.Contains("delete", StringComparison.OrdinalIgnoreCase)
            || tool.Name.Contains("remove", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task T_N7_03_write_create_and_move_work_inside_the_share()
    {
        var file = Path.Combine(Shared, "notes", "new.txt");

        AssertSucceeded(await CallAsync("create_folder", ("path", Path.Combine(Shared, "notes"))));
        AssertSucceeded(await CallAsync("write_file", ("path", file), ("content", "first")));
        AssertSucceeded(await CallAsync("write_file", ("path", file), ("content", "second, æøå")));
        AssertSucceeded(await CallAsync("create_folder", ("path", Path.Combine(Shared, "a", "b", "c"))));
        AssertSucceeded(await CallAsync("move", ("source", file), ("destination", Path.Combine(Shared, "a", "moved.txt"))));

        Assert.Equal("second, æøå", await File.ReadAllTextAsync(Path.Combine(Shared, "a", "moved.txt"), Ct));
        Assert.False(File.Exists(file));
        Assert.True(Directory.Exists(Path.Combine(Shared, "a", "b", "c")));
    }

    [Fact]
    public async Task T_N7_03_move_refuses_an_existing_destination()
    {
        await File.WriteAllTextAsync(Path.Combine(Shared, "other.txt"), "other", Ct);

        await AssertRefusedAsync("move", ("source", Path.Combine(Shared, "other.txt")), ("destination", Path.Combine(Shared, "existing.txt")));

        Assert.Equal("existing", await File.ReadAllTextAsync(Path.Combine(Shared, "existing.txt"), Ct));
        Assert.True(File.Exists(Path.Combine(Shared, "other.txt")));
    }

    [Fact]
    public async Task T_N7_04_writes_outside_the_share_are_refused()
    {
        var junction = Path.Combine(Shared, "escape");
        RunCmd($"mklink /J \"{junction}\" \"{Outside}\"");

        await AssertRefusedAsync("write_file", ("path", Path.Combine(Outside, "x.txt")), ("content", "x"));
        await AssertRefusedAsync("write_file", ("path", Shared + @"\..\outside\y.txt"), ("content", "y"));
        await AssertRefusedAsync("write_file", ("path", Path.Combine(junction, "z.txt")), ("content", "z"));
        await AssertRefusedAsync("create_folder", ("path", Path.Combine(Outside, "newdir")));
        await AssertRefusedAsync("create_folder", ("path", Path.Combine(junction, "newdir")));
        await AssertRefusedAsync("move", ("source", Path.Combine(Shared, "existing.txt")), ("destination", Path.Combine(Outside, "stolen.txt")));
        await AssertRefusedAsync("move", ("source", Path.Combine(Outside, "keep.txt")), ("destination", Path.Combine(Shared, "taken.txt")));

        Assert.Equal(["keep.txt"], Directory.EnumerateFileSystemEntries(Outside).Select(Path.GetFileName).ToArray());
        Assert.True(File.Exists(Path.Combine(Shared, "existing.txt")));
    }

    [Fact]
    public async Task T_N7_05_content_over_10_MB_is_refused()
    {
        var content = new string('a', 10 * 1024 * 1024 + 1);

        await AssertRefusedAsync("write_file", ("path", Path.Combine(Shared, "big.txt")), ("content", content));

        Assert.False(File.Exists(Path.Combine(Shared, "big.txt")));
    }

    public async ValueTask DisposeAsync()
    {
        await _writable.DisposeAsync();
        await _readOnly.DisposeAsync();
        foreach (var entry in new DirectoryInfo(Shared).EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null)
            {
                entry.Delete();
            }
        }

        Directory.Delete(_workspace, recursive: true);
    }

    private async Task<CallToolResult> CallAsync(string tool, params (string Name, object? Value)[] arguments) =>
        await _writable.Client.CallToolAsync(tool, arguments.ToDictionary(argument => argument.Name, argument => argument.Value), cancellationToken: Ct);

    private async Task AssertRefusedAsync(string tool, params (string Name, object? Value)[] arguments)
    {
        CallToolResult result;
        try
        {
            result = await CallAsync(tool, arguments);
        }
        catch (McpException)
        {
            return;
        }

        Assert.True(result.IsError, $"{tool} must be refused: {string.Join(", ", arguments.Select(argument => argument.Name + "=" + Shorten(argument.Value as string)))}");
    }

    private static string Shorten(string? value) => value is null ? "null" : value[..Math.Min(80, value.Length)];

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
}
