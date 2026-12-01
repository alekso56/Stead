using System.Diagnostics;

namespace Rmb.Integration.Tests;

/// <summary>
/// The Docker host that runs the test containers. Its address comes from the environment variable
/// RMB_TEST_DOCKER_HOST, otherwise from host.override in the user's ~/.testcontainers.properties,
/// otherwise localhost. Keeps machine-specific addresses out of the repository.
/// </summary>
public static class DockerHost
{
    public static string Address =>
        Environment.GetEnvironmentVariable("RMB_TEST_DOCKER_HOST") is { Length: > 0 } value
            ? value
            : TestcontainersHostOverride() ?? "localhost";

    /// <summary>
    /// Runs the docker CLI with the current context (or DOCKER_HOST) and returns exit code and output.
    /// </summary>
    public static async Task<(int ExitCode, string Output)> RunAsync(string workingDirectory, CancellationToken cancellationToken, params string[] arguments)
    {
        var start = new ProcessStartInfo("docker", arguments)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (CliDockerHost(Environment.GetEnvironmentVariable("DOCKER_HOST")) is { } cliHost)
        {
            start.Environment["DOCKER_HOST"] = cliHost;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, (await output) + (await error));
    }

    /// <summary>
    /// Testcontainers (Docker.DotNet) accepts a named pipe in DOCKER_HOST only as npipe://./pipe/NAME, the docker CLI
    /// only as npipe:////./pipe/NAME. The deployment gate sets the first form; the CLI gets the same pipe in its form.
    /// Returns null when DOCKER_HOST needs no change.
    /// </summary>
    public static string? CliDockerHost(string? dockerHost) =>
        dockerHost is not null && dockerHost.StartsWith("npipe://./", StringComparison.OrdinalIgnoreCase)
            ? "npipe:////./" + dockerHost["npipe://./".Length..]
            : null;

    private static string? TestcontainersHostOverride()
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".testcontainers.properties");
        if (!File.Exists(file))
        {
            return null;
        }

        return File.ReadLines(file)
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("host.override=", StringComparison.Ordinal))
            .Select(line => line["host.override=".Length..].Trim())
            .FirstOrDefault(value => value.Length > 0);
    }
}
