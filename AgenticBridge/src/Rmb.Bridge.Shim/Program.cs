using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using Rmb.Bridge.App;

var directory = args switch
{
    [] => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RMB"),
    ["--data-dir", var value] => value,
    _ => null,
};
if (directory is null)
{
    Console.Error.WriteLine("Usage: rmb-mcp [--data-dir <dir>]");
    return 1;
}

try
{
    directory = Path.GetFullPath(directory);
    await using var pipe = await ConnectToBridgeAsync(directory);
    using var copying = new CancellationTokenSource();
    using var stdin = Console.OpenStandardInput();
    using var stdout = Console.OpenStandardOutput();

    var fromBridge = pipe.CopyToAsync(stdout, copying.Token);
    var toBridge = Task.Run(() => stdin.CopyToAsync(pipe, copying.Token));
    try
    {
        await await Task.WhenAny(fromBridge, toBridge);
    }
    finally
    {
        await copying.CancelAsync();
    }

    return 0;
}
catch (Exception exception) when (exception is IOException or TimeoutException or Win32Exception
    or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
{
    Console.Error.WriteLine($"rmb-mcp: {exception.Message}");
    return 1;
}

static async Task<NamedPipeClientStream> ConnectToBridgeAsync(string directory)
{
    var name = BridgePipe.NameFor(directory);
    var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    try
    {
        try
        {
            await pipe.ConnectAsync(150);
            return pipe;
        }
        catch (TimeoutException)
        {
            // Start the service when the initial pipe probe finds no available instance.
        }

        var executable = Path.Combine(AppContext.BaseDirectory, "Rmb.Bridge.exe");
        using var service = Process.Start(new ProcessStartInfo(executable, ["serve", "--data-dir", directory])
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            // The service must never inherit the shim's MCP stdio handles.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }) ?? throw new IOException("Could not start the Bridge service.");
        service.StandardInput.Close();
        try
        {
            await pipe.ConnectAsync(10_000);
        }
        catch (TimeoutException)
        {
            var details = service.HasExited ? (await service.StandardError.ReadToEndAsync()).Trim() : string.Empty;
            var reason = string.IsNullOrEmpty(details) ? string.Empty : $" {details}";
            throw new TimeoutException($"The Bridge pipe was unavailable after 10 seconds.{reason}");
        }

        return pipe;
    }
    catch
    {
        await pipe.DisposeAsync();
        throw;
    }
}

