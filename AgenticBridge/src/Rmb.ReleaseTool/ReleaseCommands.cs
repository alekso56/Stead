using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rmb.Install;

namespace Rmb.ReleaseTool;

/// <summary>rmb-release keygen, sign and verify (M3c-C1 §1.3).</summary>
public static class ReleaseCommands
{
    private static readonly JsonSerializerOptions FeedOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
    };

    public static int Run(string[] args, TextReader input, TextWriter output, TextWriter error)
    {
        var command = args.FirstOrDefault();
        try
        {
            switch (command)
            {
                case "keygen":
                    GenerateKey(ReadOptions(args, ["--out"], ["--password-file"]), input, output, error);
                    break;
                case "sign":
                    Sign(ReadOptions(args, ["--key", "--product", "--releases", "--notes"], ["--password-file"]), input, output, error);
                    break;
                case "verify":
                    Verify(ReadOptions(args, ["--public-key", "--product", "--releases"], []), output);
                    break;
                default:
                    throw new ArgumentException("Use keygen, sign or verify.");
            }
            return 0;
        }
        catch (ReleaseVerificationException exception) when (command == "verify")
        {
            output.WriteLine($"REFUSED {exception.Reason}");
            return 1;
        }
        catch (Exception exception)
        {
            if (command == "verify")
            {
                output.WriteLine("REFUSED format");
            }
            else
            {
                error.WriteLine(exception.Message.ReplaceLineEndings(" "));
            }
            return 1;
        }
    }

    private static void GenerateKey(Dictionary<string, string> options, TextReader input, TextWriter output, TextWriter error)
    {
        var password = ReadPassword(options, input, error);
        if (!options.ContainsKey("--password-file") && password != ReadPassword(input, error, "Confirm password: "))
        {
            throw new ArgumentException("The passwords do not match.");
        }

        var publicKey = SigningKeyFile.Create(options["--out"], password);
        output.WriteLine($"PUBLIC KEY {publicKey}");
        output.WriteLine($"KEY ID {SigningKeyFile.KeyId(publicKey)}");
    }

    private static void Sign(Dictionary<string, string> options, TextReader input, TextWriter output, TextWriter error)
    {
        var product = ReadProduct(options);
        var releases = options["--releases"];
        var asset = NewestFullAsset(Path.Combine(releases, "releases.win.json"));
        if (!ReleaseFiles.IsPackageFileName(asset.FileName))
        {
            throw new InvalidDataException("The full asset must list a package file name.");
        }

        using var key = SigningKeyFile.Load(options["--key"], ReadPassword(options, input, error));
        using var package = File.OpenRead(Path.Combine(releases, asset.FileName));
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(package));
        var notes = File.ReadAllText(options["--notes"]);
        var manifest = new ReleaseManifest(product, asset.Version, asset.FileName, sha256, package.Length, notes, DateTimeOffset.UtcNow);
        var signed = ReleaseSigning.Sign(manifest, key);
        ReleaseFiles.WriteAtomically(Path.Combine(releases, ReleaseFiles.ManifestName), signed);
        output.WriteLine($"SIGNED {product} {manifest.Version} {manifest.File} {manifest.Sha256}");
    }

    private static void Verify(Dictionary<string, string> options, TextWriter output)
    {
        var product = ReadProduct(options);
        var releases = options["--releases"];
        var signed = File.ReadAllBytes(Path.Combine(releases, ReleaseFiles.ManifestName));
        var manifest = ReleaseSigning.Verify(signed, options["--public-key"], product);
        using var package = ReleaseFiles.OpenVerifiedPackage(Path.Combine(releases, manifest.File), manifest);
        output.WriteLine($"VERIFIED {manifest.Version}");
    }

    private static string ReadProduct(Dictionary<string, string> options)
    {
        var product = options["--product"];
        return product is "host" or "bridge"
            ? product
            : throw new ReleaseVerificationException("product", "The product must be host or bridge.");
    }

    private static FeedAsset NewestFullAsset(string path)
    {
        var feed = JsonSerializer.Deserialize<Feed>(File.ReadAllBytes(path), FeedOptions);
        if (feed?.Assets is null)
        {
            throw new InvalidDataException("The release feed must contain an assets list.");
        }
        FeedAsset? newest = null;
        ReleaseVersion? newestVersion = null;
        foreach (var asset in feed.Assets)
        {
            if (!string.Equals(asset?.Type, "Full", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (asset is null || !ReleaseVersion.TryParse(asset.Version, out var version))
            {
                throw new InvalidDataException("The release feed contains an invalid full asset version.");
            }
            if (version.CompareTo(newestVersion) > 0)
            {
                newest = asset;
                newestVersion = version;
            }
        }
        return newest ?? throw new InvalidDataException("The release feed has no full package.");
    }

    private static Dictionary<string, string> ReadOptions(string[] args, string[] required, string[] optional)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 1; index < args.Length; index += 2)
        {
            var name = args[index];
            if (!(required.Contains(name) || optional.Contains(name)))
            {
                throw new ArgumentException($"Unknown option {name}.");
            }
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Missing value for {name}.");
            }
            if (!options.TryAdd(name, args[index + 1]))
            {
                throw new ArgumentException($"Option {name} may be given only once.");
            }
        }

        foreach (var name in required)
        {
            if (!options.ContainsKey(name))
            {
                throw new ArgumentException($"Missing required option {name}.");
            }
        }
        return options;
    }

    private static string ReadPassword(Dictionary<string, string> options, TextReader input, TextWriter error)
    {
        if (options.TryGetValue("--password-file", out var path))
        {
            using var reader = File.OpenText(path);
            return reader.ReadLine() ?? throw new InvalidDataException("The password file has no first line.");
        }
        return ReadPassword(input, error, "Password: ");
    }

    private static string ReadPassword(TextReader input, TextWriter error, string prompt)
    {
        if (!ReferenceEquals(input, Console.In) || Console.IsInputRedirected)
        {
            return input.ReadLine() ?? throw new InvalidDataException("No password was provided.");
        }

        error.Write(prompt);
        error.Flush();
        try
        {
            var password = new StringBuilder();
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                switch (key.Key)
                {
                    case ConsoleKey.Enter:
                        return password.ToString();
                    case ConsoleKey.Backspace when password.Length > 0:
                        password.Length--;
                        break;
                    default:
                        if (!char.IsControl(key.KeyChar))
                        {
                            password.Append(key.KeyChar);
                        }
                        break;
                }
            }
        }
        finally
        {
            error.WriteLine();
        }
    }

    private sealed record Feed(FeedAsset?[]? Assets);

    private sealed record FeedAsset(string Type, string Version, string FileName);
}
