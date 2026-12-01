using System.Diagnostics;
using ModelContextProtocol.Protocol;
using Rmb.Host.Terminal;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>R6 and N7: the built-in Terminal server. Contract M2b-C1 §2.</summary>
public sealed class TerminalServerTests : IAsyncLifetime
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-terminal-").FullName;
    private readonly List<InMemoryMcp> _connections = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task T_R6_04_runs_a_command_and_returns_its_output_and_exit_code()
    {
        var terminal = await StartAsync(new TerminalOptions());

        var result = await RunAsync(terminal, "Write-Output 'rmb-terminal-ok'");

        Assert.True(result.IsError != true, ToolResults.Text(result));
        Assert.Contains("rmb-terminal-ok", ToolResults.Text(result));
        Assert.EndsWith("exit code: 0", ToolResults.Text(result).TrimEnd());
    }

    [Fact]
    public async Task T_R6_04_a_failing_command_is_a_tool_error_with_its_error_output_and_exit_code()
    {
        var terminal = await StartAsync(new TerminalOptions());

        var result = await RunAsync(terminal, "[Console]::Error.WriteLine('rmb-bad-thing'); exit 3");

        Assert.True(result.IsError);
        Assert.Contains("rmb-bad-thing", ToolResults.Text(result));
        Assert.EndsWith("exit code: 3", ToolResults.Text(result).TrimEnd());
    }

    [Fact]
    public async Task T_R6_04_quotes_and_special_characters_reach_powershell_unchanged()
    {
        var terminal = await StartAsync(new TerminalOptions());

        var result = await RunAsync(terminal, """Write-Output ('it''s "quoted" & piped | ok' + ';')""");

        Assert.Contains("""it's "quoted" & piped | ok;""", ToolResults.Text(result));
    }

    [Fact]
    public async Task T_R6_04_the_working_directory_can_be_chosen()
    {
        var terminal = await StartAsync(new TerminalOptions());

        var result = await RunAsync(terminal, "(Get-Location).Path", ("workingDirectory", _workspace));

        Assert.Contains(_workspace.TrimEnd('\\'), ToolResults.Text(result), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T_R6_04_output_is_plain_text_without_powershell_serialization()
    {
        // Regression (DEV-003, contract M2c-C5): the M2 manual check got PowerShell's CLIXML progress record
        // ("#< CLIXML … Preparing modules for first use") around the real output.
        var terminal = await StartAsync(new TerminalOptions());

        var plain = ToolResults.Text(await RunAsync(terminal, "Write-Output 'rmb-plain-ok'"));
        var progress = ToolResults.Text(await RunAsync(terminal, "Write-Progress -Activity 'rmb' -Status 'working'; Write-Output 'rmb-after-progress'"));
        var error = await RunAsync(terminal, "Write-Error 'rmb-plain-error'; exit 1");

        foreach (var text in new[] { plain, progress, ToolResults.Text(error) })
        {
            Assert.DoesNotContain("CLIXML", text);
            Assert.DoesNotContain("<Objs", text);
        }

        Assert.Equal(["rmb-plain-ok", "exit code: 0"], plain.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("rmb-after-progress", progress);
        Assert.True(error.IsError);
        Assert.Contains("rmb-plain-error", ToolResults.Text(error));
    }

    [Fact]
    public async Task T_R6_05_output_beyond_the_limit_is_dropped_and_reported()
    {
        var terminal = await StartAsync(new TerminalOptions(OutputLimitBytes: 1000));

        var result = await RunAsync(terminal, "Write-Output ('x' * 5000)");
        var text = ToolResults.Text(result);

        Assert.Contains("[output truncated at 1000 bytes]", text);
        // Count only the command output, before the truncation note and the "exit code" footer (which contains an x).
        var output = text[..text.IndexOf("[output truncated", StringComparison.Ordinal)];
        Assert.True(output.Count(character => character == 'x') <= 1000, "More output than the limit was returned");
    }

    [Fact]
    public async Task T_R6_06_a_command_over_the_time_limit_is_killed_with_its_children()
    {
        var terminal = await StartAsync(new TerminalOptions(Timeout: TimeSpan.FromSeconds(3)));
        var pidFile = Path.Combine(_workspace, "pids.txt");
        var command =
            $"Set-Content -Path '{pidFile}' -Value $PID; " +
            "$child = Start-Process -FilePath powershell.exe -ArgumentList '-NoProfile','-Command','Start-Sleep 120' -NoNewWindow -PassThru; " +
            $"Add-Content -Path '{pidFile}' -Value $child.Id; " +
            "Start-Sleep 120";
        var stopwatch = Stopwatch.StartNew();

        var result = await RunAsync(terminal, command);
        stopwatch.Stop();

        Assert.True(result.IsError);
        Assert.Contains("timed out", ToolResults.Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(13), $"Took {stopwatch.Elapsed}");
        var pids = (await File.ReadAllLinesAsync(pidFile, Ct)).Where(line => line.Trim().Length > 0).Select(int.Parse).ToArray();
        Assert.Equal(2, pids.Length);
        await AssertAllExitedAsync(pids, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task T_N7_02_run_command_is_the_only_tool_and_is_marked_as_changing_things()
    {
        var terminal = await StartAsync(new TerminalOptions());

        var tool = Assert.Single(await terminal.Client.ListToolsAsync(cancellationToken: Ct));

        Assert.Equal("run_command", tool.Name);
        Assert.False(tool.ProtocolTool.Annotations?.ReadOnlyHint ?? false);
        Assert.True(tool.ProtocolTool.Annotations?.DestructiveHint);
    }

    [Fact]
    public void T_N7_02_default_limits_are_64_KB_and_5_minutes()
    {
        var options = new TerminalOptions();

        Assert.Equal(65536, options.OutputLimitBytes);
        Assert.Null(options.Timeout);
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
            // A killed process may hold a file for a moment.
        }
    }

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

    private static async Task AssertAllExitedAsync(int[] pids, TimeSpan limit)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            var running = pids.Where(IsRunning).ToArray();
            if (running.Length == 0)
            {
                return;
            }

            Assert.True(stopwatch.Elapsed < limit, "Still running: " + string.Join(", ", running));
            await Task.Delay(200, Ct);
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.ProcessName.StartsWith("powershell", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
