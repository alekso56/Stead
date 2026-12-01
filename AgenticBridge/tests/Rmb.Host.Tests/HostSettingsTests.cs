using System.Text.Json;

namespace Rmb.Host.Tests;

/// <summary>S2: the consent prompt times out after 2 minutes by default. Contract M2a-C1 §4.1.</summary>
public sealed class HostSettingsTests
{
    [Fact]
    public void T_S2_04_the_consent_timeout_defaults_to_120_seconds()
    {
        const string Json = """{"relayUrl":"ws://relay.invalid/v1/ws","deviceName":"Target PC","dataDirectory":"C:\\Temp\\x","sharedFolders":[]}""";

        var settings = JsonSerializer.Deserialize<HostSettings>(Json, JsonSerializerOptions.Web)!;

        Assert.Equal(120, settings.ConsentTimeoutSeconds);
    }

    [Fact]
    public void T_S2_04_the_consent_timeout_can_be_set()
    {
        const string Json = """{"relayUrl":"ws://relay.invalid/v1/ws","deviceName":"Target PC","dataDirectory":"C:\\Temp\\x","sharedFolders":[],"consentTimeoutSeconds":3}""";

        var settings = JsonSerializer.Deserialize<HostSettings>(Json, JsonSerializerOptions.Web)!;

        Assert.Equal(3, settings.ConsentTimeoutSeconds);
    }

    [Fact]
    public void T_N7_06_owner_control_settings_default_to_the_safe_values()
    {
        const string Json = """{"relayUrl":"ws://relay.invalid/v1/ws","deviceName":"Target PC","dataDirectory":"C:\\Temp\\x","sharedFolders":[]}""";

        var settings = JsonSerializer.Deserialize<HostSettings>(Json, JsonSerializerOptions.Web)!;

        // M2b-C1 §4.1: writing and Terminal off, 2-minute approvals, 8-hour idle timeout, 90-day log.
        Assert.False(settings.FilesWritable);
        Assert.False(settings.TerminalEnabled);
        Assert.Null(settings.ServerPolicies);
        Assert.Equal(120, settings.ApprovalTimeoutSeconds);
        Assert.Equal(28800, settings.IdleTimeoutSeconds);
        Assert.Equal(90, settings.ActivityRetentionDays);
        Assert.Equal(65536, settings.TerminalOutputLimitBytes);
        Assert.Equal(300, settings.TerminalTimeoutSeconds);
    }

    [Fact]
    public void T_N7_06_owner_control_settings_are_read_from_their_json_names()
    {
        const string Json = """
            {"relayUrl":"ws://relay.invalid/v1/ws","deviceName":"Target PC","dataDirectory":"C:\\Temp\\x","sharedFolders":[],
             "filesWritable":true,"terminalEnabled":true,"serverPolicies":{"files":"alwaysAsk"},"approvalTimeoutSeconds":3,
             "idleTimeoutSeconds":5,"activityRetentionDays":7,"terminalOutputLimitBytes":1000,"terminalTimeoutSeconds":9}
            """;

        var settings = JsonSerializer.Deserialize<HostSettings>(Json, JsonSerializerOptions.Web)!;

        Assert.True(settings.FilesWritable);
        Assert.True(settings.TerminalEnabled);
        Assert.Equal("alwaysAsk", settings.ServerPolicies!["files"]);
        Assert.Equal(3, settings.ApprovalTimeoutSeconds);
        Assert.Equal(5, settings.IdleTimeoutSeconds);
        Assert.Equal(7, settings.ActivityRetentionDays);
        Assert.Equal(1000, settings.TerminalOutputLimitBytes);
        Assert.Equal(9, settings.TerminalTimeoutSeconds);
    }
}
