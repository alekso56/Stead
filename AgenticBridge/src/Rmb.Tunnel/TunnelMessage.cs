using System.Text.Json;

namespace Rmb.Tunnel;

public abstract record TunnelMessage
{
    internal const int ProtocolVersion = 2;

    public sealed record Hello(string DeviceName) : TunnelMessage
    {
        /// <summary>Optional features the peer supports (contract M3e-C1 §1.1).</summary>
        public IReadOnlyList<string> Features { get; init; } = [];
    }

    /// <summary>The number of approvals the owner has open for this session (contract M3e-C1 §1.1).</summary>
    public sealed record Approvals(int Pending) : TunnelMessage
    {
        public const int MaxPending = 1000;
    }

    public sealed record Catalog(IReadOnlyList<string> Servers) : TunnelMessage;
    public sealed record Open(int StreamId, string Server) : TunnelMessage;
    public sealed record Mcp(int StreamId, JsonElement Message) : TunnelMessage;
    public sealed record Close(int StreamId) : TunnelMessage;

    /// <summary>A new or changed chat entry, RemoteHelp to Bridge (contract M3j-C1 §1.2).</summary>
    public sealed record Chat(ChatEntry Entry) : TunnelMessage;

    /// <summary>A piece of an MCP message over 1 MiB; TunnelPeer joins them (contract M3n-C1 §8).</summary>
    internal sealed record Part(int StreamId, int Index, bool Last, byte[] Data) : TunnelMessage;

    /// <summary>The peer has taken one part, so another can be sent (contract M3n-C1 §8).</summary>
    internal sealed record PartReceived : TunnelMessage;

    /// <summary>Reads a JSON-RPC object that arrived in parts.</summary>
    internal static Mcp ParseMcp(int streamId, ReadOnlyMemory<byte> message)
    {
        using var document = JsonDocument.Parse(message);
        return new Mcp(streamId, RequireObject(document.RootElement));
    }

    public static TunnelMessage Parse(ReadOnlyMemory<byte> payload)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        return ReadName(root, "type") switch
        {
            "hello" when root.GetProperty("protocol").GetInt32() == ProtocolVersion =>
                new Hello(ReadName(root, "deviceName")) { Features = ReadFeatures(root) },
            "approvals" => new Approvals(ReadPendingApprovals(root)),
            "catalog" => new Catalog(root.GetProperty("servers").EnumerateArray()
                .Select(server => ReadName(server, "name")).Distinct(StringComparer.Ordinal).ToArray()),
            "open" => new Open(ReadStreamId(root), ReadName(root, "server")),
            "mcp" => new Mcp(ReadStreamId(root), ReadRpcObject(root)),
            "close" => new Close(ReadStreamId(root)),
            "part" => new Part(ReadStreamId(root), root.GetProperty("index").GetInt32(), root.GetProperty("last").GetBoolean(),
                root.GetProperty("data").GetBytesFromBase64()),
            "part-received" => new PartReceived(),
            "chat" => new Chat(ChatWireEntry.Parse(root.GetProperty("entry"))),
            _ => throw new JsonException("Unrecognized tunnel message type."),
        };
    }

    private static string ReadName(JsonElement value, string property) =>
        value.GetProperty(property).GetString() is { Length: > 0 } name
            ? name : throw new JsonException($"Expected '{property}' in the tunnel message.");

    private static IReadOnlyList<string> ReadFeatures(JsonElement root)
    {
        if (!root.TryGetProperty("features", out var features))
        {
            return [];
        }

        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var feature in features.EnumerateArray())
        {
            if (feature.GetString() is not { Length: > 0 } name)
            {
                throw new JsonException("Expected a non-empty feature name in the tunnel hello.");
            }

            if (seen.Add(name))
            {
                names.Add(name);
            }
        }

        return names.Count == 0 ? [] : names.AsReadOnly();
    }

    private static int ReadPendingApprovals(JsonElement root)
    {
        var pending = root.GetProperty("pending").GetInt32();
        return pending is >= 0 and <= Approvals.MaxPending
            ? pending : throw new JsonException("The pending approval count is out of range.");
    }

    private static int ReadStreamId(JsonElement root) =>
        root.GetProperty("stream").GetInt32();

    private static JsonElement ReadRpcObject(JsonElement root) => RequireObject(root.GetProperty("message"));

    private static JsonElement RequireObject(JsonElement message) => message.ValueKind == JsonValueKind.Object
        ? message.Clone() : throw new JsonException("Expected a JSON-RPC object in the tunnel message.");
}

