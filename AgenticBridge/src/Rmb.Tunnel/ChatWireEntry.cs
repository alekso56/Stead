using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rmb.Tunnel;

internal sealed record ChatWireEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("time")] string Time,
    [property: JsonPropertyName("from")] string From,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("choices"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Choices,
    [property: JsonPropertyName("questionId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? QuestionId)
{
    internal static ChatWireEntry FromEntry(ChatEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Choices is { Count: > 0 and <= ChatLimits.MaxChoices })
        {
            entry = entry with { Choices = entry.Choices.ToArray() };
        }

        if (!IsValid(entry))
        {
            throw new ArgumentException("Invalid chat entry.", nameof(entry));
        }

        return new ChatWireEntry(entry.Id, entry.Time.ToString("O", CultureInfo.InvariantCulture),
            ChatWireNames.Format(entry.From), ChatWireNames.Format(entry.Kind), entry.Text, ChatWireNames.Format(entry.State),
            entry.Choices.Count > 0 ? entry.Choices : null, entry.QuestionId);
    }

    internal static ChatEntry Parse(JsonElement json)
    {
        var kind = ChatWireNames.ParseKind(ReadString(json, "kind"));
        var hasChoices = json.TryGetProperty("choices", out var choices);
        var hasQuestionId = json.TryGetProperty("questionId", out var questionId);
        if ((hasChoices && kind != ChatKind.Question) || hasQuestionId != (kind == ChatKind.Answer))
        {
            throw new JsonException("Unexpected chat entry fields.");
        }

        var entry = new ChatEntry(ReadString(json, "id"),
            DateTimeOffset.Parse(ReadString(json, "time"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            ChatWireNames.ParseFrom(ReadString(json, "from")), kind, ReadString(json, "text"),
            ChatWireNames.ParseState(ReadString(json, "state")))
        {
            Choices = hasChoices
                ? Array.AsReadOnly(choices.EnumerateArray().Take(ChatLimits.MaxChoices + 1)
                    .Select(choice => choice.GetString()!).ToArray())
                : [],
            QuestionId = hasQuestionId ? questionId.GetString() : null,
        };
        return IsValid(entry) ? entry : throw new JsonException("Invalid chat entry.");
    }

    private static string ReadString(JsonElement json, string name) =>
        json.GetProperty(name).GetString() ?? throw new JsonException($"Expected '{name}' in the chat entry.");

    private static bool IsValid(ChatEntry entry)
    {
        if (!IsId(entry.Id) || entry.Text is not { Length: > 0 and <= ChatLimits.MaxText } || entry.Choices is null)
        {
            return false;
        }

        return (entry.From, entry.Kind, entry.State) switch
        {
            (ChatFrom.Ai, ChatKind.Message, ChatState.Shown) =>
                entry.Choices.Count == 0 && entry.QuestionId is null,
            (ChatFrom.Ai, ChatKind.Question, ChatState.Open or ChatState.Answered or ChatState.Closed) =>
                entry.QuestionId is null && entry.Choices.Count <= ChatLimits.MaxChoices
                && entry.Choices.All(choice => choice is { Length: > 0 and <= ChatLimits.MaxChoice }),
            (ChatFrom.Owner, ChatKind.Message, ChatState.Waiting or ChatState.Seen or ChatState.NotDelivered) =>
                entry.Choices.Count == 0 && entry.QuestionId is null,
            (ChatFrom.Owner, ChatKind.Answer, ChatState.Waiting or ChatState.Seen or ChatState.NotDelivered) =>
                entry.Choices.Count == 0 && IsId(entry.QuestionId),
            _ => false,
        };
    }

    private static bool IsId(string? id) => id is { Length: > 0 and <= 64 }
        && id.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');
}
