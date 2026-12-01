using System.IO;
using System.Reflection;
using Rmb.RelayClient;

namespace Rmb.Host.App;

internal sealed class HostPreferences
{
    private const string AutoStartArgument = "--autostart";

    internal HostPreferences(string[] args)
    {
        AutoStart = IsAutoStart(args);
        DirectoryPath = args.Where(arg => arg != AutoStartArgument).ToArray() switch
        {
            [] => DefaultDirectory,
            ["--data-dir", var path] when !string.IsNullOrWhiteSpace(path) => Path.GetFullPath(path),
            _ => throw new ArgumentException("Usage: RemoteHelp [--data-dir <folder>] [--autostart]"),
        };
    }

    internal static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RMB", "host");

    internal static bool IsAutoStart(string[] args) => args.Contains(AutoStartArgument, StringComparer.Ordinal);

    internal bool AutoStart { get; }

    internal string DirectoryPath { get; }

    private string UiStatePath => Path.Combine(DirectoryPath, "ui-state.json");

    internal static Uri? PackagedRelay()
    {
        var value = typeof(HostPreferences).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "RelayUrl")?.Value;
        return value is null ? null : new Uri(value, UriKind.Absolute);
    }

    internal HostSettings? Load()
    {
        try
        {
            var settings = DeviceStorage.Read<HostSettings>(Path.Combine(DirectoryPath, "settings.json"));
            return settings with { DataDirectory = DirectoryPath };
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    internal void Save(HostSettings settings)
    {
        Directory.CreateDirectory(DirectoryPath);
        DeviceStorage.Write(Path.Combine(DirectoryPath, "settings.json"), settings);
    }

    internal bool HasShownTrayNotice()
    {
        try
        {
            return DeviceStorage.Read<UiState>(UiStatePath).TrayNoticeShown;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    internal void SaveTrayNoticeShown() => DeviceStorage.Write(UiStatePath, new UiState(TrayNoticeShown: true));

    private sealed record UiState(bool TrayNoticeShown);
}
