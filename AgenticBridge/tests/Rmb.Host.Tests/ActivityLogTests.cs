using System.Text;
using Microsoft.Extensions.Time.Testing;
using Rmb.Host.Control;

namespace Rmb.Host.Tests;

/// <summary>S6: the activity log, redaction, retention and CSV export. Contract M2b-C1 §1.3–§1.4.</summary>
public sealed class ActivityLogTests : IDisposable
{
    private const string KnownSecret = "Corr3ct-Horse-Battery";

    // Planted secrets of every kind §1.4 names; none may survive redaction.
    private static readonly (string Text, string Secret)[] Planted =
    [
        ("token ghp_PlantedTokenValue0123456789abcdefABCD here", "PlantedTokenValue0123456789abcdefABCD"),
        ("key sk-plantedOpenAiStyle0123456789abc", "plantedOpenAiStyle0123456789abc"),
        ("connect password=Hunter2-Planted! now", "Hunter2-Planted!"),
        ("""{"token":"tok-1234-planted","path":"C:\\x"}""", "tok-1234-planted"),
        ("Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.plantedpayload", "plantedpayload"),
        ("aws AKIAPLANTED0123456789 key", "AKIAPLANTED0123456789"),
        ("hash 9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08 end", "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08"),
        ("blob QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVphYmNkZWZnaGlqa2xtbm9w end", "QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVphYmNkZWZnaGlqa2xtbm9w"),
        ($"known {KnownSecret} value", KnownSecret),
        // Regression (M2b-C2): JSON-escaped quotes glue the name to a word character (\u0027password=...).
        ("""{"command":"$p = \u0027password=Hunter2-Escaped\u0027"}""", "Hunter2-Escaped"),
        ("""{"command":"x=1;token=tok-glued-9f2"}""", "tok-glued-9f2"),
    ];

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
    private readonly string _workspace = Directory.CreateTempSubdirectory("rmb-log-").FullName;

    private string DatabasePath => Path.Combine(_workspace, "activity.db");

    [Fact]
    public void T_S6_02_the_redactor_removes_every_planted_secret_and_keeps_ordinary_text()
    {
        foreach (var (text, secret) in Planted)
        {
            var redacted = Redactor.Redact(text, [KnownSecret]);

            Assert.DoesNotContain(secret, redacted);
            Assert.Contains("[redacted]", redacted);
        }

        const string Ordinary = """{"path":"C:\\Users\\Per\\Documents\\report.txt","command":"Get-ChildItem -Recurse"}""";
        Assert.Equal(Ordinary, Redactor.Redact(Ordinary, [KnownSecret]));
    }

    [Fact]
    public void T_S6_02_secrets_are_redacted_before_they_reach_the_database_file()
    {
        using (var log = new ActivityLog(DatabasePath, _clock, TimeSpan.FromDays(90)))
        {
            log.AddSecrets([KnownSecret]);
            foreach (var (text, _) in Planted)
            {
                log.Record(Entry(text));
            }

            Assert.All(log.ReadAll(), entry => Assert.DoesNotContain(Planted, planted => entry.Arguments.Contains(planted.Secret)));
        }

        foreach (var file in Directory.EnumerateFiles(_workspace))
        {
            var bytes = ReadShared(file);
            foreach (var (_, secret) in Planted)
            {
                Assert.False(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)) >= 0, $"{file} contains {secret}");
                Assert.False(bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(secret)) >= 0, $"{file} contains {secret} in UTF-16");
            }
        }
    }

    [Fact]
    public void T_S6_03_arguments_are_cut_to_500_characters()
    {
        using var log = new ActivityLog(DatabasePath, _clock, TimeSpan.FromDays(90));
        var longArguments = string.Concat(Enumerable.Repeat("word ", 400));

        log.Record(Entry(longArguments));

        var stored = Assert.Single(log.ReadAll()).Arguments;
        Assert.True(stored.Length <= 500, $"{stored.Length} characters stored");
        Assert.StartsWith("word word", stored);
    }

    [Fact]
    public void T_S6_04_entries_older_than_the_retention_are_deleted()
    {
        using var log = new ActivityLog(DatabasePath, _clock, TimeSpan.FromDays(90));
        log.Record(Entry("old") with { Time = _clock.GetUtcNow() });
        _clock.Advance(TimeSpan.FromDays(89));
        log.Record(Entry("recent") with { Time = _clock.GetUtcNow() });
        _clock.Advance(TimeSpan.FromDays(2));

        var deleted = log.DeleteExpired();

        Assert.Equal(1, deleted);
        Assert.Equal("recent", Assert.Single(log.ReadAll()).Arguments);
    }

    [Fact]
    public void T_S6_05_the_log_exports_to_csv_with_quoting_and_survives_reopening()
    {
        using (var log = new ActivityLog(DatabasePath, _clock, TimeSpan.FromDays(90)))
        {
            log.Record(Entry("plain"));
            log.Record(Entry("a, \"b\"\nc"));
        }

        using var reopened = new ActivityLog(DatabasePath, _clock, TimeSpan.FromDays(90));
        using var writer = new StringWriter();
        var rows = reopened.ExportCsv(writer);
        var csv = writer.ToString();

        Assert.Equal(2, rows);
        Assert.Equal(2, reopened.ReadAll().Count);
        Assert.StartsWith("time,deviceId,deviceName,server,tool,arguments,decision,decidedBy,result,durationMs", csv);
        Assert.Contains("\"a, \"\"b\"\"\nc\"", csv.Replace("\r\n", "\n"));
        Assert.Contains("2026-11-24T12:00:00", csv);
        Assert.Contains("Anna's laptop", csv);
        Assert.Contains("files,read_file", csv);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may still hold the file briefly; the OS cleans the temp folder later.
        }
    }

    private ActivityEntry Entry(string arguments) =>
        new(_clock.GetUtcNow(), "0123456789abcdef0123456789abcdef", "Anna's laptop", "files", "read_file", arguments, "allowed", "policy", "ok", 12);

    private static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
