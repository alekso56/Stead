using Rmb.Install;

namespace Rmb.Install.Tests;

/// <summary>DEV-014: the Bridge's update card says AI apps must restart their servers (spec §3.7 item 3). Contract M3i-C1 §5.</summary>
public sealed class UpdatePromptNoteTests : IDisposable
{
    private const string Note = "Your AI apps lose the Bridge's tools until you restart them.";

    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-update-note-").FullName;

    [Fact]
    public void T_D2_20_the_card_exposes_the_restart_note_and_none_without_one()
    {
        var coordinator = new UpdateCoordinator("bridge", "unused", new UpdatePromptTests.Platform(Path.Combine(_workspace, "packages")),
            new NoManifest(), Path.Combine(_workspace, "state"), TimeProvider.System, _ => { });

        var bridge = new UpdatePromptViewModel(coordinator, [], Note);
        var host = new UpdatePromptViewModel(coordinator, []);

        Assert.Equal(Note, bridge.RestartNote);
        Assert.Equal(string.Empty, host.RestartNote);
    }

    public void Dispose() => Directory.Delete(_workspace, recursive: true);

    private sealed class NoManifest : IManifestSource
    {
        public Task<byte[]> GetAsync(CancellationToken cancellationToken) => Task.FromResult(Array.Empty<byte>());
    }
}
