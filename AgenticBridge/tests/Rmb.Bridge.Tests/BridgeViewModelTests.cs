using Microsoft.Extensions.Time.Testing;
using Rmb.Bridge.Connect;
using Rmb.Bridge.Presentation;
using Rmb.RelayClient;

namespace Rmb.Bridge.Tests;

/// <summary>R3 and R10 screens on the Bridge: adding a PC and connecting the AI apps. Contract M3b-C1 §3.1.</summary>
public sealed class BridgeViewModelTests : IDisposable
{
    private readonly string _profile = Directory.CreateTempSubdirectory("rmb-bridge-vm-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T_R3_06_add_a_pc_accepts_the_code_with_or_without_a_space_and_shows_the_number_to_tell()
    {
        string? claimedCode = null;
        string? claimedAlias = null;
        var addPc = new AddPcViewModel((code, alias, number, _) =>
        {
            claimedCode = code;
            claimedAlias = alias;
            number.Report("381274");
            return Task.FromResult(new PairOutcome(true, null));
        });

        addPc.Code = "4821 093";
        addPc.Alias = "mumpc";
        Assert.False(addPc.CanPair);
        addPc.Code = "4821 0937";
        Assert.True(addPc.CanPair);
        addPc.Alias = "Mum PC";
        Assert.False(addPc.CanPair);
        addPc.Alias = "mumpc";

        await addPc.PairAsync(Ct);

        Assert.Equal("48210937", claimedCode);
        Assert.Equal("mumpc", claimedAlias);
        Assert.Equal("Tell them this number: 381 274", addPc.ConfirmText);
        Assert.Equal("Paired", addPc.ResultText);
    }

    [Theory]
    [InlineData("unknown", "That code doesn't exist. Check the digits.")]
    [InlineData("expired", "That code has expired. Ask for a new one.")]
    [InlineData("owner_offline", "Their PC isn't connected right now.")]
    [InlineData("denied", "They declined.")]
    [InlineData("rate_limited", "Too many tries. Wait a while and try again.")]
    public async Task T_R3_06_refusals_are_explained_in_plain_words(string reason, string text)
    {
        var addPc = new AddPcViewModel((_, _, _, _) => Task.FromResult(new PairOutcome(false, reason))) { Code = "48210937", Alias = "mumpc" };

        await addPc.PairAsync(Ct);

        Assert.Equal(text, addPc.ResultText);
    }

    [Fact]
    public void T_R10_12_connect_apps_lists_each_app_with_its_state_and_connects_and_undoes()
    {
        Directory.CreateDirectory(Path.Combine(_profile, @"AppData\Roaming\Claude"));
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
        var connector = new AppConnector(UserFolders.UnderProfile(_profile), @"C:\RMB\rmb-mcp.exe", @"C:\RMB\data", null, clock);
        var apps = new AppsViewModel(connector);

        Assert.Equal(["Claude Desktop", "Claude Code", "ChatGPT desktop"], apps.Rows.Select(row => row.Name));
        var desktop = apps.Rows[0];
        Assert.Equal("Not connected", desktop.StateText);
        Assert.True(desktop.CanConnect);
        Assert.Equal("App not found on this PC", apps.Rows[2].StateText);
        Assert.False(apps.Rows[2].CanConnect);

        desktop.Connect.Execute(null);
        Assert.Equal("Connected · restart Claude Desktop to load it", desktop.StateText);
        Assert.True(desktop.CanUndo);
        Assert.False(string.IsNullOrWhiteSpace(apps.LastMessage));

        clock.Advance(TimeSpan.FromSeconds(1));
        desktop.Undo.Execute(null);
        Assert.Equal("Not connected", desktop.StateText);
    }

    [Fact]
    public void T_R3_07_the_pcs_list_shows_each_target_with_its_status()
    {
        var pcs = new PcsViewModel([new PcRow("perpc", "Per's PC", "Online"), new PcRow("mumpc", "Mum's laptop", "Waiting for approval")]);

        Assert.Equal(2, pcs.Rows.Count);
        Assert.Equal("Online", pcs.Rows[0].StatusText);
        Assert.Contains("perpc_", pcs.Rows[0].ToolsText);
    }

    public void Dispose() => Directory.Delete(_profile, recursive: true);
}
