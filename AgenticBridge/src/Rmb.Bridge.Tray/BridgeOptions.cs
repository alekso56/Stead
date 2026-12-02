using System.IO;
using Rmb.RelayClient;

namespace Rmb.Bridge.Tray;

/// <summary>The Bridge app's command line (M3i-C1 §3).</summary>
public sealed record BridgeOptions(string DataDirectory, UserFolders Folders, string? ClaudeCli)
{
    public bool Background { get; init; }

    public static BridgeOptions Parse(string[] args)
    {
        string? directory = null;
        string? profile = null;
        string? claude = null;
        var background = false;
        for (var index = 0; index < args.Length; index++)
        {
            var option = args[index];
            if (option == "--background" && !background)
            {
                background = true;
                continue;
            }

            if (option is not ("--data-dir" or "--profile" or "--claude-cli"))
            {
                throw new ArgumentException($"Unknown or repeated option {option}.");
            }
            if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1])
                || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Missing value for {option}.");
            }

            var value = args[++index];
            switch (option)
            {
                case "--data-dir" when directory is null:
                    directory = value;
                    break;
                case "--profile" when profile is null:
                    profile = value;
                    break;
                case "--claude-cli" when claude is null:
                    claude = value;
                    break;
                default:
                    throw new ArgumentException($"Unknown or repeated option {option}.");
            }
        }

        var folders = profile is null ? UserFolders.Current() : UserFolders.UnderProfile(Path.GetFullPath(profile));
        if (profile is not null)
        {
            // A supplied profile uses file-based configuration unless its CLI is explicitly supplied.
            claude ??= "none";
        }
        return new BridgeOptions(Path.GetFullPath(directory ?? Path.Combine(folders.LocalAppData, "RMB")), folders, claude)
        {
            Background = background,
        };
    }

    public static string[] RestartArguments(string[] args) => args.Where(argument => argument != "--background").ToArray();
}
