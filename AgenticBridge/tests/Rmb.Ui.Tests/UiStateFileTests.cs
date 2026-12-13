using System.IO;
using System.Text.Json;
using Rmb.Host.App;
using Rmb.Host.Presentation;

namespace Rmb.Ui.Tests;

/// <summary>FS §3.9: the orb's place survives a restart. Contract M3k-C1 §3.</summary>
public sealed class UiStateFileTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("rmb-ui-state-").FullName;

    private string FilePath => Path.Combine(_directory, "ui-state.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void T_ORB_20_the_place_and_the_tray_notice_flag_are_saved_without_losing_each_other()
    {
        var state = new UiStateFile(_directory);
        Assert.False(state.TrayNoticeShown);
        Assert.Null(state.Orb);

        state.SaveOrb(new OrbPlace(OrbEdge.Left, 0, 512.5));
        Assert.Equal(new OrbPlace(OrbEdge.Left, 0, 512.5), new UiStateFile(_directory).Orb);
        Assert.False(state.TrayNoticeShown);

        state.SaveTrayNoticeShown();
        Assert.True(state.TrayNoticeShown);
        Assert.Equal(new OrbPlace(OrbEdge.Left, 0, 512.5), state.Orb);

        state.SaveOrb(new OrbPlace(OrbEdge.Top, 900, -200));
        Assert.True(state.TrayNoticeShown);
        Assert.Equal(new OrbPlace(OrbEdge.Top, 900, -200), state.Orb);

        using (var document = JsonDocument.Parse(File.ReadAllText(FilePath)))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("trayNoticeShown").GetBoolean());
            var orb = root.GetProperty("orb");
            Assert.Equal("top", orb.GetProperty("edge").GetString());
            Assert.Equal(900, orb.GetProperty("x").GetDouble());
            Assert.Equal(-200, orb.GetProperty("y").GetDouble());
        }

        // The getters read the file each time, and the file of 0.3.5 and earlier still reads.
        File.WriteAllText(FilePath, """{"trayNoticeShown":true}""");
        Assert.True(state.TrayNoticeShown);
        Assert.Null(state.Orb);
        File.WriteAllText(FilePath, """{"orb":{"edge":"RIGHT","x":1920,"y":346}}""");
        Assert.False(state.TrayNoticeShown);
        Assert.Equal(new OrbPlace(OrbEdge.Right, 1920, 346), state.Orb);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Theory]
    [InlineData("""{"trayNoticeShown":true,"orb":{"edge":"bottom","x":900,"y":1040}}""", true)]
    [InlineData("""{"trayNoticeShown":true,"orb":{"edge":"","x":900,"y":0}}""", true)]
    [InlineData("""{"trayNoticeShown":true,"orb":{"x":900,"y":0}}""", true)]
    [InlineData("""{"trayNoticeShown":true,"orb":{"edge":"left","y":500}}""", true)]
    [InlineData("""{"trayNoticeShown":true,"orb":{"edge":"left","x":"NaN","y":500}}""", true)]
    [InlineData("""{"trayNoticeShown":true,"orb":{"edge":"left","x":0,"y":"Infinity"}}""", true)]
    [InlineData("""{"trayNoticeShown":true,"orb":{"edge":"left","x":0,"y":1e400}}""", true)]
    [InlineData("""{"trayNoticeShown":true,"orb":null}""", true)]
    [InlineData("""{"trayNoticeShown":true,"orb":"right"}""", true)]
    [InlineData("""not json""", false)]
    [InlineData("""{"trayNoticeShown":tr""", false)]
    [InlineData("", false)]
    public void T_ORB_21_a_missing_or_damaged_place_reads_as_none(string content, bool trayNoticeShown)
    {
        var state = new UiStateFile(_directory);
        File.WriteAllText(FilePath, content);

        Assert.Null(state.Orb);
        if (trayNoticeShown)
        {
            Assert.True(state.TrayNoticeShown);
        }

        // Saving over a damaged file works and keeps what could still be read.
        state.SaveOrb(new OrbPlace(OrbEdge.Right, 1920, 346));
        Assert.Equal(new OrbPlace(OrbEdge.Right, 1920, 346), state.Orb);
        if (trayNoticeShown)
        {
            Assert.True(state.TrayNoticeShown);
        }

        Assert.False(new UiStateFile(Path.Combine(_directory, "missing")).TrayNoticeShown);
        Assert.Null(new UiStateFile(Path.Combine(_directory, "missing")).Orb);
    }
}
