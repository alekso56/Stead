using System.Diagnostics;

namespace Rmb.Bridge.App;

/// <summary>How rmb-mcp starts the Bridge when none is running (M3i-C1 §2).</summary>
public static class BridgeStart
{
    public static ProcessStartInfo For(string baseDirectory, string dataDirectory)
    {
        var tray = Path.Combine(baseDirectory, "Rmb.Bridge.Tray.exe");
        var hasTray = File.Exists(tray);
        return new ProcessStartInfo(hasTray ? tray : Path.Combine(baseDirectory, "Rmb.Bridge.exe"),
            [hasTray ? "--background" : "serve", "--data-dir", dataDirectory])
        {
            WorkingDirectory = baseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            // The started process must never inherit the shim's MCP stdio handles.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
    }
}
