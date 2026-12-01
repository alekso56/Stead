using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Rmb.Bridge.App;

using var stopping = new CancellationTokenSource();
ConsoleCancelEventHandler cancel = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    stopping.Cancel();
};
Console.CancelKeyPress += cancel;
try
{
    switch (args)
    {
        case ["init", "--data-dir", var directory, "--relay-url", var url, "--device-name", var name]:
            BridgeSetup.Create(directory, new Uri(url, UriKind.Absolute), name);
            return 0;
        case ["pair", var code, "--alias", var alias, "--data-dir", var directory]:
            return await PairAsync(directory, code, alias, stopping.Token);
        case ["remove", var alias, "--data-dir", var directory]:
            return await RemoveAsync(directory, alias, stopping.Token);
        case ["http-enable", "--data-dir", var directory]:
            EnableHttp(directory, port: null);
            return 0;
        case ["http-enable", "--data-dir", var directory, "--port", var port]:
            EnableHttp(directory, HttpEndpointSettings.ParsePort(port));
            return 0;
        case ["http-disable", "--data-dir", var directory]:
            HttpEndpointSettings.Disable(directory);
            return 0;
        case ["serve", "--data-dir", var directory]:
            await BridgeService.RunAsync(directory, stopping.Token);
            return 0;
        case ["apps" or "connect" or "disconnect", ..]:
            return AppCommands.Run(args);
        default:
            Console.Error.WriteLine(
                """
                Usage:
                  Rmb.Bridge init --data-dir <dir> --relay-url <url> --device-name <name>
                  Rmb.Bridge pair <code> --alias <alias> --data-dir <dir>
                  Rmb.Bridge remove <alias> --data-dir <dir>
                  Rmb.Bridge http-enable --data-dir <dir> [--port <n>]
                  Rmb.Bridge http-disable --data-dir <dir>
                  Rmb.Bridge serve --data-dir <dir>
                  Rmb.Bridge apps [--data-dir <dir>] [--profile <dir>] [--claude-cli <path|none>]
                  Rmb.Bridge connect <claude-desktop|claude-code|chatgpt> [--data-dir <dir>] [--profile <dir>] [--claude-cli <path|none>]
                  Rmb.Bridge disconnect <claude-desktop|claude-code|chatgpt> [--data-dir <dir>] [--profile <dir>] [--claude-cli <path|none>]
                """);
            return 1;
    }
}
catch (OperationCanceledException) when (stopping.IsCancellationRequested)
{
    return 0;
}
catch (Exception exception) when (exception is IOException or JsonException or ArgumentException
    or UnauthorizedAccessException or CryptographicException or FormatException or TimeoutException
    or PlatformNotSupportedException or SocketException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
finally
{
    Console.CancelKeyPress -= cancel;
}

static void EnableHttp(string directory, int? port)
{
    var (settings, token) = HttpEndpointSettings.Enable(directory, port);
    Console.WriteLine($"HTTP http://{settings.LoopbackHost}{BridgeHttpEndpoint.Path}");
    Console.WriteLine($"TOKEN {token}");
}

static async Task<int> PairAsync(string directory, string code, string alias, CancellationToken cancellationToken)
{
    var result = await new BridgePairing(directory).PairAsync(code, alias,
        (_, number) => Console.WriteLine($"CONFIRM {number}"), cancellationToken);
    if (result.DeviceId is { } deviceId)
    {
        Console.WriteLine($"PAIRED {deviceId}");
        return 0;
    }

    Console.WriteLine($"REFUSED {result.RefusalReason}");
    return 2;
}

static async Task<int> RemoveAsync(string directory, string alias, CancellationToken cancellationToken)
{
    var deviceId = await new BridgePairing(directory).RemoveAsync(alias, cancellationToken);
    if (deviceId is null)
    {
        Console.WriteLine($"UNKNOWN {alias}");
        return 2;
    }

    Console.WriteLine($"REMOVED {deviceId}");
    return 0;
}
