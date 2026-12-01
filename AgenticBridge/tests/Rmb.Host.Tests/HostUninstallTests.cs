using System.Runtime.Versioning;
using System.Security.Cryptography;
using Rmb.Install;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>D1: uninstall removes what the Host created. Contract M3c-C1 §3.1.</summary>
[SupportedOSPlatform("windows")]
public sealed class HostUninstallTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rmb-host-uninstall-").FullName;

    private string Rmb => Path.Combine(_root, "RMB");

    private string HostData => Path.Combine(Rmb, "host");

    [Fact]
    public void T_D1_01_the_data_folder_key_and_sign_in_entry_are_removed()
    {
        Directory.CreateDirectory(Path.Combine(HostData, "logs"));
        File.WriteAllText(Path.Combine(HostData, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(HostData, "logs", "old.log"), "x");
        DeviceIdentity.LoadOrCreate(HostData).Dispose();
        Assert.True(KeyExists(HostData));
        var runAtSignIn = new FakeRunAtSignIn { IsEnabled = true };

        var report = HostUninstall.CleanUp(HostData, runAtSignIn);

        Assert.Empty(report.Problems);
        Assert.False(KeyExists(HostData));
        Assert.False(runAtSignIn.IsEnabled);
        Assert.False(Directory.Exists(HostData));
        Assert.False(Directory.Exists(Rmb));
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public void T_D1_02_the_bridge_files_beside_it_stay_and_a_second_run_is_harmless()
    {
        Directory.CreateDirectory(HostData);
        File.WriteAllText(Path.Combine(HostData, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(Rmb, "targets.json"), "[]");
        var runAtSignIn = new FakeRunAtSignIn();

        Assert.Empty(HostUninstall.CleanUp(HostData, runAtSignIn).Problems);
        Assert.Empty(HostUninstall.CleanUp(HostData, runAtSignIn).Problems);

        Assert.False(Directory.Exists(HostData));
        Assert.True(File.Exists(Path.Combine(Rmb, "targets.json")));
    }

    public void Dispose()
    {
        DeviceIdentity.Delete(HostData);
        Directory.Delete(_root, recursive: true);
    }

    private static bool KeyExists(string dataDirectory) =>
        CngKey.Exists(DeviceIdentity.KeyNameFor(dataDirectory), CngProvider.MicrosoftSoftwareKeyStorageProvider);

    private sealed class FakeRunAtSignIn : IRunAtSignIn
    {
        public bool IsEnabled { get; set; }

        public void Enable(string executablePath) => IsEnabled = true;

        public void Disable() => IsEnabled = false;
    }
}
