using System.Diagnostics;
using Rmb.RelayClient;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>DEV-014: the Bridge app takes over from a hidden service (spec §3.7 item 2). Contract M3i-C1 §4.</summary>
[Collection(RelayCollection.Name)]
public sealed class BridgeTakeoverTests(RelayContainer relay) : IAsyncDisposable
{
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TakeoverLimit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);

    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-takeover-").FullName;
    private readonly List<Process> _processes = [];
    private readonly List<string> _dataFolders = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string BridgeApp => Path.Combine(RepositoryPaths.Root, "src", "Rmb.Bridge.Tray", "bin",
        RepositoryPaths.Configuration, "net10.0-windows", "Rmb.Bridge.Tray.exe");

    [Fact]
    public async Task T_START_20_the_bridge_app_ends_the_hidden_service_for_its_folder_and_takes_over()
    {
        var data = await InitAsync("own");
        var service = Start(TestChain.BridgeExecutable, "serve", "--data-dir", data);
        await WaitUntilAsync(() => IsLocked(data), StartLimit, "the hidden service to hold serve.lock");

        var app = StartBridgeApp(data);

        await WaitUntilAsync(() => service.HasExited, TakeoverLimit, "the hidden service to end");
        await Task.Delay(Settle, Ct);
        Assert.False(app.HasExited, "The Bridge app quit after the takeover");
        Assert.True(IsLocked(data), "The Bridge app doesn't hold serve.lock");
    }

    [Fact]
    public async Task T_START_21_a_hidden_service_for_another_folder_keeps_running()
    {
        var own = await InitAsync("own");
        var other = await InitAsync("other");
        var otherService = Start(TestChain.BridgeExecutable, "serve", "--data-dir", other);
        await WaitUntilAsync(() => IsLocked(other), StartLimit, "the other hidden service to hold serve.lock");

        var app = StartBridgeApp(own);

        await WaitUntilAsync(() => IsLocked(own), StartLimit, "the Bridge app to hold its own serve.lock");
        await Task.Delay(Settle, Ct);
        Assert.False(otherService.HasExited, "The Bridge app ended a service for another data folder");
        Assert.False(app.HasExited, "The Bridge app quit");
        Assert.True(IsLocked(other));
    }

    [Fact]
    public async Task T_START_22_a_second_background_start_exits_without_opening_the_running_bridge_window()
    {
        var data = await InitAsync("own");
        var first = StartBridgeApp(data);
        await WaitUntilAsync(() => IsLocked(data), StartLimit, "the Bridge app to hold serve.lock");
        first.Refresh();
        Assert.Equal(IntPtr.Zero, first.MainWindowHandle);

        var second = StartBridgeApp(data);

        await WaitUntilAsync(() => second.HasExited, TimeSpan.FromSeconds(10), "the second Bridge app to exit");
        Assert.Equal(0, second.ExitCode);
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        first.Refresh();
        Assert.False(first.HasExited, "The running Bridge app quit");
        Assert.Equal(IntPtr.Zero, first.MainWindowHandle);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var process in _processes)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
            process.Dispose();
        }
        foreach (var folder in _dataFolders)
        {
            await TestChain.StopBridgeServicesForAsync(folder);
            DeviceIdentity.Delete(folder);
        }
        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch (IOException)
        {
            // Left for the OS temp cleanup if a process still holds a file.
        }
    }

    private async Task<string> InitAsync(string name)
    {
        var data = Path.Combine(_workspace, name);
        _dataFolders.Add(data);
        var (exitCode, output) = await ConsoleProcess.RunAsync(TestChain.BridgeExecutable, StartLimit,
            "init", "--data-dir", data, "--relay-url", relay.RelayUrl, "--device-name", "takeover-" + name);
        Assert.True(exitCode == 0, output);
        return data;
    }

    private Process StartBridgeApp(string data)
    {
        Assert.True(File.Exists(BridgeApp), "Build Rmb.Bridge.Tray first; expected " + BridgeApp);
        // A profile of its own keeps the app away from the real user's AI app settings.
        var profile = Path.Combine(_workspace, "profile");
        Directory.CreateDirectory(profile);
        return Start(BridgeApp, "--background", "--profile", profile, "--data-dir", data);
    }

    private Process Start(string executable, params string[] arguments)
    {
        var process = Process.Start(new ProcessStartInfo(executable, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }) ?? throw new InvalidOperationException("Could not start " + executable);
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _processes.Add(process);
        return process;
    }

    private static bool IsLocked(string data)
    {
        try
        {
            using var stream = new FileStream(Path.Combine(data, "serve.lock"), FileMode.Open, FileAccess.Write, FileShare.Read);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan limit, string what)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(stopwatch.Elapsed < limit, $"Waited {limit.TotalSeconds:0} s for {what}");
            await Task.Delay(200, Ct);
        }
    }
}
