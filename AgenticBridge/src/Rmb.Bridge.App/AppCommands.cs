using Rmb.Bridge.Connect;
using Rmb.RelayClient;

namespace Rmb.Bridge.App;

internal static class AppCommands
{
    private static readonly (string Name, AiApp App)[] Apps =
    [
        ("claude-desktop", AiApp.ClaudeDesktop),
        ("claude-code", AiApp.ClaudeCode),
        ("chatgpt", AiApp.ChatGpt),
    ];

    public static int Run(ReadOnlySpan<string> args)
    {
        var command = args[0];
        (string Name, AiApp App)? app = command == "apps" ? null : ParseApp(args[1..]);
        var connector = CreateConnector(args[(app is null ? 1 : 2)..]);

        if (app is not { } selected)
        {
            foreach (var (name, candidate) in Apps)
            {
                var state = connector.GetState(candidate) switch
                {
                    AppState.Connected => "connected",
                    AppState.NotConnected => "not-connected",
                    AppState.NotFound => "not-found",
                    _ => throw new InvalidOperationException("Unexpected app connection state."),
                };
                Console.WriteLine($"APP {name} {state}");
            }

            return 0;
        }

        var connect = command == "connect";
        var result = connect ? connector.Connect(selected.App) : connector.Disconnect(selected.App);
        return ReportChange(connector, selected, connect, result);
    }

    private static (string Name, AiApp App) ParseApp(ReadOnlySpan<string> args)
    {
        foreach (var app in Apps)
        {
            if (!args.IsEmpty && args[0] == app.Name)
            {
                return app;
            }
        }

        throw new ArgumentException("Specify one of claude-desktop, claude-code or chatgpt.");
    }

    private static AppConnector CreateConnector(ReadOnlySpan<string> args)
    {
        string? dataDirectory = null;
        string? profile = null;
        string? claudeCli = null;

        for (var index = 0; index < args.Length; index += 2)
        {
            var option = args[index];
            if (index + 1 == args.Length || string.IsNullOrWhiteSpace(args[index + 1]) ||
                args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Missing value for {option}.");
            }

            var value = args[index + 1];
            switch (option)
            {
                case "--data-dir" when dataDirectory is null:
                    dataDirectory = value;
                    break;
                case "--profile" when profile is null:
                    profile = value;
                    break;
                case "--claude-cli" when claudeCli is null:
                    claudeCli = value;
                    break;
                default:
                    throw new ArgumentException($"Unknown or repeated option {option}.");
            }
        }

        var folders = profile is null ? UserFolders.Current() : UserFolders.UnderProfile(Path.GetFullPath(profile));
        return CreateConnector(folders, Path.GetFullPath(dataDirectory ?? Path.Combine(folders.LocalAppData, "RMB")),
            claudeCli);
    }

    internal static AppConnector CreateConnector(UserFolders folders, string dataDirectory, string? claudeCli)
    {
        var shimPath = Path.Combine(AppContext.BaseDirectory, "rmb-mcp.exe");
        var executable = claudeCli switch
        {
            null => FindClaudeCli(),
            "none" => null,
            _ => Path.GetFullPath(claudeCli),
        };
        return new AppConnector(folders, shimPath, dataDirectory, executable, TimeProvider.System);
    }

    private static string? FindClaudeCli()
    {
        string[] filenames = OperatingSystem.IsWindows()
            ? ["claude.com", "claude.exe", "claude.bat", "claude.cmd"]
            : ["claude"];

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var directory = entry.Trim('"');
            if (directory.Length == 0)
            {
                continue;
            }

            foreach (var filename in filenames)
            {
                var candidate = Path.Combine(directory, filename);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
        }

        return null;
    }

    private static int ReportChange(AppConnector connector, (string Name, AiApp App) app, bool connect, ConnectResult result)
    {
        bool connected;
        try
        {
            connected = connector.GetState(app.App) == AppState.Connected;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var message = result.Changed ? string.Empty : $"{result.Message} ";
            Console.WriteLine($"UNCHANGED {app.Name} {message}Could not check the app connection: {exception.Message}");
            return 2;
        }

        if (!result.Changed)
        {
            Console.WriteLine($"UNCHANGED {app.Name} {result.Message}");
        }
        else if (connect == connected)
        {
            var status = connect ? "CONNECTED" : "DISCONNECTED";
            var backup = result.BackupPath is { } path ? $" BACKUP {path}" : string.Empty;
            Console.WriteLine($"{status} {app.Name}{backup}");
        }
        else
        {
            var state = connected ? "still connected" : "still not connected";
            Console.WriteLine($"UNCHANGED {app.Name} The app is {state}.");
        }

        return connect == connected ? 0 : 2;
    }
}
