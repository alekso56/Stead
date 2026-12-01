using System.IO;
using System.Windows;
using Rmb.Bridge.Connect;
using Rmb.Install;
using Rmb.RelayClient;
using Velopack;

namespace Rmb.Bridge.Tray;

public static class Program
{
    private static readonly TimeSpan UninstallDeadline = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan VelopackLogCleanupDelay = TimeSpan.FromMinutes(5);

    [STAThread]
    public static int Main(string[] args)
    {
        var velopack = VelopackApp.Build();
        try
        {
            var restartedForUpdate = false;
            // Only the signed-update coordinator may apply a cached package.
            velopack.SetAutoApplyOnStartup(false)
                .OnRestarted(_ => restartedForUpdate = true)
                .OnBeforeUninstallFastCallback(_ => CleanUpBeforeUninstall())
                .Run();

            var options = ParseOptions(args);
            using var instance = new SingleInstance(options.DataDirectory);
            if (!instance.IsPrimary)
            {
                instance.OpenPrimary();
                return 0;
            }

            void Log(string message) => BridgeUpdateLog.Write(options.DataDirectory, message);

            var platform = VelopackUpdatePlatform.FromAssembly(typeof(Program).Assembly, "bridge", options.DataDirectory);
            UpdateCoordinator? updates = null;
            UpdatedNotice? updated = null;
            if (platform is null)
            {
                Log("UPDATES OFF");
            }
            else if (platform.IsInstalled)
            {
                updates = platform.CreateCoordinator(TimeProvider.System, Log);
                // The updater also restarts the old version after an unsuccessful apply.
                if (restartedForUpdate)
                {
                    updated = UpdateCoordinator.TakeUpdatedNotice(options.DataDirectory, platform.CurrentVersion);
                }
                if (restartedForUpdate && updated is null)
                {
                    Log("UPDATE UNAVAILABLE");
                }
                else if (updates.ApplyPendingAtStart(args))
                {
                    return 0;
                }
                updated ??= UpdateCoordinator.TakeUpdatedNotice(options.DataDirectory, platform.CurrentVersion);
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var runtime = new BridgeApplication(app, instance, options, updates, args, updated, Log);
            return app.Run();
        }
        catch (Exception exception)
        {
            ShowError($"Bridge could not run. {exception.GetBaseException().Message}");
            return 1;
        }
    }

    private static void CleanUpBeforeUninstall()
    {
        try
        {
            var report = Task.Run(() =>
            {
                var folders = UserFolders.Current();
                var cleanup = BridgeUninstall.CleanUp(
                    Path.Combine(folders.LocalAppData, "RMB"), folders, null, TimeProvider.System);
                var velopackFolder = Path.Combine(folders.LocalAppData, "velopack");
                var plan = VelopackLogCleanup.Plan(velopackFolder, "RemoteMcpBridge");
                VelopackLogCleanup.ScheduleAfterExit(plan, velopackFolder, VelopackLogCleanupDelay);
                return cleanup;
            }).WaitAsync(UninstallDeadline).GetAwaiter().GetResult();
            if (report.Problems.Count > 0)
            {
                Environment.Exit(1);
            }
        }
        catch (Exception)
        {
            // Timeouts and unexpected cleanup failures must bypass the startup error dialog.
            Environment.Exit(1);
        }
    }

    internal static void ShowError(string message) =>
        MessageBox.Show(message, "Bridge", MessageBoxButton.OK, MessageBoxImage.Error);

    private static BridgeOptions ParseOptions(string[] args)
    {
        string? directory = null;
        string? profile = null;
        string? claude = null;
        for (var index = 0; index < args.Length; index += 2)
        {
            if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1])
                || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Missing value for {args[index]}.");
            }

            switch (args[index])
            {
                case "--data-dir" when directory is null:
                    directory = args[index + 1];
                    break;
                case "--profile" when profile is null:
                    profile = args[index + 1];
                    break;
                case "--claude-cli" when claude is null:
                    claude = args[index + 1];
                    break;
                default:
                    throw new ArgumentException($"Unknown or repeated option {args[index]}.");
            }
        }

        var folders = profile is null ? UserFolders.Current() : UserFolders.UnderProfile(Path.GetFullPath(profile));
        if (profile is not null)
        {
            // A supplied profile uses file-based configuration unless its CLI is explicitly supplied.
            claude ??= "none";
        }
        return new BridgeOptions(Path.GetFullPath(directory ?? Path.Combine(folders.LocalAppData, "RMB")), folders, claude);
    }
}

internal sealed record BridgeOptions(string DataDirectory, UserFolders Folders, string? ClaudeCli);
