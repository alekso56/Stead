using Rmb.Install;
using Velopack.Locators;

namespace Rmb.Host.App;

internal sealed class HostSignIn(IRunAtSignIn registration, string launcherPath)
{
    internal bool IsEnabled => registration.IsEnabled;

    internal static HostSignIn? ForInstalledHost()
    {
        var locator = VelopackLocator.Current;
        if (locator.CurrentlyInstalledVersion is null || locator.IsPortable || locator.RootAppDir is not { } root)
        {
            return null;
        }

        var launcher = RegistryRunAtSignIn.InstalledLauncher(root, "RemoteHelp.exe");
        return new HostSignIn(new RegistryRunAtSignIn(currentLauncher: launcher), launcher);
    }

    internal void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            registration.Enable(launcherPath);
        }
        else
        {
            registration.Disable();
        }
    }
}
