using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Rmb.Install;

/// <summary>Start at sign-in (M3c-C1 §4).</summary>
public interface IRunAtSignIn
{
    bool IsEnabled { get; }

    void Enable(string executablePath);

    void Disable();
}

/// <summary>HKCU Run value "RemoteHelp" (M3c-C1 §4).</summary>
[SupportedOSPlatform("windows")]
public sealed class RegistryRunAtSignIn(string keyPath = RegistryRunAtSignIn.RunKeyPath, string? currentLauncher = null) : IRunAtSignIn
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "RemoteHelp";

    /// <summary>The installed launcher for the Run value (M3cF-C1 §2).</summary>
    public static string InstalledLauncher(string rootAppDirectory, string mainExe) =>
        Path.Combine(rootAppDirectory, "current", mainExe);

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            var value = key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (currentLauncher is null)
            {
                return value is not null;
            }

            if (value is not string command || command.Length == 0 || command[0] != '"')
            {
                return false;
            }
            var closeQuote = command.IndexOf('"', 1);
            return closeQuote > 1 && string.Equals(command[1..closeQuote], currentLauncher, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Enable(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (executablePath.Contains('"') || executablePath.Any(char.IsControl))
        {
            throw new ArgumentException("The launcher path contains an invalid character.", nameof(executablePath));
        }
        using var key = Registry.CurrentUser.CreateSubKey(keyPath);
        key.SetValue(ValueName, $"\"{executablePath}\" --autostart", RegistryValueKind.String);
    }

    public void Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
