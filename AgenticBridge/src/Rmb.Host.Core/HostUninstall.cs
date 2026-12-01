using Rmb.Install;
using Rmb.RelayClient;

namespace Rmb.Host;

/// <summary>Removes what the Host created outside its install folder.</summary>
public static class HostUninstall
{
    public static UninstallReport CleanUp(string dataDirectory, IRunAtSignIn runAtSignIn)
    {
        var problems = new List<string>();
        Attempt("Delete the Host device key", () => DeviceIdentity.Delete(dataDirectory));
        Attempt("Remove the Host sign-in entry", () => runAtSignIn.Disable());
        Attempt("Delete the Host data folder", () => DeleteDataDirectory(dataDirectory));
        Attempt("Delete the empty RMB folder", () => RemoveEmptyParent(dataDirectory));
        return new UninstallReport(problems.ToArray());

        void Attempt(string step, Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                // Each cleanup step must run even when an earlier step fails.
                problems.Add($"{step}: {exception.Message}");
            }
        }
    }

    private static void RemoveEmptyParent(string dataDirectory)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory));
        var parent = Directory.GetParent(path);
        if (parent is null || !parent.Name.Equals("RMB", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            if ((File.GetAttributes(parent.FullName) & FileAttributes.ReparsePoint) == 0 &&
                !Directory.EnumerateFileSystemEntries(parent.FullName).Any())
            {
                Directory.Delete(parent.FullName);
            }
        }
        catch (DirectoryNotFoundException)
        {
            // The parent is already gone.
        }
        catch (FileNotFoundException)
        {
            // File.GetAttributes also reports a missing folder this way.
        }
    }

    private static void DeleteDataDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // The data folder is already gone.
        }
    }
}
