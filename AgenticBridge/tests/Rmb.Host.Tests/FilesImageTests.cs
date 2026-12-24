using System.Diagnostics;
using ModelContextProtocol.Protocol;
using Rmb.Host.Files;
using Rmb.Images;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>R24, S21: the Files server's image tools. Contract M3n-C1 §5.1–§5.5.</summary>
public sealed class FilesImageTests : IAsyncLifetime
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-files-images-").FullName;
    private readonly List<InMemoryMcp> _servers = [];

    private string Shared => Path.Combine(_workspace, "shared");

    private string Outside => Path.Combine(_workspace, "outside");

    private string Picture => Path.Combine(Shared, "screen.png");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Shared);
        Directory.CreateDirectory(Outside);
        await File.WriteAllBytesAsync(Picture, TestImages.Png, Ct);
        await File.WriteAllBytesAsync(Path.Combine(Outside, "secret.png"), TestImages.Png, Ct);
        await File.WriteAllTextAsync(Path.Combine(Shared, "renamed.png"), "just text", Ct);
    }

    [Theory]
    [InlineData(false, false, "view_image")]
    [InlineData(false, true, "view_image")]
    [InlineData(true, false, "get_image,view_image")]
    [InlineData(true, true, "get_image,send_image,view_image")]
    public async Task T_IMG_10_which_image_tools_are_offered(bool copies, bool allowWrite, string expected)
    {
        var server = await StartAsync(copies, allowWrite);
        var tools = (await server.Client.ListToolsAsync(cancellationToken: Ct)).ToDictionary(tool => tool.Name, tool => tool.ProtocolTool);

        Assert.Equal(expected, string.Join(",", tools.Keys.Where(name => name.EndsWith("_image", StringComparison.Ordinal)).Order(StringComparer.Ordinal)));
        Assert.True(tools["view_image"].Annotations?.ReadOnlyHint);
        Assert.Equal(ImageToolTexts.ViewImage, tools["view_image"].Description);
        if (copies)
        {
            Assert.True(tools["get_image"].Annotations?.ReadOnlyHint);
            Assert.Equal(ImageToolTexts.GetImage, tools["get_image"].Description);
        }

        if (tools.TryGetValue("send_image", out var send))
        {
            Assert.NotEqual(true, send.Annotations?.ReadOnlyHint);
            Assert.Equal(ImageToolTexts.SendImage, send.Description);
        }
    }

    [Fact]
    public async Task T_IMG_11_view_shows_a_small_image_as_it_is()
    {
        var server = await StartAsync();

        var result = await CallAsync(server, "view_image", ("path", Picture));

        AssertSucceeded(result);
        var image = Assert.Single(result.Content.OfType<ImageContentBlock>());
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal(TestImages.Png, image.DecodedData.ToArray());
        Assert.Equal($"screen.png · PNG · {TestImages.Png.Length} bytes", ToolResults.Text(result));
    }

    [Fact]
    public async Task T_IMG_12_view_uses_the_preparer_and_says_when_the_image_was_shrunk()
    {
        var preparer = new Preparer((_, _) => new PreparedImage(TestImages.Jpeg, ImageKind.Jpeg, Changed: true));
        var server = await StartAsync(preparer: preparer);
        var original = TestImages.PngOfSize(2 * 1024 * 1024);
        await File.WriteAllBytesAsync(Picture, original, Ct);

        var result = await CallAsync(server, "view_image", ("path", Picture));

        AssertSucceeded(result);
        var image = Assert.Single(result.Content.OfType<ImageContentBlock>());
        Assert.Equal("image/jpeg", image.MimeType);
        Assert.Equal(TestImages.Jpeg, image.DecodedData.ToArray());
        Assert.Equal("screen.png · PNG · 2 MB · shown smaller", ToolResults.Text(result));
        Assert.Equal(original, Assert.Single(preparer.Seen));
        Assert.Equal(original, await File.ReadAllBytesAsync(Picture, Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T_IMG_13_without_shrinking_only_images_up_to_700_KB_are_shown(bool preparerFails)
    {
        var server = await StartAsync(preparer: preparerFails ? new Preparer((_, _) => null) : null);

        await File.WriteAllBytesAsync(Picture, TestImages.PngOfSize(700 * 1024), Ct);
        AssertSucceeded(await CallAsync(server, "view_image", ("path", Picture)));

        await File.WriteAllBytesAsync(Picture, TestImages.PngOfSize(700 * 1024 + 1), Ct);
        await AssertRefusedAsync(server, "This image is too large to show. Copy it with get_image instead.", "view_image", ("path", Picture));

        await File.WriteAllBytesAsync(Path.Combine(Shared, "old.bmp"), TestImages.Bmp, Ct);
        await AssertRefusedAsync(server, "This image is too large to show. Copy it with get_image instead.", "view_image", ("path", Path.Combine(Shared, "old.bmp")));

        var withoutCopies = await StartAsync(copies: false);
        await AssertRefusedAsync(withoutCopies, "This image is too large to show.", "view_image", ("path", Picture));
    }

    [Fact]
    public async Task T_IMG_14_get_returns_the_exact_file_up_to_25_MB()
    {
        var server = await StartAsync();
        var largest = TestImages.PngOfSize(ImageFile.MaxBytes);
        await File.WriteAllBytesAsync(Picture, largest, Ct);

        var result = await CallAsync(server, "get_image", ("path", Picture));

        AssertSucceeded(result);
        var image = Assert.Single(result.Content.OfType<ImageContentBlock>());
        Assert.Equal("image/png", image.MimeType);
        Assert.True(largest.AsSpan().SequenceEqual(image.DecodedData.Span), "the copy differs from the file");

        await File.WriteAllBytesAsync(Picture, TestImages.PngOfSize(ImageFile.MaxBytes + 1), Ct);
        await AssertRefusedAsync(server, "Images over 25 MB cannot be read.", "get_image", ("path", Picture));
        await AssertRefusedAsync(server, "Images over 25 MB cannot be read.", "view_image", ("path", Picture));
    }

    [Theory]
    [InlineData("view_image")]
    [InlineData("get_image")]
    public async Task T_IMG_15_reading_refuses_other_files_and_paths_outside_the_share(string tool)
    {
        var server = await StartAsync();
        var junction = Path.Combine(Shared, "escape");
        RunCmd($"mklink /J \"{junction}\" \"{Outside}\"");

        await AssertRefusedAsync(server, "The file is not a PNG, JPEG, GIF, WebP or BMP image.", tool, ("path", Path.Combine(Shared, "renamed.png")));
        await AssertRefusedAsync(server, "outside the shared folders", tool, ("path", Path.Combine(Outside, "secret.png")));
        await AssertRefusedAsync(server, "outside the shared folders", tool, ("path", Shared + @"\..\outside\secret.png"));
        await AssertRefusedAsync(server, "outside the shared folders", tool, ("path", Path.Combine(junction, "secret.png")));
        await AssertRefusedAsync(server, "does not exist", tool, ("path", Path.Combine(Shared, "missing.png")));
        await AssertRefusedAsync(server, "must name a file", tool, ("path", Shared));
    }

    [Fact]
    public async Task T_IMG_16_send_writes_the_exact_image()
    {
        var server = await StartAsync();
        var target = Path.Combine(Shared, "sent.png");
        var bytes = TestImages.PngOfSize(300_000);

        var result = await SendAsync(server, target, bytes);

        AssertSucceeded(result);
        Assert.Equal($"Saved {target} (PNG, 293 KB)", ToolResults.Text(result));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(target, Ct));
    }

    [Fact]
    public async Task T_IMG_17_send_replaces_a_file_only_when_asked()
    {
        var server = await StartAsync();
        await File.WriteAllBytesAsync(Picture, TestImages.PngOfSize(5000), Ct);

        var refused = await SendAsync(server, Picture, TestImages.Png);
        Assert.True(refused.IsError);
        Assert.Equal("The file already exists. Set replace to true to replace it.", ToolResults.Text(refused));
        Assert.Equal(5000, new FileInfo(Picture).Length);

        AssertSucceeded(await SendAsync(server, Picture, TestImages.Png, replace: true));
        Assert.Equal(TestImages.Png, await File.ReadAllBytesAsync(Picture, Ct));
    }

    [Fact]
    public async Task T_IMG_18_send_takes_only_images_with_the_right_name_and_size()
    {
        var server = await StartAsync();
        var target = Path.Combine(Shared, "new.png");

        await AssertSendRefusedAsync(server, target, "text"u8.ToArray(), "not a PNG, JPEG, GIF, WebP or BMP image");
        await AssertSendRefusedAsync(server, Path.Combine(Shared, "run.exe"), TestImages.Png, "The file name must end in .png.");
        await AssertSendRefusedAsync(server, target, TestImages.Jpeg, "The file name must end in .jpg.");
        await AssertSendRefusedAsync(server, target, TestImages.PngOfSize(ImageFile.MaxBytes + 1), "25 MB");
        await AssertRefusedAsync(server, "base64", "send_image", ("path", target), ("data", "not base64!"));

        Assert.Equal(["renamed.png", "screen.png"], Directory.GetFiles(Shared).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task T_IMG_19_send_stays_inside_the_share()
    {
        var server = await StartAsync();
        var junction = Path.Combine(Shared, "escape");
        RunCmd($"mklink /J \"{junction}\" \"{Outside}\"");

        await AssertSendRefusedAsync(server, Path.Combine(Outside, "x.png"), TestImages.Png, "outside the shared folders");
        await AssertSendRefusedAsync(server, Shared + @"\..\outside\x.png", TestImages.Png, "outside the shared folders");
        await AssertSendRefusedAsync(server, Path.Combine(junction, "x.png"), TestImages.Png, "outside the shared folders");
        await AssertSendRefusedAsync(server, Path.Combine(Shared, "no-such-folder", "x.png"), TestImages.Png, "parent folder does not exist");

        Assert.Equal(["secret.png"], Directory.GetFiles(Outside).Select(Path.GetFileName));
        Assert.Equal(TestImages.Png, await File.ReadAllBytesAsync(Path.Combine(Outside, "secret.png"), Ct));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var server in _servers)
        {
            await server.DisposeAsync();
        }

        var junction = Path.Combine(Shared, "escape");
        if (Directory.Exists(junction))
        {
            Directory.Delete(junction);
        }

        Directory.Delete(_workspace, recursive: true);
    }

    private async Task<InMemoryMcp> StartAsync(bool copies = true, bool allowWrite = true, IImagePreparer? preparer = null)
    {
        var server = await InMemoryMcp.StartAsync(
            FilesServer.CreateServerOptions(new SharedFolders([Shared]), allowWrite, new ImageTools(preparer, copies)), Ct);
        _servers.Add(server);
        return server;
    }

    private static Task<CallToolResult> CallAsync(InMemoryMcp server, string tool, params (string Name, object Value)[] arguments) =>
        server.Client.CallToolAsync(tool, arguments.ToDictionary(pair => pair.Name, pair => (object?)pair.Value), cancellationToken: Ct).AsTask();

    private static Task<CallToolResult> SendAsync(InMemoryMcp server, string path, byte[] bytes, bool replace = false) =>
        replace
            ? CallAsync(server, "send_image", ("path", path), ("data", Convert.ToBase64String(bytes)), ("replace", true))
            : CallAsync(server, "send_image", ("path", path), ("data", Convert.ToBase64String(bytes)));

    private static void AssertSucceeded(CallToolResult result) => Assert.True(result.IsError != true, ToolResults.Text(result));

    private static async Task AssertRefusedAsync(InMemoryMcp server, string expected, string tool, params (string Name, object Value)[] arguments)
    {
        var result = await CallAsync(server, tool, arguments);
        Assert.True(result.IsError, $"{tool} must refuse");
        Assert.Contains(expected, ToolResults.Text(result));
        Assert.Empty(result.Content.OfType<ImageContentBlock>());
    }

    private static async Task AssertSendRefusedAsync(InMemoryMcp server, string path, byte[] bytes, string expected)
    {
        var result = await SendAsync(server, path, bytes, replace: true);
        Assert.True(result.IsError, $"sending to {path} must be refused");
        Assert.Contains(expected, ToolResults.Text(result));
    }

    private static void RunCmd(string command)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {command}") { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private sealed class Preparer(Func<ReadOnlyMemory<byte>, ImageKind, PreparedImage?> prepare) : IImagePreparer
    {
        public List<byte[]> Seen { get; } = [];

        public PreparedImage? Prepare(ReadOnlyMemory<byte> image, ImageKind kind, CancellationToken cancellationToken)
        {
            Seen.Add(image.ToArray());
            return prepare(image, kind);
        }
    }
}
