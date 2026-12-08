using Microsoft.Extensions.Time.Testing;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>FS §3.9: when the orb's buttons are out. Contract M3k-C1 §2.</summary>
public sealed class BannerOrbTests
{
    private static readonly ConnectedDevice Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private static readonly ConnectedDevice Per = new("fedcba9876543210fedcba9876543210", "Per's PC");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void T_ORB_01_a_new_connection_opens_the_buttons_for_five_seconds()
    {
        var engine = new OrbEngine(Snapshot());
        var banner = new BannerViewModel(engine, _clock);
        Assert.False(banner.IsOpen);

        engine.Publish(Snapshot(Anna));
        Assert.True(banner.IsVisible);
        Assert.True(banner.IsOpen);

        _clock.Advance(TimeSpan.FromSeconds(4.9));
        Assert.True(banner.IsOpen);
        _clock.Advance(TimeSpan.FromSeconds(0.2));
        Assert.False(banner.IsOpen);
    }

    [Fact]
    public void T_ORB_02_more_devices_joining_do_not_reopen_but_a_new_first_connection_does()
    {
        var engine = new OrbEngine(Snapshot());
        var banner = new BannerViewModel(engine, _clock);
        engine.Publish(Snapshot(Anna));
        _clock.Advance(TimeSpan.FromSeconds(6));
        Assert.False(banner.IsOpen);

        engine.Publish(Snapshot(Anna, Per));
        Assert.False(banner.IsOpen);
        engine.Publish(Snapshot(Per));
        Assert.False(banner.IsOpen);

        engine.Publish(Snapshot());
        Assert.False(banner.IsVisible);
        engine.Publish(Snapshot(Per));
        Assert.True(banner.IsOpen);
    }

    [Fact]
    public void T_ORB_03_the_pointer_opens_them_and_they_return_a_second_after_it_leaves()
    {
        var banner = Connected(out _);

        banner.PointerEntered();
        Assert.True(banner.IsOpen);
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(banner.IsOpen);

        banner.PointerLeft();
        _clock.Advance(TimeSpan.FromSeconds(0.9));
        Assert.True(banner.IsOpen);
        banner.PointerEntered();
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(banner.IsOpen);

        banner.PointerLeft();
        _clock.Advance(TimeSpan.FromSeconds(1.1));
        Assert.False(banner.IsOpen);
    }

    [Fact]
    public void T_ORB_04_the_pointer_inside_at_the_five_second_mark_keeps_them_out()
    {
        var engine = new OrbEngine(Snapshot());
        var banner = new BannerViewModel(engine, _clock);
        engine.Publish(Snapshot(Anna));

        _clock.Advance(TimeSpan.FromSeconds(2));
        banner.PointerEntered();
        _clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(banner.IsOpen);

        banner.PointerLeft();
        _clock.Advance(TimeSpan.FromSeconds(1.1));
        Assert.False(banner.IsOpen);

        engine.Publish(Snapshot());
        engine.Publish(Snapshot(Anna));
        _clock.Advance(TimeSpan.FromSeconds(1));
        banner.PointerEntered();
        banner.PointerLeft();
        _clock.Advance(TimeSpan.FromSeconds(1.5));
        Assert.True(banner.IsOpen); // the 5-second opening still runs
        _clock.Advance(TimeSpan.FromSeconds(2.6));
        Assert.False(banner.IsOpen);
    }

    [Fact]
    public void T_ORB_05_a_click_holds_them_out_until_the_next_click()
    {
        var banner = Connected(out _);

        banner.ToggleOpen();
        Assert.True(banner.IsOpen);
        banner.PointerEntered();
        banner.PointerLeft();
        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(banner.IsOpen);

        banner.ToggleOpen();
        Assert.False(banner.IsOpen);

        banner.PointerEntered();
        banner.ToggleOpen();
        banner.ToggleOpen();
        Assert.True(banner.IsOpen); // the pointer is still inside
        banner.PointerLeft();
        _clock.Advance(TimeSpan.FromSeconds(1.1));
        Assert.False(banner.IsOpen);
    }

    [Fact]
    public void T_ORB_06_close_and_the_end_of_every_session_put_them_away_at_once()
    {
        var banner = Connected(out var engine);

        banner.PointerEntered();
        banner.ToggleOpen();
        banner.Close();
        Assert.False(banner.IsOpen);
        _clock.Advance(TimeSpan.FromSeconds(10));
        Assert.False(banner.IsOpen);
        banner.PointerEntered();
        Assert.True(banner.IsOpen);

        banner.ToggleOpen();
        engine.Publish(Snapshot());
        Assert.False(banner.IsOpen);
        Assert.False(banner.IsVisible);
        _clock.Advance(TimeSpan.FromSeconds(10));
        Assert.False(banner.IsOpen);
    }

    [Fact]
    public void T_ORB_07_is_open_is_announced_only_when_it_changes()
    {
        var banner = Connected(out _);
        var changes = new List<bool>();
        banner.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(BannerViewModel.IsOpen))
            {
                changes.Add(banner.IsOpen);
            }
        };

        banner.PointerEntered();
        banner.PointerEntered();
        banner.ToggleOpen();
        banner.PointerLeft();
        banner.Close();
        banner.Close();

        Assert.Equal([true, false], changes);
    }

    private BannerViewModel Connected(out OrbEngine engine)
    {
        engine = new OrbEngine(Snapshot());
        var banner = new BannerViewModel(engine, _clock);
        engine.Publish(Snapshot(Anna));
        _clock.Advance(TimeSpan.FromSeconds(6));
        Assert.False(banner.IsOpen);
        return banner;
    }

    private static HostSnapshot Snapshot(params ConnectedDevice[] sessions) => new(true, false, sessions, null, [], [], 0, false, []);

    internal sealed class OrbEngine(HostSnapshot initial) : IHostEngine
    {
        public HostSnapshot Current { get; private set; } = initial;

        public event Action<HostSnapshot>? Changed;

        public int Pauses { get; private set; }

        public void Publish(HostSnapshot snapshot)
        {
            Current = snapshot;
            Changed?.Invoke(snapshot);
        }

        public Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PairingCode("48210937", DateTimeOffset.UtcNow.AddMinutes(10)));

        public Task PauseAsync()
        {
            Pauses++;
            return Task.CompletedTask;
        }

        public void Resume()
        {
        }

        public Task RemoveDeviceAsync(string deviceId) => Task.CompletedTask;

        public Rmb.Host.Discovery.DiscoveryResult Scan() => new([], []);

        public void Share(string id)
        {
        }

        public void Unshare(string id)
        {
        }

        public int ExportActivity(string path) => 0;

        public IReadOnlyList<ActivityEntry> ReadActivity() => [];

        public void RemoveRule(string id)
        {
        }
    }
}
