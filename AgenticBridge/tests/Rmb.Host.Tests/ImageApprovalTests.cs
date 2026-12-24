using System.Text;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;
using Rmb.Host.Control;
using Rmb.Host.Presentation;
using Rmb.Host.Terminal;
using Rmb.TestSupport;

namespace Rmb.Host.Tests;

/// <summary>S21: the owner sees what is sent, and no image contents reach the window or Activity. Contract M3n-C1 §5.7, §5.8.</summary>
public sealed class ImageApprovalTests : IAsyncLifetime
{
    private const string Target = @"C:\Shared\sent.png";
    private static readonly Caller Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-image-approval-").FullName;
    private readonly Prompt _prompt = new();
    private InMemoryMcp _files = null!;
    private InMemoryMcp _guarded = null!;
    private ActivityLog _log = null!;
    private string? _received;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _files = await InMemoryMcp.StartAsync(InMemoryMcp.ServerWithTools(McpServerTool.Create(
            (string path, string data, bool replace = false) =>
            {
                _received = data;
                return "saved";
            },
            new McpServerToolCreateOptions { Name = "send_image", ReadOnly = false })), Ct);
        _log = new ActivityLog(Path.Combine(_workspace, "activity.db"), _clock, TimeSpan.FromDays(90));
        var gate = new ApprovalGate(_prompt, _log, _clock, TimeSpan.FromMinutes(2), new TerminalGrantScopes(),
            new ApprovalRuleStore(Path.Combine(_workspace, "approval-rules.json"), _clock));
        _guarded = await InMemoryMcp.StartAsync(gate.CreateGuardedServerOptions("files", _files.Client, ServerPolicy.AllowReadOnly, Anna), Ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T_IMG_20_the_request_and_activity_describe_the_image_without_its_contents(bool replace)
    {
        var bytes = TestImages.PngOfSize(1536 * 1024);
        var data = Convert.ToBase64String(bytes);

        await SendAsync(data, replace);

        var request = Assert.Single(_prompt.Requests);
        Assert.Contains("PNG, 1.5 MB", request.Arguments);
        Assert.DoesNotContain(data[..200], request.Arguments);
        Assert.DoesNotContain("\"data\"", request.Arguments);
        Assert.Equal(replace, request.Arguments.Contains("replace", StringComparison.Ordinal));
        var entry = Assert.Single(_log.ReadAll());
        Assert.Contains("PNG, 1.5 MB", entry.Arguments);
        Assert.Contains("sent.png", entry.Arguments);
        Assert.DoesNotContain(data[..40], entry.Arguments);
        Assert.Equal(data, _received);

        _log.Dispose();
        var stored = await File.ReadAllBytesAsync(Path.Combine(_workspace, "activity.db"), Ct);
        Assert.False(stored.AsSpan().IndexOf(Encoding.ASCII.GetBytes(data[..40])) >= 0, "the log file holds image contents");
    }

    [Theory]
    [InlineData("bm90IGFuIGltYWdl")]
    [InlineData("%%%")]
    public async Task T_IMG_21_other_content_is_named_as_no_image(string data)
    {
        await SendAsync(data, replace: false);

        Assert.Contains("not an image", Assert.Single(_prompt.Requests).Arguments);
        Assert.DoesNotContain(data, Assert.Single(_log.ReadAll()).Arguments);
    }

    [Fact]
    public async Task T_IMG_22_the_approval_window_says_what_is_sent_where_and_whether_it_replaces()
    {
        await SendAsync(Convert.ToBase64String(TestImages.PngOfSize(1536 * 1024)), replace: true);
        var approval = new ApprovalViewModel(Assert.Single(_prompt.Requests), TimeSpan.FromMinutes(2), _clock);

        Assert.Equal("Anna's laptop wants to send an image", approval.Title);
        Assert.Equal("Files · send an image", approval.Where);
        Assert.Equal([Target, "PNG, 1.5 MB", "Replaces the file if it exists."], approval.Details.Split('\n', StringSplitOptions.TrimEntries));

        _prompt.Requests.Clear();
        await SendAsync(Convert.ToBase64String(TestImages.Png), replace: false);
        approval = new ApprovalViewModel(Assert.Single(_prompt.Requests), TimeSpan.FromMinutes(2), _clock);
        Assert.Equal([Target, $"PNG, {TestImages.Png.Length} bytes"], approval.Details.Split('\n', StringSplitOptions.TrimEntries));
    }

    public async ValueTask DisposeAsync()
    {
        await _guarded.DisposeAsync();
        await _files.DisposeAsync();
        _log.Dispose();
        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may still hold the file briefly; the OS cleans the temp folder later.
        }
    }

    private async Task SendAsync(string data, bool replace)
    {
        var arguments = new Dictionary<string, object?> { ["path"] = Target, ["data"] = data };
        if (replace)
        {
            arguments["replace"] = true;
        }

        await _guarded.Client.CallToolAsync("send_image", arguments, cancellationToken: Ct);
    }

    private sealed class Prompt : IOwnerPrompt
    {
        public List<ApprovalRequest> Requests { get; } = [];

        public Task<ApprovalDecision> AskAsync(ApprovalRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(ApprovalDecision.AllowOnce);
        }
    }
}
