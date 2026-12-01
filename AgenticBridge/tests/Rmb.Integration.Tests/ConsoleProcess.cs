using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Rmb.Integration.Tests;

/// <summary>A started executable whose stdout lines can be awaited and whose stdin can be written.</summary>
public sealed class ConsoleProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
    private readonly List<string> _seen = [];

    private ConsoleProcess(Process process)
    {
        _process = process;
        _process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                _lines.Writer.TryWrite(e.Data);
            }
        };
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                _lines.Writer.TryWrite("[stderr] " + e.Data);
            }
        };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public bool HasExited => _process.HasExited;

    public static ConsoleProcess Start(string executable, params string[] arguments)
    {
        var process = Process.Start(new ProcessStartInfo(executable, arguments)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Could not start " + executable);
        return new ConsoleProcess(process);
    }

    /// <summary>Runs an executable to completion and returns its exit code and all output.</summary>
    public static async Task<(int ExitCode, string Output)> RunAsync(string executable, TimeSpan timeout, params string[] arguments)
    {
        await using var process = Start(executable, arguments);
        using var deadline = new CancellationTokenSource(timeout);
        await process._process.WaitForExitAsync(deadline.Token);
        process._process.WaitForExit();
        process._lines.Writer.TryComplete();
        var output = new List<string>();
        await foreach (var line in process._lines.Reader.ReadAllAsync(CancellationToken.None))
        {
            output.Add(line);
        }

        return (process._process.ExitCode, string.Join("\n", output));
    }

    public Task WriteLineAsync(string line) => _process.StandardInput.WriteLineAsync(line);

    /// <summary>Waits for the process to exit and returns its exit code. Remaining output stays readable.</summary>
    public async Task<int> WaitForExitAsync(TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            await _process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"The process did not exit within {timeout}. Output so far:\n" + string.Join("\n", _seen));
        }

        _process.WaitForExit();
        return _process.ExitCode;
    }

    /// <summary>All lines read so far by WaitForLineAsync, plus any still queued.</summary>
    public IReadOnlyList<string> DrainOutput()
    {
        while (_lines.Reader.TryRead(out var line))
        {
            _seen.Add(line);
        }

        return _seen.ToArray();
    }

    /// <summary>Waits for a stdout line matching the pattern and returns the match.</summary>
    public async Task<Match> WaitForLineAsync(string pattern, TimeSpan timeout)
    {
        var regex = new Regex(pattern);
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            while (true)
            {
                var line = await _lines.Reader.ReadAsync(deadline.Token);
                _seen.Add(line);
                var match = regex.Match(line);
                if (match.Success)
                {
                    return match;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"No line matching '{pattern}' within {timeout}. Output so far:\n" + string.Join("\n", _seen));
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync(CancellationToken.None);
        }

        _process.Dispose();
    }
}
