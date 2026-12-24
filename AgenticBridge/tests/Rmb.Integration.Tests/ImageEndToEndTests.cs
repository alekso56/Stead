using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>DEV-022 through the executables: images between the PCs without an upload service. Contract M3n-C1 §5, §6.</summary>
[Collection(RelayCollection.Name)]
public sealed class ImageEndToEndTests(RelayContainer relay) : IAsyncLifetime
{
    private const int LargestImage = 25 * 1024 * 1024;
    private static readonly TimeSpan Wait = TestChain.StartupTimeout;

    private TestChain? _chain;
    private McpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConsoleProcess Host => _chain!.Host!;

    private string Images => Path.Combine(_chain!.Workspace, "ai-pc-images");

    public async ValueTask InitializeAsync()
    {
        _chain = new TestChain(relay.RelayUrl, extraHostSettings: new Dictionary<string, object?> { ["filesWritable"] = true, ["approvalTimeoutSeconds"] = 90 });
        await _chain.StartHostAsync();
        await _chain.PairAsync();

        // Never the test runner's real Pictures folder.
        var settings = Path.Combine(_chain.BridgeData, "settings.json");
        var json = JsonNode.Parse(await File.ReadAllTextAsync(settings, Ct))!;
        json["imageFolder"] = Images;
        await File.WriteAllTextAsync(settings, json.ToJsonString(), Ct);

        _client = await _chain.ConnectThroughShimAsync();
        await _chain.ReadHelloUntilItWorksAsync(_client, Wait);
    }

    [Fact]
    public async Task T_IMG_40_an_image_is_viewed_copied_here_and_sent_back_unchanged()
    {
        Assert.Contains("Never use ShareX", _client.ServerInstructions);
        var bytes = TestImages.PngOfSize(600_000);
        var remote = Path.Combine(_chain!.SharedFolder, "screen.png");
        await File.WriteAllBytesAsync(remote, bytes, Ct);

        var view = await CallAsync("view_image", ("path", remote));
        Assert.True(view.IsError != true, ToolResults.Text(view));
        Assert.Equal(bytes, Assert.Single(view.Content.OfType<ImageContentBlock>()).DecodedData.ToArray());

        var get = await CallAsync("get_image", ("path", remote));
        var local = Path.Combine(Images, _chain.Alias, "screen.png");
        Assert.Equal($"Saved {local} (PNG, 586 KB). The image is on your user's PC.", ToolResults.Text(get));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(local, Ct));

        var back = Path.Combine(_chain.SharedFolder, "back.png");
        var sent = await SendAsync($@"{_chain.Alias}\screen.png", back, "allow");
        Assert.True(sent.IsError != true, ToolResults.Text(sent));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(back, Ct));

        var denied = await SendAsync(local, Path.Combine(_chain.SharedFolder, "denied.png"), "deny");
        Assert.True(denied.IsError);
        Assert.False(File.Exists(Path.Combine(_chain.SharedFolder, "denied.png")));

        // Neither the approval line, Activity nor any file of the Host holds image contents.
        var contents = Convert.ToBase64String(bytes)[4_000..4_060];
        Assert.DoesNotContain(Host.DrainOutput(), line => line.Contains(contents, StringComparison.Ordinal));
        var export = Path.Combine(_chain.Workspace, "activity.csv");
        await Host.WriteLineAsync($"export {export}");
        await Host.WaitForLineAsync("^EXPORTED ", Wait);
        var csv = await File.ReadAllTextAsync(export, Ct);
        Assert.Contains("PNG, 586 KB", csv);
        Assert.Contains("files,get_image", csv);
        Assert.DoesNotContain(contents, csv);
        foreach (var file in Directory.EnumerateFiles(_chain.HostData, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, Ct);
            Assert.False(copy.ToArray().AsSpan().IndexOf(Encoding.ASCII.GetBytes(contents)) >= 0, $"{file} holds image contents");
        }
    }

    [Fact]
    public async Task T_IMG_41_the_largest_image_goes_both_ways()
    {
        var bytes = TestImages.PngOfSize(LargestImage);
        var remote = Path.Combine(_chain!.SharedFolder, "large.png");
        await File.WriteAllBytesAsync(remote, bytes, Ct);

        var get = await CallAsync("get_image", ("path", remote));
        Assert.True(get.IsError != true, ToolResults.Text(get));
        Assert.True((await File.ReadAllBytesAsync(Path.Combine(Images, _chain.Alias, "large.png"), Ct)).SequenceEqual(bytes));

        var back = Path.Combine(_chain.SharedFolder, "large-back.png");
        var sent = await SendAsync($@"{_chain.Alias}\large.png", back, "allow");
        Assert.True(sent.IsError != true, ToolResults.Text(sent));
        Assert.True((await File.ReadAllBytesAsync(back, Ct)).SequenceEqual(bytes));
        Assert.Equal(TestChain.HelloContent, ToolResults.Text(await _chain.ReadHelloAsync(_client, Ct)));
    }

    [Fact]
    public async Task T_IMG_42_other_files_and_places_are_refused_on_both_sides()
    {
        var renamed = Path.Combine(_chain!.SharedFolder, "notes.png");
        await File.WriteAllTextAsync(renamed, "just text", Ct);
        var outside = Path.Combine(_chain.Workspace, "outside.png");
        await File.WriteAllBytesAsync(outside, TestImages.Png, Ct);

        foreach (var (tool, path) in new[] { ("view_image", renamed), ("get_image", renamed), ("view_image", outside), ("get_image", outside) })
        {
            Assert.True((await CallAsync(tool, ("path", path))).IsError, $"{tool} {path}");
        }

        var unsent = await CallAsync("send_image", ("file", outside), ("path", Path.Combine(_chain.SharedFolder, "x.png")));
        Assert.True(unsent.IsError);
        Assert.Contains($"Put the image in {Images} first.", ToolResults.Text(unsent));
        Assert.False(Directory.Exists(Images) && Directory.EnumerateFiles(Images, "*", SearchOption.AllDirectories).Any());
        Assert.False(File.Exists(Path.Combine(_chain.SharedFolder, "x.png")));
    }

    public async ValueTask DisposeAsync()
    {
        if (_chain is not null)
        {
            await _chain.DisposeAsync();
        }
    }

    private Task<CallToolResult> CallAsync(string tool, params (string Name, object Value)[] arguments) => _client.CallToolAsync(
        $"{_chain!.Alias}_files_{tool}", arguments.ToDictionary(pair => pair.Name, pair => (object?)pair.Value), cancellationToken: Ct)
        .AsTask().WaitAsync(TimeSpan.FromSeconds(60), Ct);

    private async Task<CallToolResult> SendAsync(string file, string path, string answer)
    {
        var call = CallAsync("send_image", ("file", file), ("path", path));
        var match = await Host.WaitForLineAsync($@"^APPROVAL (\d+) {_chain!.BridgeDeviceId} files send_image (.*)$", TimeSpan.FromSeconds(60));
        Assert.Contains("PNG, ", match.Groups[2].Value);
        Assert.True(match.Groups[2].Value.Length < 1000, "the approval line is long: it may hold image contents");
        await Host.WriteLineAsync($"{answer} {match.Groups[1].Value}");
        return await call;
    }
}
