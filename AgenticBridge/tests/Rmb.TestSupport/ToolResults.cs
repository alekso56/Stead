using ModelContextProtocol.Protocol;

namespace Rmb.TestSupport;

public static class ToolResults
{
    /// <summary>All text blocks of a tool result joined with newlines.</summary>
    public static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
}
