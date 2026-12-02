using System.IO;
using Rmb.Bridge.Tray;

namespace Rmb.Ui.Tests;

/// <summary>DEV-014: the Bridge app's --background option (spec §3.7 item 1). Contract M3i-C1 §3.</summary>
public sealed class BridgeOptionsTests
{
    private const string Data = @"D:\Bridge data";

    [Fact]
    public void T_START_10_background_is_a_flag_in_any_position_and_off_by_default()
    {
        var first = BridgeOptions.Parse(["--background", "--data-dir", Data]);
        var last = BridgeOptions.Parse(["--data-dir", Data, "--background"]);
        var without = BridgeOptions.Parse(["--data-dir", Data]);
        var none = BridgeOptions.Parse([]);

        Assert.True(first.Background);
        Assert.True(last.Background);
        Assert.False(without.Background);
        Assert.False(none.Background);
        Assert.Equal(Path.GetFullPath(Data), first.DataDirectory);
        Assert.Equal(Path.GetFullPath(Data), last.DataDirectory);
        Assert.Equal("RMB", Path.GetFileName(none.DataDirectory));
    }

    [Theory]
    [InlineData("--background", "--background")]
    [InlineData("--background", "extra")]
    [InlineData("--background=1")]
    [InlineData("--data-dir")]
    [InlineData("--data-dir", "--background")]
    [InlineData("--data-dir", "a", "--data-dir", "b")]
    [InlineData("--verbose")]
    public void T_START_11_unknown_repeated_or_incomplete_options_are_refused(params string[] args)
    {
        Assert.Throws<ArgumentException>(() => BridgeOptions.Parse(args));
    }

    [Fact]
    public void T_START_12_the_update_restart_drops_background_and_keeps_the_rest_in_order()
    {
        Assert.Equal(["--data-dir", Data, "--profile", @"D:\p"],
            BridgeOptions.RestartArguments(["--data-dir", Data, "--background", "--profile", @"D:\p"]));
        Assert.Equal(["--data-dir", Data], BridgeOptions.RestartArguments(["--data-dir", Data]));
        Assert.Empty(BridgeOptions.RestartArguments(["--background"]));
    }

    [Theory]
    [InlineData(true, false, 0, false)]
    [InlineData(true, false, 3, false)]
    [InlineData(true, true, 0, true)]
    [InlineData(true, true, 3, true)]
    [InlineData(false, false, 0, true)]
    [InlineData(false, false, 2, false)]
    [InlineData(false, true, 2, true)]
    public void T_START_13_a_background_start_opens_the_window_only_when_asked(bool background, bool openRequested, int pairedPcs, bool expected)
    {
        Assert.Equal(expected, BridgeStartup.ShouldOpenWindow(background, openRequested, pairedPcs));
    }
}
