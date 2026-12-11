using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Sessions;

namespace CrystalCode.Engine.Compaction;

/// <summary>
/// Serializes transcript items for the compaction model. Truncates tool output.
/// </summary>
public static class CompactionText
{
    public const int ToolOutputMaxChars = 2_000;

    public static string Conversation(IReadOnlyList<ChatItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var parts = new List<string>();
        foreach (var item in items)
        {
            var piece = Item(item);
            if (piece.Length > 0)
            {
                parts.Add(piece);
            }
        }

        return string.Join("\n\n", parts);
    }

    public static string Item(ChatItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item switch
        {
            ChatMessage message when message.Role == ChatRole.User =>
                "[User]: " + AttachmentMarkerText.Display(SessionContent.FromMessage(message).ToLegacyText()),
            ChatMessage message when message.Role == ChatRole.Assistant =>
                "[Assistant]: " + AttachmentMarkerText.Display(message.Text),
            ChatMessage message when CompactionSelection.IsSummary(message) =>
                AttachmentMarkerText.Display(message.Text),
            ToolCall call => "[Assistant tool call]: " + call.Name + "(" + call.Arguments + ")",
            ToolResult result when result.Status == ToolResultStatus.Failure =>
                "[Tool error]: " + Truncate(AttachmentMarkerText.Display(SessionContent.FromToolResult(result).ToLegacyText())),
            ToolResult result when result.Text == ContextCompactor.OmittedResultText =>
                "[Tool result]: [Old tool result content cleared]",
            ToolResult result => "[Tool result]: " + Truncate(AttachmentMarkerText.Display(SessionContent.FromToolResult(result).ToLegacyText())),
            ChatReasoningItem reasoning => ReadableReasoning(reasoning),
            _ => string.Empty
        };
    }

    private static string ReadableReasoning(ChatReasoningItem item)
    {
        var parts = new List<string>();
        foreach (var segment in item.Content.TextSegments)
        {
            if (segment.Text.Length > 0)
            {
                parts.Add(segment.Text);
            }
        }

        if (parts.Count == 0)
        {
            return string.Empty;
        }

        return "[Reasoning]: " + string.Join("\n", parts);
    }

    public static string Truncate(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length <= ToolOutputMaxChars)
        {
            return value;
        }

        return value[..ToolOutputMaxChars] + "\n[truncated]";
    }
}
