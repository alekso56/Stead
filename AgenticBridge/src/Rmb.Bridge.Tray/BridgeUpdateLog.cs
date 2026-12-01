using System.IO;

namespace Rmb.Bridge.Tray;

internal static class BridgeUpdateLog
{
    internal static void Write(string dataDirectory, string message)
    {
        Directory.CreateDirectory(dataDirectory);
        var line = FormattableString.Invariant($"{DateTimeOffset.UtcNow:O} {message.ReplaceLineEndings(" ")}{Environment.NewLine}");
        File.AppendAllText(Path.Combine(dataDirectory, "bridge.log"), line);
    }
}
