using Microsoft.Extensions.Time.Testing;
using Rmb.Host.Control;

namespace Rmb.Host.Tests;

/// <summary>FS §3.8 records and S6, H23: chat in the activity database. Contract M3j-C1 §5.</summary>
public sealed class ChatStoreTests : IDisposable
{
    private const string KnownSecret = "Corr3ct-Horse-Battery";
    private static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    private readonly string _folder = Directory.CreateTempSubdirectory("rmb-chat-store-").FullName;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 7, 13, 0, 0, TimeSpan.Zero));

    private string Database => Path.Combine(_folder, "activity.db");

    [Fact]
    public void T_CHAT_27_chat_text_and_choices_are_redacted_and_long_text_is_kept_whole()
    {
        using var log = new ActivityLog(Database, _clock, Retention);
        log.AddSecrets([KnownSecret]);
        var longText = string.Join(' ', Enumerable.Repeat("word", 400));

        log.RecordChat(Record("o1", "owner", "message", $"The wifi password=hunter22 and {KnownSecret}", "waiting"));
        log.RecordChat(Record("q1", "ai", "question", "Use token ghp_abcdefghijklmnopqrstuvwx?", "open") with { Choices = ["Yes", KnownSecret] });
        log.RecordChat(Record("o2", "owner", "message", longText, "seen"));

        var stored = log.ReadChat("dev-anna");
        Assert.Equal(["o1", "q1", "o2"], stored.Select(record => record.Id));
        Assert.DoesNotContain("hunter22", stored[0].Text);
        Assert.DoesNotContain(KnownSecret, stored[0].Text);
        Assert.Contains("[redacted]", stored[0].Text);
        Assert.DoesNotContain("ghp_abcdefghijklmnopqrstuvwx", stored[1].Text);
        Assert.Equal("Yes", stored[1].Choices[0]);
        Assert.DoesNotContain(KnownSecret, stored[1].Choices[1]);
        Assert.Equal(longText, stored[2].Text);
        Assert.Equal(("dev-anna", "Anna's laptop", "owner", "message", "waiting"),
            (stored[0].DeviceId, stored[0].DeviceName, stored[0].From, stored[0].Kind, stored[0].State));
        Assert.Null(stored[0].QuestionId);
    }

    [Fact]
    public void T_CHAT_28_recording_the_same_id_replaces_the_row_keeps_its_time_and_order_and_devices_are_separate()
    {
        using var log = new ActivityLog(Database, _clock, Retention);
        var first = Record("o1", "owner", "message", "Hello", "waiting");
        log.RecordChat(first);
        _clock.Advance(TimeSpan.FromMinutes(1));
        log.RecordChat(Record("a1", "ai", "message", "Hi", "shown") with { Time = _clock.GetUtcNow() });
        log.RecordChat(Record("x1", "ai", "message", "Other PC", "shown") with { DeviceId = "dev-other", DeviceName = "Other" });
        log.RecordChat(Record("o1", "owner", "message", "Hello", "seen") with { Time = _clock.GetUtcNow().AddMinutes(5) });
        log.RecordChat(Record("o3", "owner", "answer", "Yes", "waiting") with { QuestionId = "q7", Time = _clock.GetUtcNow() });

        var anna = log.ReadChat("dev-anna");
        Assert.Equal(["o1", "a1", "o3"], anna.Select(record => record.Id));
        Assert.Equal("seen", anna[0].State);
        Assert.Equal(first.Time, anna[0].Time);
        Assert.Equal("q7", anna[2].QuestionId);
        Assert.Equal(["x1"], log.ReadChat("dev-other").Select(record => record.Id));
        Assert.Empty(log.ReadChat("dev-nobody"));
    }

    [Fact]
    public void T_CHAT_29_old_chat_expires_with_the_activity_and_owner_messages_are_exported()
    {
        using (var log = new ActivityLog(Database, _clock, Retention))
        {
            log.RecordChat(Record("old", "owner", "message", "Long ago", "seen"));
            _clock.Advance(Retention + TimeSpan.FromDays(1));
            log.RecordChat(Record("o1", "owner", "message", "Stop, please", "seen") with { Time = _clock.GetUtcNow() });
            log.RecordChat(Record("a1", "ai", "message", "AI text is an activity row", "shown") with { Time = _clock.GetUtcNow() });
            log.RecordChat(Record("o2", "owner", "answer", "Yes, \"all\" of them", "not_delivered") with { QuestionId = "q1", Time = _clock.GetUtcNow() });
            log.Record(new ActivityEntry(_clock.GetUtcNow(), "dev-anna", "Anna's laptop", "files", "read_file", "{}", "allowed", "policy", "ok", 3));

            Assert.True(log.DeleteExpired() >= 1);
            Assert.Equal(["o1", "a1", "o2"], log.ReadChat("dev-anna").Select(record => record.Id));
        }

        // The table survives reopening the database.
        using var reopened = new ActivityLog(Database, _clock, Retention);
        Assert.Equal(3, reopened.ReadChat("dev-anna").Count);

        using var writer = new StringWriter();
        var count = reopened.ExportCsv(writer);
        var lines = writer.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, count);
        Assert.Equal(4, lines.Length);
        Assert.StartsWith(_clock.GetUtcNow().UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture) + ",dev-anna,Anna's laptop,files,read_file,", lines[1]);
        Assert.EndsWith(",dev-anna,Anna's laptop,chat,owner_message,\"Stop, please\",seen,owner,,0", lines[2]);
        Assert.EndsWith(",dev-anna,Anna's laptop,chat,owner_answer,\"Yes, \"\"all\"\" of them\",not_delivered,owner,,0", lines[3]);
        Assert.DoesNotContain(lines, line => line.Contains("AI text is an activity row", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private ChatRecord Record(string id, string from, string kind, string text, string state) =>
        new(id, _clock.GetUtcNow(), "dev-anna", "Anna's laptop", from, kind, text, state, [], null);
}
