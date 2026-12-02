using System.Diagnostics;
using Rmb.Bridge.App;

namespace Rmb.Bridge.Tests;

/// <summary>DEV-014: rmb-mcp starts the Bridge app in the background (spec §3.7 item 1). Contract M3i-C1 §2.</summary>
public sealed class BridgeStartTests : IDisposable
{
    private const string Data = @"C:\Users\Sam\AppData\Local\RMB";

    private readonly string _folder = Directory.CreateTempSubdirectory("rmb-start-").FullName;

    [Fact]
    public void T_START_01_the_bridge_app_starts_in_the_background_when_it_is_installed_next_to_rmb_mcp()
    {
        File.WriteAllBytes(Path.Combine(_folder, "Rmb.Bridge.Tray.exe"), []);
        File.WriteAllBytes(Path.Combine(_folder, "Rmb.Bridge.exe"), []);

        var start = BridgeStart.For(_folder, Data);

        Assert.Equal(Path.Combine(_folder, "Rmb.Bridge.Tray.exe"), start.FileName);
        Assert.Equal(["--background", "--data-dir", Data], start.ArgumentList.ToArray());
        AssertDetached(start);
    }

    [Fact]
    public void T_START_02_without_the_bridge_app_the_hidden_service_starts_as_before()
    {
        File.WriteAllBytes(Path.Combine(_folder, "Rmb.Bridge.exe"), []);

        var start = BridgeStart.For(_folder, Data);

        Assert.Equal(Path.Combine(_folder, "Rmb.Bridge.exe"), start.FileName);
        Assert.Equal(["serve", "--data-dir", Data], start.ArgumentList.ToArray());
        AssertDetached(start);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void AssertDetached(ProcessStartInfo start)
    {
        Assert.Equal(_folder, start.WorkingDirectory);
        Assert.False(start.UseShellExecute);
        Assert.True(start.CreateNoWindow);
        // The started process must never inherit the shim's MCP stdio handles.
        Assert.True(start.RedirectStandardInput);
        Assert.True(start.RedirectStandardOutput);
        Assert.True(start.RedirectStandardError);
    }
}
