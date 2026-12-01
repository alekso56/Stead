using System.Buffers;
using System.ComponentModel;
using System.IO.Pipes;
using System.Text;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Rmb.Host.Terminal;

/// <summary>Limits for the Terminal server; a null timeout means 5 minutes (M2b-C1 §2); the default folder from M3bG-C1 §1.2.</summary>
public sealed record TerminalOptions(int OutputLimitBytes = 65536, TimeSpan? Timeout = null, string? DefaultWorkingDirectory = null);

/// <summary>The built-in Terminal MCP server.</summary>
public static class TerminalServer
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(8);

    // Windows PowerShell uses CLIXML for redirected host streams when launched with -EncodedCommand.
    // Only this fixed launcher goes on the command line. The user script still arrives over stdin.
    private const string Launcher = """
        [Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        $OutputEncoding = [Console]::OutputEncoding
        . ([ScriptBlock]::Create([Console]::In.ReadToEnd())) 2>&1 | Microsoft.PowerShell.Core\ForEach-Object {
            if ($_ -is [System.Management.Automation.ErrorRecord]) {
                [Console]::Error.WriteLine($_.ToString())
            } else {
                # Keep a collection written as one output object intact.
                ,$_
            }
        }
        """;

    /// <summary>Resolves the folder a command runs in (M3bG-C1 §1.2).</summary>
    public static string ResolveWorkingDirectory(string? requested, string? defaultDirectory)
    {
        var baseDirectory = defaultDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(requested))
        {
            return baseDirectory;
        }

        return Path.GetFullPath(Path.IsPathRooted(requested) ? requested : Path.Combine(baseDirectory, requested));
    }

    public static McpServerOptions CreateServerOptions(TerminalOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.OutputLimitBytes);
        var timeout = options.Timeout ?? DefaultTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);

        Task<CallToolResult> RunCommand(string command, string? workingDirectory = null, CancellationToken cancellationToken = default) =>
            RunAsync(command, workingDirectory, options, timeout, cancellationToken);

        return new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "terminal", Version = "1.0" },
            ToolCollection =
            [
                McpServerTool.Create(RunCommand, new McpServerToolCreateOptions
                {
                    Name = "run_command",
                    Description = options.DefaultWorkingDirectory is null
                        ? "Run a Windows PowerShell command. The working directory defaults to the user's profile folder."
                        : "Run a Windows PowerShell command. Without workingDirectory it runs in the owner's first shared folder.",
                    ReadOnly = false,
                    Destructive = true,
                    OpenWorld = true,
                }),
            ],
        };
    }

    private static async Task<CallToolResult> RunAsync(
        string command, string? workingDirectory, TerminalOptions options, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (command is null)
        {
            return TextResult("A command is required.", isError: true);
        }

        using var commandTimeout = new CancellationTokenSource(timeout);
        using var untilStopped = CancellationTokenSource.CreateLinkedTokenSource(commandTimeout.Token, cancellationToken);
        using var cleanup = new CancellationTokenSource();
        var output = new StringBuilder();
        string? stopReason = null;
        try
        {
            var directory = ResolveWorkingDirectory(workingDirectory, options.DefaultWorkingDirectory);
            untilStopped.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(workingDirectory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            using var commandPipe = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            using var outputPipe = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);

            untilStopped.Token.ThrowIfCancellationRequested();
            using var process = WindowsCommandProcess.Start(powerShell, $"-NoProfile -NonInteractive -Command \"{Launcher}\"",
                directory, commandPipe.ClientSafePipeHandle, outputPipe.ClientSafePipeHandle);
            commandPipe.DisposeLocalCopyOfClientHandle();
            outputPipe.DisposeLocalCopyOfClientHandle();

            var readOutput = CaptureOutputAsync(outputPipe, options.OutputLimitBytes, output, cleanup.Token);
            var sendCommand = SendCommandAsync(commandPipe, command, untilStopped.Token);
            try
            {
                await sendCommand.WaitAsync(untilStopped.Token);
                await process.WaitForExitAsync(untilStopped.Token);
            }
            catch (OperationCanceledException) when (untilStopped.IsCancellationRequested)
            {
                stopReason = StopReason(commandTimeout);
            }
            finally
            {
                cleanup.CancelAfter(CleanupTimeout);
                try
                {
                    await process.StopTreeAsync(cleanup.Token);
                }
                finally
                {
                    if (stopReason is not null)
                    {
                        await Task.WhenAll(readOutput, sendCommand).WaitAsync(cleanup.Token);
                    }
                    else
                    {
                        await readOutput.WaitAsync(cleanup.Token);
                    }
                }
            }

            var exitCode = process.GetExitCode();
            if (stopReason is not null)
            {
                AppendLine(output, stopReason);
            }

            AppendLine(output, FormattableString.Invariant($"exit code: {exitCode}"));
            return TextResult(output.ToString(), isError: stopReason is not null || exitCode != 0);
        }
        catch (OperationCanceledException) when (cleanup.IsCancellationRequested)
        {
            return TextResult($"{stopReason ?? "PowerShell finished."} Process or output cleanup timed out.", isError: true);
        }
        catch (OperationCanceledException) when (untilStopped.IsCancellationRequested)
        {
            return TextResult(StopReason(commandTimeout), isError: true);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return TextResult($"{stopReason ?? "Could not run the PowerShell command."} {exception.Message}", isError: true);
        }
    }

    private static string StopReason(CancellationTokenSource commandTimeout) =>
        commandTimeout.IsCancellationRequested ? "The command timed out." : "The command was cancelled.";

    private static async Task SendCommandAsync(Stream pipe, string command, CancellationToken cancellationToken)
    {
        using (pipe)
        {
            try
            {
                // Send the exact script separately, with no command-line parsing or command-line length limit.
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(command), cancellationToken);
            }
            catch (IOException) when (cancellationToken.IsCancellationRequested)
            {
                // Stopping the job also closes the child's reader.
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller reports the timeout or cancellation after the job has stopped.
            }
        }
    }

    private static async Task CaptureOutputAsync(Stream pipe, int limit, StringBuilder output, CancellationToken cancellationToken)
    {
        using var retained = new MemoryStream();
        var buffer = new byte[4096];
        var truncated = false;
        int count;
        while ((count = await pipe.ReadAsync(buffer, cancellationToken)) != 0)
        {
            var keep = Math.Min(count, limit - (int)retained.Length);
            retained.Write(buffer, 0, keep);
            truncated |= keep != count;
        }

        var remaining = retained.GetBuffer().AsSpan(0, (int)retained.Length);
        var utf8Bytes = 0;
        Span<char> chars = stackalloc char[2];
        while (!remaining.IsEmpty)
        {
            var status = Rune.DecodeFromUtf8(remaining, out var rune, out var consumed);
            if ((truncated && status == OperationStatus.NeedMoreData) || rune.Utf8SequenceLength > limit - utf8Bytes)
            {
                truncated = true;
                break;
            }

            output.Append(chars[..rune.EncodeToUtf16(chars)]);
            utf8Bytes += rune.Utf8SequenceLength;
            remaining = remaining[consumed..];
        }

        if (truncated)
        {
            AppendLine(output, FormattableString.Invariant($"[output truncated at {limit} bytes]"));
        }
    }

    private static void AppendLine(StringBuilder output, string line)
    {
        if (output.Length > 0 && output[^1] != '\n')
        {
            output.Append('\n');
        }

        output.Append(line);
    }

    private static CallToolResult TextResult(string text, bool isError) => new()
    {
        IsError = isError,
        Content = [new TextContentBlock { Text = text }],
    };
}
