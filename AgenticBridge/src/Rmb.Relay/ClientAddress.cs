using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Primitives;

namespace Rmb.Relay;

/// <summary>Where the relay takes the client address from behind a proxy. Contract M3d-C1 §1.1.</summary>
public sealed class ClientAddressOptions
{
    private ClientAddressOptions(string? headerName, IReadOnlyList<IPNetwork> trustedProxies)
    {
        HeaderName = headerName;
        TrustedProxies = trustedProxies;
    }

    /// <summary>The feature turned off: the connection's own address is always used.</summary>
    public static ClientAddressOptions Off { get; } = new(null, []);

    /// <summary>The header carrying the client address, or null when the feature is off.</summary>
    public string? HeaderName { get; }

    /// <summary>Networks whose connections may set the client address; empty when the feature is off.</summary>
    public IReadOnlyList<IPNetwork> TrustedProxies { get; }

    /// <summary>Reads RELAY_CLIENT_ADDRESS_HEADER and RELAY_TRUSTED_PROXIES; throws InvalidOperationException on bad settings.</summary>
    public static ClientAddressOptions Read(IConfiguration configuration)
    {
        var headerName = configuration["RELAY_CLIENT_ADDRESS_HEADER"]?.Trim();
        if (string.IsNullOrEmpty(headerName))
        {
            return Off;
        }

        // RFC 9110 §5.6.2 allows these punctuation characters in addition to ASCII letters and digits.
        if (!headerName.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c)))
        {
            throw new InvalidOperationException("RELAY_CLIENT_ADDRESS_HEADER is not a valid header name.");
        }

        var networks = configuration["RELAY_TRUSTED_PROXIES"];
        if (string.IsNullOrWhiteSpace(networks))
        {
            throw new InvalidOperationException("RELAY_TRUSTED_PROXIES must list the proxy networks when RELAY_CLIENT_ADDRESS_HEADER is set.");
        }

        var entries = networks.Split(',', StringSplitOptions.TrimEntries);
        var trustedProxies = new IPNetwork[entries.Length];
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (!IPNetwork.TryParse(entry, out trustedProxies[i]))
            {
                throw new InvalidOperationException($"RELAY_TRUSTED_PROXIES has an invalid network: {entry}.");
            }
        }

        return new ClientAddressOptions(headerName, Array.AsReadOnly(trustedProxies));
    }
}

/// <summary>The address the pairing claim limit counts. Contract M3d-C1 §1.2.</summary>
public static class ClientAddress
{
    public static string Resolve(IPAddress? peer, StringValues headerValues, ClientAddressOptions options)
    {
        if (peer is null)
        {
            return string.Empty;
        }

        var normalizedPeer = Normalize(peer);
        if (options.HeaderName is null || headerValues.Count != 1 ||
            !options.TrustedProxies.Any(network => network.Contains(normalizedPeer)))
        {
            return normalizedPeer.ToString();
        }

        var value = headerValues[0].AsSpan().Trim();
        if (value.IndexOfAny(",[]%") >= 0 || !IPAddress.TryParse(value, out var address) ||
            (address.AddressFamily == AddressFamily.InterNetwork && !value.SequenceEqual(address.ToString())))
        {
            return normalizedPeer.ToString();
        }

        return Normalize(address).ToString();
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
