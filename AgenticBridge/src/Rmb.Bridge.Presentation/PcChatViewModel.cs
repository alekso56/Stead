using System.Globalization;
using Rmb.ChatText;
using Rmb.Tunnel;

namespace Rmb.Bridge.Presentation;

public sealed record PcChatLine(string Header, string Text, string ChoicesText)
{
    /// <summary>The AI's text with its Markdown read; null when it is shown exactly as written (M3o-C3 §4.4).</summary>
    public IReadOnlyList<ChatBlock>? Blocks { get; init; }
}

/// <summary>One PC's conversation, read-only (contract M3j-C1 §7.4).</summary>
public sealed class PcChatViewModel
{
    public const string EmptyText = "No messages yet.";

    public PcChatViewModel(string pcName, IReadOnlyList<ChatEntry> entries)
    {
        Title = $"Chat on {pcName}";
        Lines = entries.Select(FormatLine).ToArray();
    }

    public string Title { get; }

    public IReadOnlyList<PcChatLine> Lines { get; }

    private static PcChatLine FormatLine(ChatEntry entry)
    {
        var time = entry.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (entry.From == ChatFrom.Ai)
        {
            var question = entry.Kind == ChatKind.Question;
            var speaker = question ? "AI asks" : "AI";
            var choices = question && entry.Choices.Count > 0 ? $"Choices: {string.Join(" · ", entry.Choices)}" : string.Empty;
            return new PcChatLine($"{speaker} · {time}", entry.Text, choices) { Blocks = ChatMarkdown.Parse(entry.Text) };
        }

        var owner = entry.Kind == ChatKind.Answer ? "Owner answers" : "Owner";
        var state = entry.State switch
        {
            ChatState.Waiting => "Waiting",
            ChatState.Seen => "Seen by the AI",
            ChatState.NotDelivered => "Not delivered",
            _ => throw new ArgumentException("An owner entry must have a delivery state.", nameof(entry)),
        };
        return new PcChatLine($"{owner} · {time} · {state}", entry.Text, string.Empty);
    }
}
