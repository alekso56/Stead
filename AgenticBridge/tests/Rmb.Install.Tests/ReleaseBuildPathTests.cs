using System.Diagnostics;
using System.Text;

namespace Rmb.Install.Tests;

/// <summary>DEV-015: release builds record no build-machine paths (spec §5a). Contract M3i-C1 §1.</summary>
public sealed class ReleaseBuildPathTests : IDisposable
{
    private static readonly TimeSpan BuildLimit = TimeSpan.FromMinutes(5);

    private readonly string _copy = Directory.CreateTempSubdirectory("rmb-pathmap-").FullName;

    [Fact]
    public async Task T_PUB_01_a_release_build_of_an_exported_tree_contains_neither_its_folder_nor_the_user_folder()
    {
        var root = RepositoryRoot();
        foreach (var file in new[] { "Directory.Build.props", "Directory.Packages.props", "global.json" })
        {
            File.Copy(Path.Combine(root, file), Path.Combine(_copy, file));
        }
        CopyProject(root, "Rmb.RelayClient");
        CopyProject(root, "Rmb.Tunnel");

        await BuildAsync(Path.Combine("src", "Rmb.Tunnel", "Rmb.Tunnel.csproj"));

        var userFolder = $@"\Users\{Environment.UserName}\";
        foreach (var project in new[] { "Rmb.RelayClient", "Rmb.Tunnel" })
        {
            var assembly = Path.Combine(_copy, "src", project, "bin", "Release", "net10.0", project + ".dll");
            var bytes = await File.ReadAllBytesAsync(assembly, TestContext.Current.CancellationToken);
            foreach (var text in new[] { Encoding.Latin1.GetString(bytes), Encoding.Unicode.GetString(bytes) })
            {
                Assert.DoesNotContain(_copy, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(userFolder, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_copy, recursive: true);
        }
        catch (IOException)
        {
            // Left for the OS temp cleanup if a build server still holds a file.
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "RemoteMcpBridge.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("RemoteMcpBridge.slnx not found above " + AppContext.BaseDirectory);
    }

    private void CopyProject(string root, string project)
    {
        var source = Path.Combine(root, "src", project);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var first = relative.Split(Path.DirectorySeparatorChar)[0];
            if (first is "bin" or "obj")
            {
                continue;
            }
            var target = Path.Combine(_copy, "src", project, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private async Task BuildAsync(string project)
    {
        var start = new ProcessStartInfo("dotnet", ["build", project, "-c", "Release", "-nodeReuse:false", "-v", "q"])
        {
            WorkingDirectory = _copy,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // The test host's own MSBuild settings must not leak into the nested build.
        foreach (var name in start.Environment.Keys.Where(key => key.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(name);
        }
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet build");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(BuildLimit);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        Assert.True(process.ExitCode == 0, $"dotnet build failed:\n{await output}\n{await error}");
    }
}
