using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Rmb.Bridge.Images;
using Rmb.Bridge.Naming;
using Rmb.Bridge.Routing;
using Rmb.Images;
using Rmb.TestSupport;

namespace Rmb.Bridge.Tests;

/// <summary>R24: the AI apps' image tools copy through the transfer folder. Contract M3n-C1 §6.2, §6.4.</summary>
public sealed class BridgeImageTests : IAsyncLifetime
{
    private const string Remote = @"C:\Shared\screen.png";

    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-bridge-images-").FullName;
    private readonly List<(string Path, string Data, bool Replace)> _sent = [];
    private readonly List<string> _asked = [];
    private CallToolResult _getResult = new() { Content = [ImageContentBlock.FromBytes(TestImages.Png, "image/png")] };
    private CallToolResult _sendResult = new() { Content = [new TextContentBlock { Text = @"Saved C:\Shared\sent.png (PNG, 70 bytes)" }] };
    private InMemoryMcp _files = null!;
    private InMemoryMcp _other = null!;
    private BridgeServer _bridge = null!;
    private InMemoryMcp _front = null!;

    private string Images => Path.Combine(_workspace, "images");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _files = await InMemoryMcp.StartAsync(InMemoryMcp.ServerWithTools(
            McpServerTool.Create((string path) => { _asked.Add(path); return _getResult; },
                new() { Name = "get_image", Description = ImageToolTexts.GetImage, ReadOnly = true }),
            McpServerTool.Create((string path, string data, bool replace = false) => { _sent.Add((path, data, replace)); return _sendResult; },
                new() { Name = "send_image", Description = ImageToolTexts.SendImage, ReadOnly = false }),
            McpServerTool.Create((string path) => new CallToolResult { Content = [ImageContentBlock.FromBytes(TestImages.Jpeg, "image/jpeg")] },
                new() { Name = "view_image", ReadOnly = true })), Ct);
        _other = await InMemoryMcp.StartAsync(InMemoryMcp.ServerWithTools(
            McpServerTool.Create((string id) => $"other {id}", new() { Name = "get_image" })), Ct);
        _bridge = new BridgeServer(new ToolNameRegistry(new JsonFileAliasStore(Path.Combine(_workspace, "aliases.json"))))
        {
            Images = new ImageTransfer(Images),
        };
        _bridge.AddRemoteServer("annapc", "files", _files.Client);
        _bridge.AddRemoteServer("annapc", "unity", _other.Client);
        _front = await InMemoryMcp.StartAsync(_bridge.CreateServerOptions(), Ct);
    }

    [Fact]
    public async Task T_IMG_60_the_copy_tools_are_listed_with_the_ai_pcs_inputs()
    {
        var tools = (await _front.Client.ListToolsAsync(cancellationToken: Ct)).ToDictionary(tool => tool.Name, tool => tool.ProtocolTool);

        AssertInputs(tools["annapc_files_get_image"], ["name", "path", "replace"], ["path"]);
        AssertInputs(tools["annapc_files_send_image"], ["file", "path", "replace"], ["file", "path"]);
        AssertInputs(tools["annapc_files_view_image"], ["path"], ["path"]);
        AssertInputs(tools["annapc_unity_get_image"], ["id"], ["id"]);
        Assert.Contains(ImageToolTexts.GetImage, tools["annapc_files_get_image"].Description);
        Assert.Contains(ImageToolTexts.SendImage, tools["annapc_files_send_image"].Description);
        Assert.Contains(Images, tools["annapc_files_send_image"].Description);
        // It writes on the AI user's PC, so an AI app must not treat it as read-only.
        Assert.NotEqual(true, tools["annapc_files_get_image"].Annotations?.ReadOnlyHint);
    }

    [Fact]
    public async Task T_IMG_61_get_saves_the_image_here_and_returns_only_its_path()
    {
        var bytes = TestImages.PngOfSize(2_000_000);
        _getResult = new() { Content = [ImageContentBlock.FromBytes(bytes, "image/png"), new TextContentBlock { Text = "[Message from the owner] hi" }] };

        var result = await CallAsync("annapc_files_get_image", ("path", Remote));

        var path = Path.Combine(Images, "annapc", "screen.png");
        Assert.NotEqual(true, result.IsError);
        Assert.Equal([Remote], _asked);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, Ct));
        Assert.Equal([$"Saved {path} (PNG, 1.9 MB). The image is on your user's PC.", "[Message from the owner] hi"],
            result.Content.Cast<TextContentBlock>().Select(block => block.Text));

        result = await CallAsync("annapc_files_get_image", ("path", Remote), ("name", "second"), ("replace", true));
        Assert.Contains(Path.Combine(Images, "annapc", "second.png"), ToolResults.Text(result));
    }

    [Fact]
    public async Task T_IMG_62_a_refusal_or_a_wrong_answer_from_the_pc_saves_nothing()
    {
        _getResult = new() { IsError = true, Content = [new TextContentBlock { Text = "The path is outside the shared folders." }] };
        var refused = await CallAsync("annapc_files_get_image", ("path", Remote));
        Assert.True(refused.IsError);
        Assert.Equal("The path is outside the shared folders.", ToolResults.Text(refused));

        _getResult = new() { Content = [ImageContentBlock.FromBytes("MZ program"u8.ToArray(), "image/png")] };
        Assert.True((await CallAsync("annapc_files_get_image", ("path", Remote))).IsError);

        _getResult = new() { Content = [new TextContentBlock { Text = "no image here" }] };
        Assert.True((await CallAsync("annapc_files_get_image", ("path", Remote))).IsError);

        _getResult = new() { Content = [ImageContentBlock.FromBytes(TestImages.Png, "image/png")] };
        Assert.True((await CallAsync("annapc_files_get_image", ("path", Remote), ("name", @"..\x.png"))).IsError);
        Assert.True((await CallAsync("annapc_files_get_image")).IsError);

        Assert.Empty(Directory.Exists(Images) ? Directory.GetFiles(Images, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task T_IMG_63_send_passes_the_image_on_and_returns_the_pcs_answer()
    {
        Directory.CreateDirectory(Images);
        var bytes = TestImages.PngOfSize(1_000_000);
        await File.WriteAllBytesAsync(Path.Combine(Images, "sent.png"), bytes, Ct);

        var result = await CallAsync("annapc_files_send_image", ("file", "sent.png"), ("path", @"C:\Shared\sent.png"));

        Assert.Equal(ToolResults.Text(_sendResult), ToolResults.Text(result));
        var (path, data, replace) = Assert.Single(_sent);
        Assert.Equal(@"C:\Shared\sent.png", path);
        Assert.False(replace);
        Assert.Equal(bytes, Convert.FromBase64String(data));

        await CallAsync("annapc_files_send_image", ("file", Path.Combine(Images, "sent.png")), ("path", @"C:\Shared\sent.png"), ("replace", true));
        Assert.True(_sent[1].Replace);

        _sendResult = new() { IsError = true, Content = [new TextContentBlock { Text = "Tool call denied." }] };
        var denied = await CallAsync("annapc_files_send_image", ("file", "sent.png"), ("path", @"C:\Shared\sent.png"));
        Assert.True(denied.IsError);
        Assert.Equal("Tool call denied.", ToolResults.Text(denied));
    }

    [Fact]
    public async Task T_IMG_64_a_file_outside_the_folder_never_leaves_this_pc()
    {
        var secret = Path.Combine(_workspace, "secret.png");
        await File.WriteAllBytesAsync(secret, TestImages.Png, Ct);

        var result = await CallAsync("annapc_files_send_image", ("file", secret), ("path", @"C:\Shared\sent.png"));

        Assert.True(result.IsError);
        Assert.Equal($"Put the image in {Images} first.", ToolResults.Text(result));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task T_IMG_65_other_tools_pass_through_and_so_does_everything_without_a_transfer_folder()
    {
        var view = await CallAsync("annapc_files_view_image", ("path", Remote));
        Assert.Equal(TestImages.Jpeg, Assert.Single(view.Content.OfType<ImageContentBlock>()).DecodedData.ToArray());
        Assert.Equal("other 7", ToolResults.Text(await CallAsync("annapc_unity_get_image", ("id", "7"))));

        _bridge.Images = null;
        var tools = (await _front.Client.ListToolsAsync(cancellationToken: Ct)).ToDictionary(tool => tool.Name, tool => tool.ProtocolTool);
        AssertInputs(tools["annapc_files_get_image"], ["path"], ["path"]);
        var raw = await CallAsync("annapc_files_get_image", ("path", Remote));
        Assert.Equal(TestImages.Png, Assert.Single(raw.Content.OfType<ImageContentBlock>()).DecodedData.ToArray());
    }

    [Fact]
    public void T_IMG_66_the_instructions_cover_chat_and_images()
    {
        Assert.Null(BridgeInstructions.For(chat: false, images: false));
        Assert.Equal(BridgeInstructions.Chat, BridgeInstructions.For(chat: true, images: false));
        Assert.Equal(ImageToolTexts.Instructions, BridgeInstructions.For(chat: false, images: true));
        Assert.Equal($"{BridgeInstructions.Chat}\n\n{ImageToolTexts.Instructions}", BridgeInstructions.For(chat: true, images: true));

        Assert.Equal(ImageToolTexts.Instructions, _bridge.CreateServerOptions().ServerInstructions);
        _bridge.OfferChatInstructions = true;
        Assert.Equal(BridgeInstructions.For(true, true), _bridge.CreateServerOptions().ServerInstructions);
    }

    public async ValueTask DisposeAsync()
    {
        await _front.DisposeAsync();
        await _bridge.DisposeAsync();
        await _files.DisposeAsync();
        await _other.DisposeAsync();
        Directory.Delete(_workspace, recursive: true);
    }

    private Task<CallToolResult> CallAsync(string tool, params (string Name, object Value)[] arguments) =>
        _front.Client.CallToolAsync(tool, arguments.ToDictionary(pair => pair.Name, pair => (object?)pair.Value), cancellationToken: Ct).AsTask();

    private static void AssertInputs(Tool tool, string[] names, string[] required)
    {
        Assert.Equal(names, tool.InputSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(required, tool.InputSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()).Order());
        Assert.Equal(JsonValueKind.Object, tool.InputSchema.ValueKind);
    }
}
