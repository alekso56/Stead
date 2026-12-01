using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Data.Sqlite;
using Rmb.Host.Presentation;
using Rmb.Install;
using Velopack;

namespace Rmb.Host.App;

public static class Program
{
    private static readonly TimeSpan UninstallDeadline = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan VelopackLogCleanupDelay = TimeSpan.FromMinutes(5);

    [STAThread]
    public static int Main(string[] args)
    {
        var velopack = VelopackApp.Build();
        RollingLog? log = null;
        try
        {
            var restartedForUpdate = false;
            // Only the signed-update coordinator may apply a cached package.
            velopack.SetAutoApplyOnStartup(false)
                .OnRestarted(_ => restartedForUpdate = true)
                .OnBeforeUninstallFastCallback(_ => CleanUpBeforeUninstall())
                .Run();

            using var instance = new SingleInstance();
            if (!instance.IsPrimary)
            {
                if (!HostPreferences.IsAutoStart(args))
                {
                    instance.OpenPrimary();
                }
                return 0;
            }

            var preferences = new HostPreferences(args);
            log = new RollingLog(Path.Combine(preferences.DirectoryPath, "remote-help.log"), 1024 * 1024, TimeProvider.System);
            var platform = VelopackUpdatePlatform.FromAssembly(typeof(Program).Assembly, "host", preferences.DirectoryPath);
            UpdateCoordinator? updates = null;
            UpdatedNotice? updated = null;
            if (platform is null)
            {
                log.Write("UPDATES OFF");
            }
            else if (platform.IsInstalled)
            {
                updates = platform.CreateCoordinator(TimeProvider.System, log.Write);
                // The updater also restarts the old version after an unsuccessful apply.
                if (restartedForUpdate)
                {
                    updated = UpdateCoordinator.TakeUpdatedNotice(preferences.DirectoryPath, platform.CurrentVersion);
                }
                if (restartedForUpdate && updated is null)
                {
                    log.Write("UPDATE UNAVAILABLE");
                }
                else if (updates.ApplyPendingAtStart(args))
                {
                    return 0;
                }
                updated ??= UpdateCoordinator.TakeUpdatedNotice(preferences.DirectoryPath, platform.CurrentVersion);
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var runtime = new HostApplication(app, preferences, instance, log, HostSignIn.ForInstalledHost(), updates, args, updated);
            return app.Run();
        }
        catch (Exception exception)
        {
            var message = $"Remote help could not run. {exception.GetBaseException().Message}";
            log?.Write("Exit: " + message);
            if (!HostPreferences.IsAutoStart(args))
            {
                log?.Write("Dialog error: " + message);
                ShowError(message);
            }
            return 1;
        }
    }

    private static void CleanUpBeforeUninstall()
    {
        try
        {
            var report = Task.Run(() =>
            {
                var dataReport = HostUninstall.CleanUp(HostPreferences.DefaultDirectory, new RegistryRunAtSignIn());
                var velopackFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "velopack");
                var plan = VelopackLogCleanup.Plan(velopackFolder, "RemoteHelp");
                VelopackLogCleanup.ScheduleAfterExit(plan, velopackFolder, VelopackLogCleanupDelay);
                return dataReport;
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

    internal static bool IsActionError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or CryptographicException or SqliteException or WebSocketException or JsonException or TimeoutException;

    internal static void ShowError(string message) =>
        MessageBox.Show(message, "Remote help", MessageBoxButton.OK, MessageBoxImage.Error);
}
