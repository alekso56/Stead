using Rmb.Host.Control;

namespace Rmb.Host.Tests;

/// <summary>S20: the saved "Keep it on until I turn it off" state. Contract M3n-C1 §1.</summary>
public sealed class UnattendedStoreTests : IDisposable
{
    private const string Anna = "0123456789abcdef0123456789abcdef";
    private const string Per = "fedcba9876543210fedcba9876543210";
    private const string Later = "00000000000000000000000000000001";

    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-unattended-").FullName;
    private int _changes;

    private string StorePath => Path.Combine(_workspace, "unattended.json");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void T_KEEP_01_it_is_off_until_turned_on_and_then_covers_only_what_was_chosen()
    {
        var store = Open();
        Assert.Null(store.Current);
        Assert.False(store.WasDamaged);
        Assert.False(store.Covers(Anna, "terminal"));

        store.TurnOn([Anna, Per], ["unity", "files"]);

        Assert.Equal([Anna, Per], store.Current!.Devices);
        Assert.Equal(["files", "unity"], store.Current.Servers.Order());
        foreach (var server in new[] { "terminal", "servers", "unity", "files" })
        {
            Assert.True(store.Covers(Anna, server), server);
            Assert.True(store.Covers(Per, server), server);
            Assert.False(store.Covers(Later, server), server);
        }

        Assert.False(store.Covers(Anna, "blender"));
        Assert.False(store.Covers(Anna, "Unity"));
        Assert.False(store.Covers(Anna, "chat"));
        Assert.Equal(1, _changes);
    }

    [Fact]
    public void T_KEEP_02_it_survives_a_restart()
    {
        Open().TurnOn([Anna], ["unity"]);

        var reopened = Open();

        Assert.True(reopened.Covers(Anna, "unity"));
        Assert.True(reopened.Covers(Anna, "terminal"));
        Assert.False(reopened.Covers(Per, "terminal"));
        Assert.Equal(["unity"], reopened.Current!.Servers);
    }

    [Fact]
    public void T_KEEP_03_changing_the_servers_doesnt_add_devices_paired_later()
    {
        var store = Open();
        store.TurnOn([Anna], ["unity"]);

        store.TurnOn([Anna, Later], ["blender", "terminal", "servers", "blender"]);

        Assert.Equal([Anna], store.Current!.Devices);
        Assert.Equal(["blender"], store.Current.Servers);
        Assert.False(store.Covers(Later, "terminal"));

        store.Include(Later);
        store.Include(Later);

        Assert.True(store.Covers(Later, "blender"));
        Assert.Equal([Anna, Later], store.Current.Devices);
        Assert.Equal(3, _changes);
        Assert.Equal([Anna, Later], Open().Current!.Devices);
    }

    [Fact]
    public void T_KEEP_04_removed_devices_and_servers_stay_out_when_they_come_back()
    {
        var store = Open();
        store.TurnOn([Anna, Per], ["unity", "blender", "files"]);

        store.RemoveDevice(Per);
        store.KeepOnlyServers(["files", "terminal", "unity"]);

        Assert.False(store.Covers(Per, "terminal"));
        Assert.False(store.Covers(Anna, "blender"));
        Assert.True(store.Covers(Anna, "unity"));
        store.KeepOnlyServers(["files", "terminal", "unity", "blender"]);
        Assert.False(store.Covers(Anna, "blender"));
        Assert.Equal(3, _changes);

        var reopened = Open();
        Assert.Equal([Anna], reopened.Current!.Devices);
        Assert.Equal(["files", "unity"], reopened.Current.Servers.Order());

        // The last device gone doesn't turn it off: the owner turned it on and can include the next one.
        store.RemoveDevice(Anna);
        Assert.NotNull(store.Current);
        Assert.Empty(store.Current.Devices);
    }

    [Fact]
    public void T_KEEP_05_off_is_saved_and_nothing_can_be_added_while_off()
    {
        var store = Open();
        store.TurnOn([Anna], ["unity"]);

        store.TurnOff();
        store.TurnOff();
        store.Include(Per);
        store.RemoveDevice(Anna);
        store.KeepOnlyServers([]);

        Assert.Null(store.Current);
        Assert.False(store.Covers(Anna, "terminal"));
        Assert.Equal(2, _changes);
        Assert.Null(Open().Current);
        Assert.False(Open().WasDamaged);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"devices":["0123456789abcdef0123456789abcdef"]}""")]
    [InlineData("""{"devices":null,"servers":[]}""")]
    [InlineData("""{"devices":["0123456789ABCDEF0123456789ABCDEF"],"servers":[]}""")]
    [InlineData("""{"devices":["*"],"servers":[]}""")]
    [InlineData("""{"devices":["0123456789abcdef0123456789abcdef",null],"servers":[]}""")]
    [InlineData("""{"devices":["0123456789abcdef0123456789abcdef"],"servers":[null]}""")]
    [InlineData("""{"devices":["0123456789abcdef0123456789abcdef"],"servers":["unity"]""")]
    public async Task T_KEEP_06_a_damaged_file_means_off(string content)
    {
        await File.WriteAllTextAsync(StorePath, content, Ct);

        var store = Open();

        Assert.Null(store.Current);
        Assert.True(store.WasDamaged);
        Assert.False(store.Covers(Anna, "terminal"));

        store.TurnOn([Anna], []);
        Assert.True(Open().Covers(Anna, "terminal"));
    }

    [Fact]
    public void T_KEEP_07_a_change_that_cannot_be_saved_changes_nothing_but_stop_always_stops()
    {
        var store = Open();
        store.TurnOn([Anna], ["unity"]);
        using (new FileStream(StorePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<Exception>(() => store.Include(Per));
            Assert.False(store.Covers(Per, "terminal"));
            Assert.True(store.Covers(Anna, "terminal"));
            Assert.Equal(1, _changes);

            Assert.ThrowsAny<Exception>(store.TurnOff);
            Assert.Null(store.Current);
            Assert.False(store.Covers(Anna, "terminal"));
            Assert.Equal(2, _changes);
        }
    }

    [Fact]
    public void T_KEEP_08_only_real_device_ids_are_taken_and_the_state_cannot_be_changed_from_outside()
    {
        var store = Open();
        Assert.ThrowsAny<ArgumentException>(() => store.TurnOn(["*"], []));
        Assert.Null(store.Current);
        var devices = new List<string> { Anna };
        store.TurnOn(devices, []);
        devices.Add(Per);
        Assert.False(store.Covers(Per, "terminal"));
        Assert.ThrowsAny<ArgumentException>(() => store.Include("Per"));

        // Raised outside the lock, so a handler may read the store from another thread.
        var read = false;
        store.Changed += () => read = Task.Run(() => store.Covers(Anna, "terminal")).Wait(TimeSpan.FromSeconds(5));
        store.Include(Per);
        Assert.True(read);
    }

    public void Dispose() => Directory.Delete(_workspace, recursive: true);

    private UnattendedStore Open()
    {
        var store = new UnattendedStore(StorePath);
        store.Changed += () => _changes++;
        return store;
    }
}
