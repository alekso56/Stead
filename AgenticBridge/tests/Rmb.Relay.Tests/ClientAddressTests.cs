using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace Rmb.Relay.Tests;

/// <summary>S11 behind a proxy: the client address for the claim limit. Contract M3d-C1 §1.</summary>
public sealed class ClientAddressTests
{
    private const string Header = "CF-Connecting-IP";
    private const string ProxyNetwork = "172.30.218.0/28";

    private static readonly IPAddress Proxy = IPAddress.Parse("172.30.218.3");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ClientAddressOptions Options(string? header = Header, string? proxies = ProxyNetwork)
    {
        var values = new Dictionary<string, string?>();
        if (header is not null)
        {
            values["RELAY_CLIENT_ADDRESS_HEADER"] = header;
        }

        if (proxies is not null)
        {
            values["RELAY_TRUSTED_PROXIES"] = proxies;
        }

        return ClientAddressOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void T_S11_10_with_the_header_setting_off_the_header_is_ignored(string? header)
    {
        var options = Options(header, proxies: null);

        Assert.Null(options.HeaderName);
        Assert.Empty(options.TrustedProxies);
        Assert.Equal("172.30.218.3", ClientAddress.Resolve(Proxy, new StringValues("203.0.113.5"), options));
        Assert.Equal("172.30.218.3", ClientAddress.Resolve(Proxy, new StringValues("203.0.113.5"), ClientAddressOptions.Off));
    }

    [Fact]
    public void T_S11_10_off_still_normalizes_an_IPv4_mapped_peer()
    {
        Assert.Equal("192.0.2.7", ClientAddress.Resolve(IPAddress.Parse("::ffff:192.0.2.7"), StringValues.Empty, ClientAddressOptions.Off));
    }

    [Theory]
    [InlineData("172.30.218.3", "203.0.113.5", "203.0.113.5")]
    [InlineData("::ffff:172.30.218.3", "203.0.113.5", "203.0.113.5")]
    [InlineData("172.30.218.3", " 203.0.113.5 ", "203.0.113.5")]
    [InlineData("172.30.218.3", "2001:db8::17", "2001:db8::17")]
    [InlineData("172.30.218.3", "2001:DB8:0:0:0:0:0:17", "2001:db8::17")]
    [InlineData("172.30.218.3", "::ffff:198.51.100.9", "198.51.100.9")]
    [InlineData("fd00:1::5", "203.0.113.5", "203.0.113.5")]
    public void T_S11_11_a_trusted_peer_passes_on_the_header_address(string peer, string header, string expected)
    {
        var options = Options(proxies: ProxyNetwork + ", fd00:1::/64");

        Assert.Equal(expected, ClientAddress.Resolve(IPAddress.Parse(peer), new StringValues(header), options));
    }

    [Fact]
    public void T_S11_11_options_expose_the_header_and_networks()
    {
        var options = Options(proxies: " 172.30.218.0/28 , fd00:1::/64 ");

        Assert.Equal(Header, options.HeaderName);
        Assert.Equal([IPNetwork.Parse("172.30.218.0/28"), IPNetwork.Parse("fd00:1::/64")], options.TrustedProxies);
    }

    [Theory]
    [InlineData("172.30.218.16")]
    [InlineData("192.168.0.50")]
    [InlineData("203.0.113.9")]
    [InlineData("::ffff:10.0.0.1")]
    public void T_S11_12_an_untrusted_peer_cannot_choose_its_address(string peer)
    {
        var expected = IPAddress.Parse(peer) is { IsIPv4MappedToIPv6: true } mapped ? mapped.MapToIPv4().ToString() : peer;

        Assert.Equal(expected, ClientAddress.Resolve(IPAddress.Parse(peer), new StringValues("203.0.113.5"), Options()));
    }

    [Fact]
    public void T_S11_12_a_missing_peer_gives_an_empty_address()
    {
        Assert.Equal(string.Empty, ClientAddress.Resolve(null, new StringValues("203.0.113.5"), Options()));
        Assert.Equal(string.Empty, ClientAddress.Resolve(null, StringValues.Empty, ClientAddressOptions.Off));
    }

    public static TheoryData<string[]> BadHeaders => new()
    {
        Array.Empty<string>(),
        new[] { "" },
        new[] { "   " },
        new[] { "203.0.113.5", "203.0.113.6" },
        new[] { "203.0.113.5, 203.0.113.6" },
        new[] { "203.0.113.5:443" },
        new[] { "[2001:db8::17]:443" },
        new[] { "fe80::1%eth0" },
        new[] { "not-an-address" },
        new[] { "203.0.113" },
        new[] { "unknown" },
    };

    [Theory]
    [MemberData(nameof(BadHeaders))]
    public void T_S11_13_a_bad_header_from_a_trusted_peer_falls_back_to_the_peer(string[] header)
    {
        Assert.Equal("172.30.218.3", ClientAddress.Resolve(Proxy, new StringValues(header), Options()));
    }

    [Theory]
    [InlineData(null, "RELAY_TRUSTED_PROXIES must list the proxy networks when RELAY_CLIENT_ADDRESS_HEADER is set.")]
    [InlineData("", "RELAY_TRUSTED_PROXIES must list the proxy networks when RELAY_CLIENT_ADDRESS_HEADER is set.")]
    [InlineData(" ", "RELAY_TRUSTED_PROXIES must list the proxy networks when RELAY_CLIENT_ADDRESS_HEADER is set.")]
    [InlineData("172.30.218.0/33", "RELAY_TRUSTED_PROXIES has an invalid network: 172.30.218.0/33.")]
    [InlineData("172.30.218.0", "RELAY_TRUSTED_PROXIES has an invalid network: 172.30.218.0.")]
    [InlineData("abc/8", "RELAY_TRUSTED_PROXIES has an invalid network: abc/8.")]
    [InlineData("172.30.218.0/28,,10.0.0.0/8", "RELAY_TRUSTED_PROXIES has an invalid network: .")]
    [InlineData("172.30.218.0/28, fd00::/129", "RELAY_TRUSTED_PROXIES has an invalid network: fd00::/129.")]
    public void T_S11_14_bad_proxy_settings_stop_the_relay(string? proxies, string message)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Options(proxies: proxies));
        Assert.Equal(message, failure.Message);
    }

    [Theory]
    [InlineData("CF Connecting IP")]
    [InlineData("CF-Connecting-IP:")]
    [InlineData("X-Clienté")]
    public void T_S11_14_a_bad_header_name_stops_the_relay(string header)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Options(header));
        Assert.Equal("RELAY_CLIENT_ADDRESS_HEADER is not a valid header name.", failure.Message);
    }

    [Fact]
    public async Task T_S11_14_the_relay_does_not_start_with_bad_proxy_settings()
    {
        await using var relay = new RelayHost(settings: new Dictionary<string, string> { ["RELAY_CLIENT_ADDRESS_HEADER"] = Header });

        var failure = Record.Exception(() => relay.CreateClient());

        Assert.NotNull(failure);
        Assert.Contains("RELAY_TRUSTED_PROXIES must list the proxy networks", AllMessages(failure));
    }

    [Fact]
    public async Task T_S11_15_the_claim_limit_counts_each_client_behind_a_trusted_proxy()
    {
        var settings = new Dictionary<string, string>
        {
            ["RELAY_CLAIM_LIMIT_PER_HOUR"] = "3",
            ["RELAY_CLIENT_ADDRESS_HEADER"] = Header,
            ["RELAY_TRUSTED_PROXIES"] = ProxyNetwork,
        };
        await using var relay = new RelayHost(settings: settings, peer: Proxy);
        await using var first = await RawDevice.ConnectAsync(relay, "First", Ct, new Dictionary<string, string> { [Header] = "203.0.113.5" });
        await using var second = await RawDevice.ConnectAsync(relay, "Second", Ct, new Dictionary<string, string> { [Header] = "203.0.113.6" });

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.Equal("unknown", (await first.ClaimAsync("00000000", Ct))["reason"]!.GetValue<string>());
        }

        Assert.Equal("rate_limited", (await first.ClaimAsync("00000000", Ct))["reason"]!.GetValue<string>());
        Assert.Equal("unknown", (await second.ClaimAsync("00000000", Ct))["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T_S11_15_without_the_setting_all_clients_behind_the_proxy_share_one_limit()
    {
        await using var relay = new RelayHost(settings: new Dictionary<string, string> { ["RELAY_CLAIM_LIMIT_PER_HOUR"] = "3" }, peer: Proxy);
        await using var first = await RawDevice.ConnectAsync(relay, "First", Ct, new Dictionary<string, string> { [Header] = "203.0.113.5" });
        await using var second = await RawDevice.ConnectAsync(relay, "Second", Ct, new Dictionary<string, string> { [Header] = "203.0.113.6" });

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.Equal("unknown", (await first.ClaimAsync("00000000", Ct))["reason"]!.GetValue<string>());
        }

        Assert.Equal("rate_limited", (await second.ClaimAsync("00000000", Ct))["reason"]!.GetValue<string>());
    }

    private static string AllMessages(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
            if (current is AggregateException aggregate)
            {
                messages.AddRange(aggregate.InnerExceptions.Select(inner => inner.Message));
            }
        }

        return string.Join(" | ", messages);
    }
}
