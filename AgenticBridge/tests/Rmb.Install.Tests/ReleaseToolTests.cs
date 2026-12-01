using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Rmb.Install;
using Rmb.ReleaseTool;

namespace Rmb.Install.Tests;

/// <summary>S10: rmb-release keygen, sign and verify. Contract M3c-C1 §1.3.</summary>
public sealed class ReleaseToolTests : IDisposable
{
    private const string Password = "correct horse battery staple";
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-release-tool-").FullName;

    private string KeyPath => Path.Combine(_workspace, "release-key.pem");

    private string PasswordFile => Path.Combine(_workspace, "password.txt");

    private string Releases => Path.Combine(_workspace, "releases");

    [Fact]
    public void T_S10_20_keygen_writes_an_encrypted_key_once_and_prints_the_public_key()
    {
        File.WriteAllText(PasswordFile, Password + Environment.NewLine);

        var (code, output, error) = Run("keygen", "--out", KeyPath, "--password-file", PasswordFile);

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, error);
        var publicKey = Line(output, "PUBLIC KEY ");
        Assert.Equal(SigningKeyFile.KeyId(publicKey), Line(output, "KEY ID "));
        using (var key = SigningKeyFile.Load(KeyPath, Password))
        {
            Assert.Equal(publicKey, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        }

        var before = File.ReadAllText(KeyPath);
        var (again, _, againError) = Run("keygen", "--out", KeyPath, "--password-file", PasswordFile);
        Assert.Equal(1, again);
        Assert.Single(againError.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(before, File.ReadAllText(KeyPath));

        File.WriteAllText(PasswordFile, "short");
        Assert.Equal(1, Run("keygen", "--out", Path.Combine(_workspace, "other.pem"), "--password-file", PasswordFile).Code);
        Assert.False(File.Exists(Path.Combine(_workspace, "other.pem")));
    }

    [Fact]
    public void T_S10_21_sign_lists_the_newest_full_package_with_its_hash()
    {
        var publicKey = NewKey();
        var newest = WriteFeed();
        File.WriteAllText(Path.Combine(_workspace, "notes.txt"), "Fixes the banner.");

        var (code, output, error) = Run("sign", "--key", KeyPath, "--password-file", PasswordFile, "--product", "host",
            "--releases", Releases, "--notes", Path.Combine(_workspace, "notes.txt"));

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, error);
        var sha = Convert.ToHexStringLower(SHA256.HashData(newest));
        Assert.Equal($"SIGNED host 1.0.10 RemoteHelp-1.0.10-full.nupkg {sha}", output.Trim());
        var manifest = ReleaseSigning.Verify(File.ReadAllBytes(Path.Combine(Releases, "release-manifest.json")), publicKey, "host");
        Assert.Equal("1.0.10", manifest.Version);
        Assert.Equal("RemoteHelp-1.0.10-full.nupkg", manifest.File);
        Assert.Equal(sha, manifest.Sha256);
        Assert.Equal(newest.Length, manifest.Size);
        Assert.Equal("Fixes the banner.", manifest.Notes);
    }

    [Fact]
    public void T_S10_22_verify_accepts_the_signed_release_and_refuses_a_changed_package()
    {
        var publicKey = NewKey();
        WriteFeed();
        File.WriteAllText(Path.Combine(_workspace, "notes.txt"), string.Empty);
        Assert.Equal(0, Run("sign", "--key", KeyPath, "--password-file", PasswordFile, "--product", "host",
            "--releases", Releases, "--notes", Path.Combine(_workspace, "notes.txt")).Code);

        var ok = Run("verify", "--public-key", publicKey, "--product", "host", "--releases", Releases);
        Assert.Equal((0, "VERIFIED 1.0.10"), (ok.Code, ok.Output.Trim()));

        var wrongProduct = Run("verify", "--public-key", publicKey, "--product", "bridge", "--releases", Releases);
        Assert.Equal((1, "REFUSED product"), (wrongProduct.Code, wrongProduct.Output.Trim()));

        File.AppendAllText(Path.Combine(Releases, "RemoteHelp-1.0.10-full.nupkg"), "x");
        var changed = Run("verify", "--public-key", publicKey, "--product", "host", "--releases", Releases);
        Assert.Equal((1, "REFUSED package"), (changed.Code, changed.Output.Trim()));
    }

    [Fact]
    public void T_S10_23_a_wrong_password_signs_nothing()
    {
        NewKey();
        WriteFeed();
        File.WriteAllText(Path.Combine(_workspace, "notes.txt"), string.Empty);
        var wrong = Path.Combine(_workspace, "wrong.txt");
        File.WriteAllText(wrong, "not the right password");

        var (code, _, error) = Run("sign", "--key", KeyPath, "--password-file", wrong, "--product", "host",
            "--releases", Releases, "--notes", Path.Combine(_workspace, "notes.txt"));

        Assert.Equal(1, code);
        Assert.NotEqual(string.Empty, error);
        Assert.False(File.Exists(Path.Combine(Releases, "release-manifest.json")));
    }

    public void Dispose() => Directory.Delete(_workspace, recursive: true);

    private string NewKey()
    {
        File.WriteAllText(PasswordFile, Password);
        return SigningKeyFile.Create(KeyPath, Password);
    }

    /// <summary>A Velopack-style feed with 1.0.9 and 1.0.10 (SemVer order differs from string order) plus a stray file.</summary>
    private byte[] WriteFeed()
    {
        Directory.CreateDirectory(Releases);
        var older = Encoding.UTF8.GetBytes("package 1.0.9");
        var newest = Encoding.UTF8.GetBytes("package 1.0.10, the newest");
        File.WriteAllBytes(Path.Combine(Releases, "RemoteHelp-1.0.9-full.nupkg"), older);
        File.WriteAllBytes(Path.Combine(Releases, "RemoteHelp-1.0.10-full.nupkg"), newest);
        File.WriteAllText(Path.Combine(Releases, "RemoteHelp-win-Setup.exe"), "setup");
        var feed = new JsonObject
        {
            ["Assets"] = new JsonArray(Asset("1.0.10", newest), Asset("1.0.9", older)),
        };
        File.WriteAllText(Path.Combine(Releases, "releases.win.json"), feed.ToJsonString());
        return newest;
    }

    private static JsonObject Asset(string version, byte[] bytes) => new()
    {
        ["PackageId"] = "RemoteHelp",
        ["Version"] = version,
        ["Type"] = "Full",
        ["FileName"] = $"RemoteHelp-{version}-full.nupkg",
        ["SHA1"] = Convert.ToHexString(SHA1.HashData(bytes)),
        ["SHA256"] = Convert.ToHexString(SHA256.HashData(bytes)),
        ["Size"] = bytes.Length,
        ["NotesMarkdown"] = string.Empty,
        ["NotesHTML"] = string.Empty,
    };

    private static (int Code, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = ReleaseCommands.Run(args, new StringReader(string.Empty), output, error);
        return (code, output.ToString(), error.ToString());
    }

    private static string Line(string output, string prefix) =>
        output.Split('\n', StringSplitOptions.TrimEntries).Single(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
}
