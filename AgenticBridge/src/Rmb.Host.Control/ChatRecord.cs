namespace Rmb.Host.Control;

/// <summary>A stored chat entry; From, Kind and State use the wire names (M3j-C1 §5).</summary>
public sealed record ChatRecord(string Id, DateTimeOffset Time, string DeviceId, string DeviceName,
    string From, string Kind, string Text, string State, IReadOnlyList<string> Choices, string? QuestionId);
