using System.Diagnostics;
using Rmb.Host.Files;
using Rmb.Images;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>S22: pictures in chat come only from the shared folders. Contract M3o-C3 §2.1.</summary>
public sealed class ChatPictureReadingTests : IDisposable
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-chat-pictures-").FullName;

    public ChatPictureReadingTests()
    {
        Directory.CreateDirectory(Shared);
        Directory.CreateDirectory(Outside);
        File.WriteAllBytes(Path.Combine(Shared, "Screen.png"), TestImages.Png);
        File.WriteAllBytes(Path.Combine(Outside, "secret.png"), TestImages.Png);
    }

    private string Shared => Path.Combine(_workspace, "shared");

    private string Outside => Path.Combine(_workspace, "outside");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T_FMT_20_a_picture_in_a_shared_folder_is_read_with_its_real_name()
    {
        var picture = await Reader().ReadAsync(Path.Combine(Shared, "screen.PNG"), Ct);

        Assert.Equal("Screen.png", picture.Name);
        Assert.Equal(ImageKind.Png, picture.Kind);
        Assert.Equal(TestImages.Png, picture.Bytes);
        Assert.Equal("Screen.png", (await Reader().ReadAsync(Shared.Replace('\\', '/') + "/Screen.png", Ct)).Name);
    }

    [Fact]
    public async Task T_FMT_21_nothing_outside_is_read_whatever_the_path_says()
    {
        RunCmd($"mklink /J \"{Path.Combine(Shared, "link")}\" \"{Outside}\"");
        foreach (var path in new[] { Path.Combine(Outside, "secret.png"), Shared + @"\..\outside\secret.png", Path.Combine(Shared, "link", "secret.png") })
        {
            await AssertRefusedAsync("This picture isn't in a shared folder", path);
        }
    }

    [Fact]
    public async Task T_FMT_22_network_addresses_are_refused_without_being_contacted()
    {
        var watch = Stopwatch.StartNew();
        foreach (var path in new[] { @"\\192.0.2.1\share\a.png", "//192.0.2.1/share/a.png", @"\\?\UNC\192.0.2.1\share\a.png", @"\\.\pipe\x", "https://192.0.2.1/a.png", "a.png", "" })
        {
            await Assert.ThrowsAsync<SharedImageException>(() => Reader().ReadAsync(path, Ct));
        }

        // 192.0.2.1 never answers: contacting it would take many seconds.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task T_FMT_23_missing_other_and_too_large_files_say_why()
    {
        await File.WriteAllTextAsync(Path.Combine(Shared, "text.png"), "just text", Ct);
        await File.WriteAllBytesAsync(Path.Combine(Shared, "big.png"), TestImages.PngOfSize(ImageFile.MaxBytes + 1), Ct);

        await AssertRefusedAsync("Picture not found", Path.Combine(Shared, "gone.png"));
        await AssertRefusedAsync("Picture not found", Shared);
        await AssertRefusedAsync("This file isn't a picture RemoteHelp can show", Path.Combine(Shared, "text.png"));
        await AssertRefusedAsync("This picture is larger than 25 MB", Path.Combine(Shared, "big.png"));
        await using (new FileStream(Path.Combine(Shared, "Screen.png"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await AssertRefusedAsync("Windows could not open this picture", Path.Combine(Shared, "Screen.png"));
        }

        // Nothing shared, or a shared folder that is gone: refused, not an error.
        var none = await Assert.ThrowsAsync<SharedImageException>(() => new SharedImageReader(new SharedFolders([])).ReadAsync(Path.Combine(Shared, "Screen.png"), Ct));
        Assert.Equal("This picture isn't in a shared folder", none.Message);
        await Assert.ThrowsAsync<SharedImageException>(() =>
            new SharedImageReader(new SharedFolders([Path.Combine(_workspace, "deleted")])).ReadAsync(Path.Combine(Shared, "Screen.png"), Ct));
    }

    public void Dispose()
    {
        var link = Path.Combine(Shared, "link");
        if (Directory.Exists(link))
        {
            Directory.Delete(link);
        }

        Directory.Delete(_workspace, recursive: true);
    }

    private SharedImageReader Reader() => new(new SharedFolders([Shared]));

    private async Task AssertRefusedAsync(string expected, string path) =>
        Assert.Equal(expected, (await Assert.ThrowsAsync<SharedImageException>(() => Reader().ReadAsync(path, Ct))).Message);

    private static void RunCmd(string command)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {command}") { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}
