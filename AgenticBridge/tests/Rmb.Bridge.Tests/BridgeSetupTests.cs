using System.ComponentModel;
using Rmb.Bridge.Presentation;

namespace Rmb.Bridge.Tests;

/// <summary>F11: the installed Bridge sets itself up on first start. Contract M3cF-C1 §1.1.</summary>
public sealed class BridgeSetupTests
{
    private static readonly Uri Packaged = new("wss://relay.example.org/v1/ws");

    [Fact]
    public void T_F11_01_with_a_built_in_relay_only_the_name_is_asked()
    {
        var setup = new BridgeSetupViewModel(Packaged, "ANNA-LAPTOP");

        Assert.False(setup.ShowsRelay);
        Assert.Equal("ANNA-LAPTOP", setup.DeviceName);
        Assert.Equal(Packaged.AbsoluteUri, setup.RelayAddress);
        setup.DeviceName = "  Anna's laptop  ";

        Assert.True(setup.TrySave(out var relay, out var name));
        Assert.Equal(Packaged, relay);
        Assert.Equal("Anna's laptop", name);
        Assert.Equal(string.Empty, setup.ErrorText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relay.example.org")]
    [InlineData("https://relay.example.org/v1/ws")]
    [InlineData("wss://user:secret@relay.example.org/v1/ws")]
    [InlineData("ws:///v1/ws")]
    public void T_F11_02_without_a_built_in_relay_the_address_must_be_ws_or_wss(string address)
    {
        var setup = new BridgeSetupViewModel(null, "ANNA-LAPTOP");
        Assert.True(setup.ShowsRelay);
        Assert.Equal(string.Empty, setup.RelayAddress);
        setup.RelayAddress = address;

        Assert.False(setup.TrySave(out _, out _));
        Assert.Equal("Enter an address starting with ws:// or wss://.", setup.ErrorText);
    }

    [Fact]
    public void T_F11_03_a_lan_address_is_accepted_and_the_error_clears()
    {
        var setup = new BridgeSetupViewModel(null, "ANNA-LAPTOP") { RelayAddress = "nonsense" };
        Assert.False(setup.TrySave(out _, out _));
        var changed = new List<string?>();
        setup.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        setup.RelayAddress = " ws://192.168.1.20:18480/v1/ws ";

        Assert.True(setup.TrySave(out var relay, out var name));
        Assert.Equal(new Uri("ws://192.168.1.20:18480/v1/ws"), relay);
        Assert.Equal("ANNA-LAPTOP", name);
        Assert.Equal(string.Empty, setup.ErrorText);
        Assert.Contains(nameof(BridgeSetupViewModel.RelayAddress), changed);
        Assert.Contains(nameof(BridgeSetupViewModel.ErrorText), changed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void T_F11_04_the_name_is_checked_first_and_must_have_1_to_64_characters(string blank)
    {
        var empty = new BridgeSetupViewModel(null, blank) { RelayAddress = "also wrong" };
        Assert.False(empty.TrySave(out _, out _));
        Assert.Equal("Enter a name of 1 to 64 characters.", empty.ErrorText);

        var tooLong = new BridgeSetupViewModel(Packaged, new string('x', 65));
        Assert.False(tooLong.TrySave(out _, out _));
        Assert.Equal("Enter a name of 1 to 64 characters.", tooLong.ErrorText);

        var emoji = new BridgeSetupViewModel(Packaged, string.Concat(Enumerable.Repeat("😀", 64)));
        Assert.True(emoji.TrySave(out _, out _));

        Assert.Equal("Set up the Bridge", empty.Title);
        Assert.Equal("Give this PC a name. The person you help sees it when you ask to connect.", empty.Intro);
        Assert.Equal("Name of this PC", empty.DeviceNameLabel);
        Assert.Equal("Relay address", empty.RelayLabel);
        Assert.Equal("The address of your relay. It starts with wss://", empty.RelayHint);
        Assert.Equal("Start the Bridge", empty.SaveText);
        Assert.Equal("Cancel", empty.CancelText);
        Assert.IsAssignableFrom<INotifyPropertyChanged>(empty);
    }
}
