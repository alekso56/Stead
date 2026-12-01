namespace Rmb.TestSupport;

/// <summary>Locates the repository and built executables from a test run.</summary>
public static class RepositoryPaths
{
    public static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "RemoteMcpBridge.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName
                ?? throw new InvalidOperationException("RemoteMcpBridge.slnx not found above " + AppContext.BaseDirectory);
        }
    }

    /// <summary>Build configuration of the running test assembly (Debug or Release).</summary>
    public static string Configuration =>
        AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? "Release"
            : "Debug";

    /// <summary>The test fixture MCP server (M2c-C1 §4), built from tests/Rmb.FeatureServer.</summary>
    public static string FeatureServer
    {
        get
        {
            var path = Path.Combine(Root, "tests", "Rmb.FeatureServer", "bin", Configuration, "net10.0", "Rmb.FeatureServer.exe");
            return File.Exists(path) ? path : throw new FileNotFoundException("Build tests/Rmb.FeatureServer first; expected " + path, path);
        }
    }

    /// <summary>Path of a built executable, e.g. Executable("Rmb.Host", "Rmb.Host.exe").</summary>
    public static string Executable(string projectName, string fileName)
    {
        var path = Path.Combine(Root, "src", projectName, "bin", Configuration, "net10.0", fileName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Build {projectName} first; expected {path}", path);
        }

        return path;
    }
}
