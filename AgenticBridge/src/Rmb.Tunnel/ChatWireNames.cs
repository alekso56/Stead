using System.Text.Json;

namespace Rmb.Tunnel;

/// <summary>The chat names used in the tunnel, activity database and console.</summary>
public static class ChatWireNames
{
    public static string Format(ChatFrom value) => value switch
    {
        ChatFrom.Ai => "ai",
        ChatFrom.Owner => "owner",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string Format(ChatKind value) => value switch
    {
        ChatKind.Message => "message",
        ChatKind.Question => "question",
        ChatKind.Answer => "answer",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string Format(ChatState value) => value switch
    {
        ChatState.Shown => "shown",
        ChatState.Open => "open",
        ChatState.Answered => "answered",
        ChatState.Closed => "closed",
        ChatState.Waiting => "waiting",
        ChatState.Seen => "seen",
        ChatState.NotDelivered => "not_delivered",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static ChatFrom ParseFrom(string name) => Parse(name, (Func<ChatFrom, string>)Format);

    public static ChatKind ParseKind(string name) => Parse(name, (Func<ChatKind, string>)Format);

    public static ChatState ParseState(string name) => Parse(name, (Func<ChatState, string>)Format);

    private static T Parse<T>(string name, Func<T, string> format) where T : struct, Enum
    {
        foreach (var value in Enum.GetValues<T>())
        {
            if (format(value) == name)
            {
                return value;
            }
        }

        throw new JsonException("Unrecognized chat entry value.");
    }
}
