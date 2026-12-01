using System.Runtime.Versioning;
using Rmb.Install;

namespace Rmb.Install.Tests;

/// <summary>F12 sign-in launcher path and F14 Velopack log cleanup. Contract M3cF-C1 §2, §4.</summary>
[SupportedOSPlatform("windows")]
public sealed class InstallFixTests : IDisposable
{
    private readonly string _velopack = Directory.CreateTempSubdirectory("rmb-velopack-logs-").FullName;

    [Fact]
    public void T_F12_01_the_sign_in_launcher_is_the_current_copy_not_the_title_named_stub()
    {
        Assert.Equal(@"C:\Users\Anna\AppData\Local\RemoteHelp\current\RemoteHelp.exe",
            RegistryRunAtSignIn.InstalledLauncher(@"C:\Users\Anna\AppData\Local\RemoteHelp", "RemoteHelp.exe"));
    }

    [Fact]
    public void T_F14_01_with_the_other_product_still_installed_only_our_logs_go()
    {
        Touch("velopack.log", "velopack_RemoteHelp.log", "velopack_RemoteHelp.1.log", "velopack_RemoteMcpBridge.log");

        var plan = VelopackLogCleanup.Plan(_velopack, "RemoteHelp");

        Assert.Equal(Paths("velopack_RemoteHelp.1.log", "velopack_RemoteHelp.log"), plan.Files.Order(StringComparer.OrdinalIgnoreCase));
        Assert.False(plan.RemoveFolder);
    }

    [Fact]
    public void T_F14_02_the_last_product_also_takes_the_shared_log_and_the_folder()
    {
        Touch("velopack.log", "velopack_RemoteMcpBridge.log");

        var plan = VelopackLogCleanup.Plan(_velopack, "RemoteMcpBridge");

        Assert.Equal(Paths("velopack.log", "velopack_RemoteMcpBridge.log"), plan.Files.Order(StringComparer.OrdinalIgnoreCase));
        Assert.True(plan.RemoveFolder);
    }

    [Fact]
    public void T_F14_03_another_apps_logs_and_similar_names_stay()
    {
        Touch("velopack.log", "velopack_RemoteHelp.log", "velopack_SomeOtherApp.log", "velopack_RemoteHelpers.log", "velopack_RemoteHelp.txt", "notes.log");

        var plan = VelopackLogCleanup.Plan(_velopack, "RemoteHelp");

        Assert.Equal(Paths("velopack_RemoteHelp.log"), plan.Files);
        Assert.False(plan.RemoveFolder);
        Assert.Empty(VelopackLogCleanup.Plan(Path.Combine(_velopack, "missing"), "RemoteHelp").Files);
    }

    [Fact]
    public void T_F14_04_scheduling_refuses_paths_outside_the_velopack_folder()
    {
        var outside = new VelopackLogCleanup.CleanupPlan([Path.Combine(Path.GetTempPath(), "not-velopack.log")], RemoveFolder: false);
        var sneaky = new VelopackLogCleanup.CleanupPlan([Path.Combine(_velopack, "..", "escape.log")], RemoveFolder: false);

        Assert.Throws<ArgumentException>(() => VelopackLogCleanup.ScheduleAfterExit(outside, _velopack, TimeSpan.FromMinutes(5)));
        Assert.Throws<ArgumentException>(() => VelopackLogCleanup.ScheduleAfterExit(sneaky, _velopack, TimeSpan.FromMinutes(5)));
    }

    public void Dispose() => Directory.Delete(_velopack, recursive: true);

    private void Touch(params string[] names)
    {
        foreach (var name in names)
        {
            File.WriteAllText(Path.Combine(_velopack, name), "log");
        }
    }

    private string[] Paths(params string[] names) => names.Select(name => Path.Combine(_velopack, name)).ToArray();
}
