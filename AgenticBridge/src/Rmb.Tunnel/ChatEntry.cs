namespace Rmb.Tunnel;

/// <summary>Who wrote a chat entry. Contract M3j-C1 §1.1.</summary>
public enum ChatFrom
{
    Ai,
    Owner,
}

/// <summary>What a chat entry is. Contract M3j-C1 §1.1.</summary>
public enum ChatKind
{
    Message,
    Question,
    Answer,
}

/// <summary>A chat entry's state. Contract M3j-C1 §1.1.</summary>
public enum ChatState
{
    Shown,
    Open,
    Answered,
    Closed,
    Waiting,
    Seen,
    NotDelivered,
}

/// <summary>One message, question or answer between the AI and the PC's owner. Contract M3j-C1 §1.1.</summary>
public sealed record ChatEntry(string Id, DateTimeOffset Time, ChatFrom From, ChatKind Kind, string Text, ChatState State)
{
    public IReadOnlyList<string> Choices { get; init; } = [];

    public string? QuestionId { get; init; }
}

/// <summary>Chat limits. Contract M3j-C1 §1.1.</summary>
public static class ChatLimits
{
    /// <summary>Characters (UTF-16 code units) in one message, question or answer.</summary>
    public const int MaxText = 2000;

    public const int MaxChoices = 4;

    public const int MaxChoice = 40;

    /// <summary>AI messages and questions per device in a rolling 60 seconds.</summary>
    public const int MaxPerMinute = 10;
}

/// <summary>Whether a session uses chat. Contract M3j-C1 §1.3.</summary>
public static class ChatNegotiation
{
    public static bool HostOffersChat(IReadOnlyList<string> bridgeFeatures, IEnumerable<string> sharedServerNames) =>
        bridgeFeatures.Contains(TunnelFeatures.Chat, StringComparer.Ordinal)
        && !sharedServerNames.Contains(TunnelFeatures.Chat, StringComparer.Ordinal);

    public static bool BridgeUsesChat(bool chatSettingOn, IReadOnlyList<string> hostFeatures) =>
        chatSettingOn && hostFeatures.Contains(TunnelFeatures.Chat, StringComparer.Ordinal);
}
