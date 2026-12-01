using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Rmb.Relay;

internal sealed class RelayStore
{
    private const int CodeDigits = 8;
    private const int CodeSpace = 100_000_000;
    private const int SaltSize = 32;
    private const int WrongClaimLimit = 5;
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);

    private readonly string _dataPath;
    private readonly string _connectionString;

    public RelayStore(IConfiguration configuration)
    {
        _dataPath = configuration["RELAY_DATA_PATH"] ?? "/data";
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_dataPath, "relay.db"),
            ForeignKeys = true,
            Pooling = false,
        }.ToString();
    }

    public void Initialize()
    {
        Directory.CreateDirectory(_dataPath);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS devices (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                public_key TEXT NOT NULL,
                created INTEGER NOT NULL,
                last_seen INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS pairs (
                device_a TEXT NOT NULL REFERENCES devices(id),
                device_b TEXT NOT NULL REFERENCES devices(id),
                created INTEGER NOT NULL,
                PRIMARY KEY (device_a, device_b)
            );
            CREATE INDEX IF NOT EXISTS pairs_by_device_b ON pairs(device_b);
            CREATE TABLE IF NOT EXISTS pairing_codes (
                id INTEGER PRIMARY KEY,
                owner_id TEXT NOT NULL REFERENCES devices(id),
                salt BLOB NOT NULL,
                code_hash BLOB NOT NULL,
                expires INTEGER NOT NULL,
                wrong_claims INTEGER NOT NULL DEFAULT 0,
                used INTEGER NOT NULL DEFAULT 0
            );
            """;
        command.ExecuteNonQuery();
    }

    public void Register(DeviceIdentity device, DateTimeOffset now)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO devices (id, name, public_key, created, last_seen) VALUES ($id, $name, $key, $now, $now)
            ON CONFLICT (id) DO UPDATE SET name = excluded.name, last_seen = excluded.last_seen
            WHERE devices.public_key = excluded.public_key;
            """;
        command.Parameters.AddWithValue("$id", device.DeviceId);
        command.Parameters.AddWithValue("$name", device.DeviceName);
        command.Parameters.AddWithValue("$key", device.PublicKey);
        command.Parameters.AddWithValue("$now", now.UtcTicks);
        if (command.ExecuteNonQuery() == 0)
        {
            throw new InvalidOperationException("The device ID is already registered with a different key.");
        }
    }

    public void RecordLastSeen(string deviceId, DateTimeOffset now)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE devices SET last_seen = $now WHERE id = $id;";
        command.Parameters.AddWithValue("$now", now.UtcTicks);
        command.Parameters.AddWithValue("$id", deviceId);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<string> GetPeers(string deviceId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT device_b FROM pairs WHERE device_a = $id
            UNION ALL
            SELECT device_a FROM pairs WHERE device_b = $id AND device_a <> $id;
            """;
        command.Parameters.AddWithValue("$id", deviceId);
        using var reader = command.ExecuteReader();
        var peers = new List<string>();
        while (reader.Read())
        {
            peers.Add(reader.GetString(0));
        }

        return peers;
    }

    public bool ArePaired(string deviceId, string peerId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM pairs WHERE device_a = $a AND device_b = $b;";
        BindPair(command, deviceId, peerId);
        return command.ExecuteScalar() is not null;
    }

    public void RecordPair(string deviceId, string peerId, DateTimeOffset now)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO pairs (device_a, device_b, created) VALUES ($a, $b, $now)
            ON CONFLICT (device_a, device_b) DO NOTHING;
            """;
        BindPair(command, deviceId, peerId);
        command.Parameters.AddWithValue("$now", now.UtcTicks);
        command.ExecuteNonQuery();
    }

    public void DeletePair(string deviceId, string peerId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM pairs WHERE device_a = $a AND device_b = $b;";
        BindPair(command, deviceId, peerId);
        command.ExecuteNonQuery();
    }

    public (string Code, DateTimeOffset ExpiresAt) CreateCode(string ownerId, DateTimeOffset now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        string code;
        do
        {
            code = RandomNumberGenerator.GetInt32(CodeSpace).ToString("D8", CultureInfo.InvariantCulture);
        }
        while (FindCode(transaction, code) is not null);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var expiresAt = now + CodeLifetime;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO pairing_codes (owner_id, salt, code_hash, expires) VALUES ($owner, $salt, $hash, $expires);
            """;
        command.Parameters.AddWithValue("$owner", ownerId);
        command.Parameters.AddWithValue("$salt", salt);
        command.Parameters.AddWithValue("$hash", HashCode(salt, code));
        command.Parameters.AddWithValue("$expires", expiresAt.UtcTicks);
        command.ExecuteNonQuery();
        transaction.Commit();
        return (code, expiresAt);
    }

    public (DeviceIdentity? Owner, string? RefusalReason) ClaimCode(
        string? code, DateTimeOffset now, Func<string, bool> isOwnerOnline)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var match = code is { Length: CodeDigits } && code.AsSpan().IndexOfAnyExceptInRange('0', '9') < 0
            ? FindCode(transaction, code)
            : null;

        if (match is null)
        {
            CountWrongClaim(transaction, now);
            transaction.Commit();
            return (null, "unknown");
        }

        if (match.Used)
        {
            return (null, "used");
        }

        if (match.WrongClaims >= WrongClaimLimit)
        {
            return (null, "invalidated");
        }

        if (match.Expires <= now.UtcTicks)
        {
            return (null, "expired");
        }

        if (!isOwnerOnline(match.OwnerId))
        {
            return (null, "owner_offline");
        }

        var owner = ReadDevice(transaction, match.OwnerId);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE pairing_codes SET used = 1 WHERE id = $id;";
        command.Parameters.AddWithValue("$id", match.Id);
        command.ExecuteNonQuery();
        transaction.Commit();
        return (owner, null);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void BindPair(SqliteCommand command, string deviceId, string peerId)
    {
        var (first, second) = DevicePair.Between(deviceId, peerId);
        command.Parameters.AddWithValue("$a", first);
        command.Parameters.AddWithValue("$b", second);
    }

    private static CodeMatch? FindCode(SqliteTransaction transaction, string code)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id, owner_id, salt, code_hash, expires, wrong_claims, used FROM pairing_codes;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var hash = HashCode(reader.GetFieldValue<byte[]>(2), code);
            if (CryptographicOperations.FixedTimeEquals(hash, reader.GetFieldValue<byte[]>(3)))
            {
                return new CodeMatch(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(4), reader.GetInt32(5), reader.GetBoolean(6));
            }
        }

        return null;
    }

    private static byte[] HashCode(ReadOnlySpan<byte> salt, string code)
    {
        Span<byte> saltedCode = stackalloc byte[SaltSize + CodeDigits];
        salt.CopyTo(saltedCode);
        Encoding.ASCII.GetBytes(code, saltedCode[SaltSize..]);
        return SHA256.HashData(saltedCode);
    }

    private static void CountWrongClaim(SqliteTransaction transaction, DateTimeOffset now)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE pairing_codes SET wrong_claims = wrong_claims + 1
            WHERE expires > $now AND used = 0 AND wrong_claims < $limit;
            """;
        command.Parameters.AddWithValue("$now", now.UtcTicks);
        command.Parameters.AddWithValue("$limit", WrongClaimLimit);
        command.ExecuteNonQuery();
    }

    private static DeviceIdentity ReadDevice(SqliteTransaction transaction, string id)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id, name, public_key FROM devices WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException("The owner of the pairing code is missing.");
        }

        return new DeviceIdentity(reader.GetString(0), reader.GetString(1), reader.GetString(2));
    }

    private sealed record CodeMatch(long Id, string OwnerId, long Expires, int WrongClaims, bool Used);
}
