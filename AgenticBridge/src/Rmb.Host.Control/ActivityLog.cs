using System.Buffers.Text;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rmb.Images;

namespace Rmb.Host.Control;

/// <summary>One logged call (M2b-C1 §1.3).</summary>
public sealed record ActivityEntry(
    DateTimeOffset Time, string DeviceId, string DeviceName, string Server, string Tool,
    string Arguments, string Decision, string DecidedBy, string Result, long DurationMs);

/// <summary>The Host's activity log in SQLite (M2b-C1 §1.3).</summary>
public sealed class ActivityLog : IDisposable
{
    private const int MaxStoredArguments = 500;
    private const string NotAnImage = "not an image";
    private const string CsvHeader = "time,deviceId,deviceName,server,tool,arguments,decision,decidedBy,result,durationMs";
    private static readonly JsonSerializerOptions LogJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private readonly object _lock = new();
    private readonly HashSet<string> _knownSecrets = new(StringComparer.Ordinal);
    private readonly SqliteConnection _connection;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _retention;
    private bool _disposed;

    public ActivityLog(string databasePath, TimeProvider clock, TimeSpan retention)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfLessThan(retention, TimeSpan.Zero);

        _clock = clock;
        _retention = retention;
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false,
        }.ToString());

        try
        {
            _connection.Open();
            using var command = _connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS activity (
                    id INTEGER PRIMARY KEY,
                    utc_ticks INTEGER NOT NULL,
                    offset_minutes INTEGER NOT NULL,
                    device_id TEXT NOT NULL,
                    device_name TEXT NOT NULL,
                    server TEXT NOT NULL,
                    tool TEXT NOT NULL,
                    arguments TEXT NOT NULL,
                    decision TEXT NOT NULL,
                    decided_by TEXT NOT NULL,
                    result TEXT NOT NULL,
                    duration_ms INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS activity_by_time ON activity(utc_ticks);
                CREATE TABLE IF NOT EXISTS chat (
                    id TEXT NOT NULL PRIMARY KEY,
                    utc_ticks INTEGER NOT NULL,
                    offset_minutes INTEGER NOT NULL,
                    device_id TEXT NOT NULL,
                    device_name TEXT NOT NULL,
                    sender TEXT NOT NULL,
                    kind TEXT NOT NULL,
                    text TEXT NOT NULL,
                    state TEXT NOT NULL,
                    choices TEXT NOT NULL,
                    question_id TEXT
                );
                CREATE INDEX IF NOT EXISTS chat_by_device_time ON chat(device_id, utc_ticks);
                """;
            command.ExecuteNonQuery();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    internal static string SerializeArguments<T>(T arguments) => JsonSerializer.Serialize(arguments, LogJsonOptions);

    internal static string ToolArguments(string server, IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null)
        {
            return "{}";
        }

        if (server != "servers" || !arguments.TryGetValue("environment", out var environment))
        {
            return SerializeArguments(arguments);
        }

        var safe = new Dictionary<string, JsonElement>(arguments, StringComparer.Ordinal)
        {
            ["environment"] = environment.ValueKind == JsonValueKind.Object
                ? JsonSerializer.SerializeToElement(environment.EnumerateObject().Select(value => value.Name)
                    .Distinct(StringComparer.Ordinal).ToDictionary(name => name, _ => "***", StringComparer.Ordinal))
                : JsonSerializer.SerializeToElement("***"),
        };
        return SerializeArguments(safe);
    }

    /// <summary>
    /// The arguments the owner sees and Activity records: an image being sent is described, never included (M3n-C1 §5.7).
    /// </summary>
    internal static IDictionary<string, JsonElement>? ShownArguments(string server, string tool,
        IDictionary<string, JsonElement>? arguments)
    {
        if (server != "files" || tool != "send_image" || arguments is null)
        {
            return arguments;
        }

        // Only these are kept, so data sent under any other name is left out too.
        var shown = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (arguments.TryGetValue("path", out var path) && path.ValueKind == JsonValueKind.String)
        {
            shown["path"] = path;
        }

        shown["image"] = JsonSerializer.SerializeToElement(
            arguments.TryGetValue("data", out var data) ? DescribeImage(data) : NotAnImage);
        if (arguments.TryGetValue("replace", out var replace) && replace.ValueKind == JsonValueKind.True)
        {
            shown["replace"] = replace;
        }

        return shown;
    }

    // Reads only the start of the data: enough for the signature, however large the image is.
    private static string DescribeImage(JsonElement data)
    {
        const int signatureCharacters = 32;
        if (data.ValueKind != JsonValueKind.String || data.GetString() is not { } text || !Base64.IsValid(text, out var length))
        {
            return NotAnImage;
        }

        var start = string.Concat(text.Where(character => !char.IsWhiteSpace(character)).Take(signatureCharacters));
        return ImageFile.Detect(Convert.FromBase64String(start)) is { } kind ? ImageFile.Describe(kind, length) : NotAnImage;
    }

    public void Record(ActivityEntry entry)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var arguments = Redactor.Redact(RedactServerEnvironment(entry), _knownSecrets);
            // The general redactor also recognizes names such as TOKEN. Keep the server
            // environment's fixed placeholder after that pass, including for short values.
            if (entry.Server == "servers")
            {
                arguments = RedactServerEnvironment(entry with { Arguments = arguments });
            }

            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO activity (
                    utc_ticks, offset_minutes, device_id, device_name, server, tool, arguments,
                    decision, decided_by, result, duration_ms
                ) VALUES (
                    $time, $offset, $deviceId, $deviceName, $server, $tool, $arguments,
                    $decision, $decidedBy, $result, $durationMs
                );
                """;
            command.Parameters.AddWithValue("$time", entry.Time.UtcTicks);
            command.Parameters.AddWithValue("$offset", (int)entry.Time.Offset.TotalMinutes);
            command.Parameters.AddWithValue("$deviceId", entry.DeviceId);
            command.Parameters.AddWithValue("$deviceName", entry.DeviceName);
            command.Parameters.AddWithValue("$server", entry.Server);
            command.Parameters.AddWithValue("$tool", entry.Tool);
            command.Parameters.AddWithValue("$arguments", arguments[..Math.Min(arguments.Length, MaxStoredArguments)]);
            command.Parameters.AddWithValue("$decision", entry.Decision);
            command.Parameters.AddWithValue("$decidedBy", entry.DecidedBy);
            command.Parameters.AddWithValue("$result", entry.Result);
            command.Parameters.AddWithValue("$durationMs", entry.DurationMs);
            command.ExecuteNonQuery();
        }
    }

    private static string RedactServerEnvironment(ActivityEntry entry)
    {
        if (entry.Server != "servers" || !entry.Arguments.TrimStart().StartsWith('{'))
        {
            return entry.Arguments;
        }

        try
        {
            return ToolArguments(entry.Server, JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(entry.Arguments));
        }
        catch (JsonException)
        {
            // Unparseable server arguments cannot be proven free of environment values.
            return "[invalid server arguments]";
        }
    }

    public void AddSecrets(IEnumerable<string> secrets)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach (var secret in secrets)
            {
                if (secret.Length >= Redactor.MinimumSecretLength)
                {
                    _knownSecrets.Add(secret);
                    // Cover both JSON encodings accepted by Record, including the gate's relaxed encoding.
                    _knownSecrets.Add(JsonSerializer.Serialize(secret)[1..^1]);
                    _knownSecrets.Add(JsonSerializer.Serialize(secret, LogJsonOptions)[1..^1]);
                }
            }
        }
    }

    public IReadOnlyList<ActivityEntry> ReadAll()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT utc_ticks, offset_minutes, device_id, device_name, server, tool, arguments,
                       decision, decided_by, result, duration_ms
                FROM activity
                ORDER BY utc_ticks, id;
                """;
            using var reader = command.ExecuteReader();
            var entries = new List<ActivityEntry>();
            while (reader.Read())
            {
                var time = new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero)
                    .ToOffset(TimeSpan.FromMinutes(reader.GetInt32(1)));
                entries.Add(new ActivityEntry(time, reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
                    reader.GetString(8), reader.GetString(9), reader.GetInt64(10)));
            }

            return entries;
        }
    }

    public int ExportCsv(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        IReadOnlyList<ActivityEntry> entries;
        IReadOnlyList<ChatRecord> ownerChat;
        lock (_lock)
        {
            entries = ReadAll();
            ownerChat = ReadChatRecords(ownerOnly: true, deviceId: null);
        }

        writer.Write(CsvHeader);
        writer.Write("\r\n");
        foreach (var entry in entries.Concat(ownerChat.Select(record => new ActivityEntry(record.Time,
            record.DeviceId, record.DeviceName, "chat", record.Kind == "answer" ? "owner_answer" : "owner_message",
            record.Text, record.State, "owner", string.Empty, 0))))
        {
            writer.Write(string.Join(',', CsvField(entry.Time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
                CsvField(entry.DeviceId), CsvField(entry.DeviceName), CsvField(entry.Server), CsvField(entry.Tool),
                CsvField(entry.Arguments), CsvField(entry.Decision), CsvField(entry.DecidedBy), CsvField(entry.Result),
                entry.DurationMs.ToString(CultureInfo.InvariantCulture)));
            writer.Write("\r\n");
        }

        return entries.Count + ownerChat.Count;
    }

    /// <summary>Inserts a chat record, or replaces the one with the same Id (M3j-C1 §5).</summary>
    public void RecordChat(ChatRecord record)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = _connection.CreateCommand();
            // An in-place update retains both the original timestamp and the insertion order for ties.
            command.CommandText = """
                INSERT INTO chat (id, utc_ticks, offset_minutes, device_id, device_name, sender, kind, text, state, choices, question_id)
                VALUES ($id, $time, $offset, $deviceId, $deviceName, $sender, $kind, $text, $state, $choices, $questionId)
                ON CONFLICT(id) DO UPDATE SET device_id = excluded.device_id, device_name = excluded.device_name,
                    sender = excluded.sender, kind = excluded.kind, text = excluded.text, state = excluded.state,
                    choices = excluded.choices, question_id = excluded.question_id;
                """;
            command.Parameters.AddWithValue("$id", record.Id);
            command.Parameters.AddWithValue("$time", record.Time.UtcTicks);
            command.Parameters.AddWithValue("$offset", (int)record.Time.Offset.TotalMinutes);
            command.Parameters.AddWithValue("$deviceId", record.DeviceId);
            command.Parameters.AddWithValue("$deviceName", record.DeviceName);
            command.Parameters.AddWithValue("$sender", record.From);
            command.Parameters.AddWithValue("$kind", record.Kind);
            command.Parameters.AddWithValue("$text", Redactor.Redact(record.Text, _knownSecrets));
            command.Parameters.AddWithValue("$state", record.State);
            command.Parameters.AddWithValue("$choices",
                SerializeArguments(record.Choices.Select(choice => Redactor.Redact(choice, _knownSecrets))));
            command.Parameters.AddWithValue("$questionId", (object?)record.QuestionId ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>A device's chat records, oldest first (M3j-C1 §5).</summary>
    public IReadOnlyList<ChatRecord> ReadChat(string deviceId)
    {
        lock (_lock)
        {
            return ReadChatRecords(ownerOnly: false, deviceId);
        }
    }

    private IReadOnlyList<ChatRecord> ReadChatRecords(bool ownerOnly, string? deviceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT id, utc_ticks, offset_minutes, device_id, device_name, sender, kind, text, state, choices, question_id
            FROM chat
            """
            + (ownerOnly ? " WHERE sender = 'owner'" : " WHERE device_id = $deviceId")
            + " ORDER BY utc_ticks, rowid;";
        if (!ownerOnly)
        {
            command.Parameters.AddWithValue("$deviceId", deviceId!);
        }

        using var reader = command.ExecuteReader();
        var records = new List<ChatRecord>();
        while (reader.Read())
        {
            var time = new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero)
                .ToOffset(TimeSpan.FromMinutes(reader.GetInt32(2)));
            records.Add(new ChatRecord(reader.GetString(0), time, reader.GetString(3), reader.GetString(4),
                reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetString(8),
                JsonSerializer.Deserialize<string[]>(reader.GetString(9))!,
                reader.IsDBNull(10) ? null : reader.GetString(10)));
        }

        return records;
    }

    public int DeleteExpired()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = _connection.CreateCommand();
            using var transaction = _connection.BeginTransaction();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM activity WHERE utc_ticks < $cutoff; DELETE FROM chat WHERE utc_ticks < $cutoff;";
            command.Parameters.AddWithValue("$cutoff", _clock.GetUtcNow().UtcTicks - _retention.Ticks);
            var deleted = command.ExecuteNonQuery();
            transaction.Commit();
            return deleted;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _connection.Dispose();
            _knownSecrets.Clear();
            _disposed = true;
        }
    }

    private static string CsvField(string value) => value.AsSpan().IndexOfAny(",\"\r\n") >= 0
        ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
        : value;
}
