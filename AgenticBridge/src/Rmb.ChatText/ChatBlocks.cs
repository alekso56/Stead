namespace Rmb.ChatText;

[Flags]
public enum ChatStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strike = 4,
    Code = 8,
}

/// <summary>Text in one style. It can't carry a link, a color or a size (M3o-C3 §1, S18).</summary>
public sealed record ChatRun(string Text, ChatStyle Style = ChatStyle.None);

/// <summary>A piece of a formatted chat message.</summary>
public abstract record ChatBlock;

public sealed record ChatParagraph(IReadOnlyList<ChatRun> Runs) : ChatBlock;

/// <param name="Level">1 to 3; smaller headings count as 3.</param>
public sealed record ChatHeading(int Level, IReadOnlyList<ChatRun> Runs) : ChatBlock;

/// <param name="Level">0 for the outermost list, at most 3.</param>
/// <param name="Marker">"•", or the item's number such as "3.".</param>
public sealed record ChatListItem(int Level, string Marker, IReadOnlyList<ChatRun> Runs) : ChatBlock;

public sealed record ChatQuote(IReadOnlyList<ChatRun> Runs) : ChatBlock;

/// <summary>A code block, or a table lined up with spaces.</summary>
public sealed record ChatCode(string Text) : ChatBlock;

public sealed record ChatRule : ChatBlock;

/// <summary>A picture on the PC; whether it may be shown is decided when it is read (S22).</summary>
public sealed record ChatPicture(string Path, string Description) : ChatBlock;
