using System.Runtime.Versioning;
using Microsoft.Win32;
using Rmb.Install;

namespace Rmb.Install.Tests;

/// <summary>Start at sign-in, the owner's choice. Contract M3c-C1 §4. Uses a temporary key under HKCU\Software\RMB-Tests.</summary>
[SupportedOSPlatform("windows")]
public sealed class RunAtSignInTests : IDisposable
{
    private const string Launcher = @"C:\Users\Anna\AppData\Local\RemoteHelp\RemoteHelp.exe";
    private readonly string _keyPath = @"Software\RMB-Tests\" + Guid.NewGuid().ToString("N");

    [Fact]
    public void T_AS_01_enable_writes_the_quoted_launcher_with_the_autostart_flag()
    {
        var run = new RegistryRunAtSignIn(_keyPath, Launcher);
        Assert.False(run.IsEnabled);

        run.Enable(Launcher);

        using var key = Registry.CurrentUser.OpenSubKey(_keyPath)!;
        Assert.Equal($"\"{Launcher}\" --autostart", key.GetValue(RegistryRunAtSignIn.ValueName));
        Assert.True(run.IsEnabled);
    }

    [Fact]
    public void T_AS_02_disable_removes_the_value_and_can_run_twice()
    {
        var run = new RegistryRunAtSignIn(_keyPath, Launcher);
        run.Disable();
        run.Enable(Launcher);

        run.Disable();
        run.Disable();

        Assert.False(run.IsEnabled);
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
        Assert.Null(key?.GetValue(RegistryRunAtSignIn.ValueName));
    }

    [Fact]
    public void T_AS_03_an_entry_for_another_copy_does_not_count_as_enabled()
    {
        new RegistryRunAtSignIn(_keyPath).Enable(@"D:\Old\RemoteHelp.exe");

        Assert.False(new RegistryRunAtSignIn(_keyPath, Launcher).IsEnabled);
        Assert.True(new RegistryRunAtSignIn(_keyPath, @"d:\old\remotehelp.exe").IsEnabled);
        Assert.True(new RegistryRunAtSignIn(_keyPath).IsEnabled);
        Assert.Equal(@"Software\Microsoft\Windows\CurrentVersion\Run", RegistryRunAtSignIn.RunKeyPath);
        Assert.Equal("RemoteHelp", RegistryRunAtSignIn.ValueName);
    }

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
}
