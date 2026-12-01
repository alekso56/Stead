using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rmb.RelayClient;

namespace Rmb.Bridge.App;

internal sealed record HttpEndpointSettings(int Port, byte[] TokenHash)
{
    [JsonIgnore]
    public string LoopbackHost => $"127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}";

    public static HttpEndpointSettings? Read(string directory)
    {
        HttpEndpointSettings settings;
        try
        {
            settings = DeviceStorage.Read<HttpEndpointSettings>(PathIn(directory));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        if (!IsValidPort(settings.Port) || settings.TokenHash is not { Length: SHA256.HashSizeInBytes })
        {
            throw new JsonException("The HTTP endpoint settings require a port and a SHA-256 token hash.");
        }

        return settings;
    }

    public static (HttpEndpointSettings Settings, string Token) Enable(string directory, int? port)
    {
        Directory.CreateDirectory(directory);
        var (settings, token) = Create(directory, port);
        settings.Save(directory);
        return (settings, token);
    }

    internal static (HttpEndpointSettings Settings, string Token) Create(string directory, int? port)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var settings = new HttpEndpointSettings(port ?? Read(directory)?.Port ?? FindFreePort(), HashToken(token));
        return (settings, token);
    }

    internal void Save(string directory) => DeviceStorage.Write(PathIn(directory), this);

    public static void Disable(string directory)
    {
        try
        {
            File.Delete(PathIn(directory));
        }
        catch (DirectoryNotFoundException)
        {
            // A data directory that has never been created has no endpoint to disable.
        }
    }

    public static int ParsePort(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && IsValidPort(port)
            ? port
            : throw new ArgumentException("--port must be between 1 and 65535.");

    public bool MatchesToken(string token) => CryptographicOperations.FixedTimeEquals(TokenHash, HashToken(token));

    private static bool IsValidPort(int port) => port is > IPEndPoint.MinPort and <= IPEndPoint.MaxPort;

    private static string PathIn(string directory) => Path.Combine(directory, "http.json");

    private static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static int FindFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
