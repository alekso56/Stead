using System.Diagnostics;
using System.Text.Json.Nodes;
using Rmb.Bridge.App;
using Rmb.Bridge.Images;
using Rmb.Bridge.Presentation;
using Rmb.Images;
using Rmb.TestSupport;

namespace Rmb.Bridge.Tests;

/// <summary>S21, I2: the one transfer folder on the AI PC. Contract M3n-C1 §6.1, §6.5, §6.6.</summary>
public sealed class ImageTransferTests : IDisposable
{
    private const string Remote = @"C:\Shared\Unity\screen.png";

    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-image-transfer-").FullName;
    private readonly ImageTransfer _transfer;

    public ImageTransferTests() => _transfer = new ImageTransfer(Path.Combine(_workspace, "images"));

    private string Images => Path.Combine(_workspace, "images");

    private string Outside => Path.Combine(_workspace, "outside");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T_IMG_30_a_copy_goes_in_the_pcs_own_subfolder_byte_for_byte()
    {
        Assert.False(Directory.Exists(Images));
        var bytes = TestImages.PngOfSize(300_000);

        var path = await _transfer.SaveAsync("annapc", Remote, bytes, name: null, replace: false, Ct);

        Assert.Equal(Path.Combine(Images, "annapc", "screen.png"), path);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, Ct));
        Assert.Equal([path], Directory.GetFiles(Images, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task T_IMG_31_an_existing_file_is_replaced_only_when_asked()
    {
        var first = TestImages.PngOfSize(1000);
        var path = await _transfer.SaveAsync("annapc", Remote, first, null, false, Ct);

        var refused = await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.SaveAsync("annapc", Remote, TestImages.Png, null, false, Ct));
        Assert.Equal($"{path} already exists. Set replace to true to replace it, or give another name.", refused.Message);
        Assert.Equal(first, await File.ReadAllBytesAsync(path, Ct));

        Assert.Equal(path, await _transfer.SaveAsync("annapc", Remote, TestImages.Png, null, true, Ct));
        Assert.Equal(TestImages.Png, await File.ReadAllBytesAsync(path, Ct));
        Assert.Equal([path], Directory.GetFiles(Images, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("shot.png", "shot.png")]
    [InlineData("shot", "shot.png")]
    [InlineData("shot.exe", "shot.exe.png")]
    [InlineData("shot.jpg", "shot.jpg.png")]
    [InlineData("æøå 1.PNG", "æøå 1.PNG")]
    public async Task T_IMG_32_the_name_gets_the_extension_of_its_content(string name, string expected) =>
        Assert.Equal(expected, Path.GetFileName(await _transfer.SaveAsync("annapc", Remote, TestImages.Png, name, false, Ct)));

    [Theory]
    [InlineData(@"..\escape.png")]
    [InlineData("../escape.png")]
    [InlineData(@"C:\Windows\escape.png")]
    [InlineData(@"sub\a.png")]
    [InlineData("a.png:stream")]
    [InlineData("CON.png")]
    [InlineData("com1")]
    [InlineData("..")]
    [InlineData(" ")]
    [InlineData("a?.png")]
    [InlineData("trailing.")]
    public async Task T_IMG_33_only_a_plain_file_name_is_taken(string name)
    {
        var refused = await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.SaveAsync("annapc", Remote, TestImages.Png, name, true, Ct));

        Assert.Equal("Use a plain file name such as screen.png.", refused.Message);
        Assert.Empty(Directory.Exists(Images) ? Directory.GetFiles(Images, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task T_IMG_34_what_the_pc_sends_is_checked_before_it_is_saved()
    {
        await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.SaveAsync("annapc", Remote, "MZ program"u8.ToArray(), null, false, Ct));
        await Assert.ThrowsAsync<ImageTransferException>(() =>
            _transfer.SaveAsync("annapc", Remote, TestImages.PngOfSize(ImageFile.MaxBytes + 1), null, false, Ct));
        await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.SaveAsync(@"..\x", Remote, TestImages.Png, null, false, Ct));

        Assert.Empty(Directory.Exists(Images) ? Directory.GetFiles(Images, "*", SearchOption.AllDirectories) : []);
        Assert.False(Directory.Exists(Path.Combine(_workspace, "x")));
    }

    [Fact]
    public async Task T_IMG_35_links_that_lead_outside_are_refused_on_saving()
    {
        Directory.CreateDirectory(Images);
        Directory.CreateDirectory(Outside);
        RunCmd($"mklink /J \"{Path.Combine(Images, "annapc")}\" \"{Outside}\"");

        await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.SaveAsync("annapc", Remote, TestImages.Png, null, true, Ct));

        Assert.Empty(Directory.GetFiles(Outside));
    }

    [Fact]
    public async Task T_IMG_36_images_inside_the_folder_can_be_read_by_name_or_full_path()
    {
        Directory.CreateDirectory(Path.Combine(Images, "sub"));
        var file = Path.Combine(Images, "sub", "a.png");
        await File.WriteAllBytesAsync(file, TestImages.Png, Ct);

        foreach (var name in new[] { file, @"sub\a.png", "sub/a.png", file.ToUpperInvariant() })
        {
            var image = await _transfer.ReadAsync(name, Ct);
            Assert.Equal(ImageKind.Png, image.Kind);
            Assert.Equal(TestImages.Png, image.Bytes);
            Assert.Equal("a.png", image.Name, ignoreCase: true);
        }

        await File.WriteAllBytesAsync(file, TestImages.PngOfSize(ImageFile.MaxBytes), Ct);
        Assert.Equal(ImageFile.MaxBytes, (await _transfer.ReadAsync(file, Ct)).Bytes.Length);
    }

    [Fact]
    public async Task T_IMG_37_nothing_outside_the_folder_can_be_read()
    {
        Directory.CreateDirectory(Images);
        Directory.CreateDirectory(Outside);
        Directory.CreateDirectory(Images + "2");
        var secret = Path.Combine(Outside, "secret.png");
        await File.WriteAllBytesAsync(secret, TestImages.Png, Ct);
        await File.WriteAllBytesAsync(Path.Combine(Images + "2", "b.png"), TestImages.Png, Ct);
        RunCmd($"mklink /J \"{Path.Combine(Images, "link")}\" \"{Outside}\"");

        foreach (var name in new[] { secret, @"..\outside\secret.png", @"link\secret.png", Path.Combine(Images + "2", "b.png"), @"\\localhost\c$\x.png", @"\\?\" + secret })
        {
            var refused = await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.ReadAsync(name, Ct));
            Assert.Equal($"Put the image in {Images} first.", refused.Message);
        }
    }

    [Fact]
    public async Task T_IMG_38_missing_large_and_other_files_are_refused_with_a_reason()
    {
        Directory.CreateDirectory(Images);
        await File.WriteAllTextAsync(Path.Combine(Images, "keys.png"), "just text", Ct);
        await File.WriteAllBytesAsync(Path.Combine(Images, "big.png"), TestImages.PngOfSize(ImageFile.MaxBytes + 1), Ct);

        Assert.Contains("not a PNG, JPEG, GIF, WebP or BMP image", (await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.ReadAsync("keys.png", Ct))).Message);
        Assert.Contains("25 MB", (await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.ReadAsync("big.png", Ct))).Message);
        Assert.Contains("does not exist", (await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.ReadAsync("none.png", Ct))).Message);
        await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.ReadAsync("", Ct));
        await Assert.ThrowsAsync<ImageTransferException>(() => _transfer.ReadAsync(".", Ct));
    }

    [Fact]
    public async Task T_IMG_39_the_folder_setting_is_saved_checked_and_used_by_the_next_copy()
    {
        var data = Path.Combine(_workspace, "bridge-data");
        Directory.CreateDirectory(data);
        var settings = Path.Combine(data, "settings.json");
        await File.WriteAllTextAsync(settings, """{"relayUrl":"wss://relay.example.org/v1/ws","deviceName":"Anna","chatWithOwners":false}""", Ct);
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        Assert.Equal(pictures.Length == 0 ? Path.Combine(data, "images") : Path.Combine(pictures, "Remote help"), BridgeImageSettings.Read(data));

        BridgeImageSettings.Write(data, Images);

        Assert.Equal(Images, BridgeImageSettings.Read(data));
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(settings, Ct))!;
        Assert.Equal("Anna", (string?)saved["deviceName"]);
        Assert.False((bool)saved["chatWithOwners"]!);
        Assert.Equal(Images, (string?)saved["imageFolder"]);

        Assert.Null(BridgeImageSettings.Check(Images));
        Assert.False(Directory.Exists(Images), "checking must not create the folder");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var refused in new[] { "", "images", @"E:\", "E:", profile, profile + @"\", windows, Path.Combine(windows, "Temp"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"\\server\share", @"\\?\C:\x" })
        {
            Assert.False(string.IsNullOrWhiteSpace(BridgeImageSettings.Check(refused)), $"'{refused}' must be refused");
        }

        var changes = new List<string>();
        var card = new ImageFolderViewModel(Images, folder =>
        {
            changes.Add(folder);
            return folder == "bad" ? "Choose another folder." : null;
        });
        var raised = new List<string?>();
        card.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        card.Change("bad");
        Assert.Equal((Images, "Choose another folder."), (card.Folder, card.Message));
        card.Change(Outside);
        Assert.Equal((Outside, string.Empty), (card.Folder, card.Message));
        Assert.Equal(["bad", Outside], changes);
        Assert.Contains(nameof(ImageFolderViewModel.Folder), raised);
        Assert.Contains(nameof(ImageFolderViewModel.Message), raised);

        _transfer.Folder = Outside;
        Assert.StartsWith(Outside, await _transfer.SaveAsync("annapc", Remote, TestImages.Png, null, false, Ct), StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        foreach (var link in new[] { Path.Combine(Images, "annapc"), Path.Combine(Images, "link") })
        {
            if (Directory.Exists(link) && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint))
            {
                Directory.Delete(link);
            }
        }

        Directory.Delete(_workspace, recursive: true);
    }

    private static void RunCmd(string command)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {command}") { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}
