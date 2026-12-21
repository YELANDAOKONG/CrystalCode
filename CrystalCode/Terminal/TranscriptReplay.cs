using Crystal.Chat;
using Crystal.Tools;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Transcript;
using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Terminal;

/// <summary>
/// Maps a persisted transcript into viewport rows. Skips the live system prompt.
/// </summary>
public static class TranscriptReplay
{
    public static IReadOnlyList<TranscriptLine> Lines(IReadOnlyList<ChatItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var lines = new List<TranscriptLine>();
        var callNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            switch (item)
            {
                case ChatMessage message when TryMapMessage(message, out var messageKind, out var messageText):
                    var draft = messageKind == TranscriptKind.User ? ComposerContent.ToDraft(SessionContent.FromMessage(message)) : null;
                    if (messageText.Length > 0 || draft is { Attachments.Length: > 0 })
                    {
                        lines.Add(new TranscriptLine(messageKind, messageText)
                        {
                            UserDraft = draft
                        });
                    }

                    break;
                case ToolCall call:
                    callNames[call.CallId] = call.Name;
                    lines.Add(new TranscriptLine(
                        TranscriptKind.Tool,
                        ToolCallText.Summary(call.Name, call.Arguments), call.Name, call.CallId));
                    break;
                case ToolResult result:
                    callNames.TryGetValue(result.CallId, out var toolName);
                    var kind = result.Status == ToolResultStatus.Success
                        ? TranscriptKind.Result
                        : TranscriptKind.Error;
                    var body = ToolResultText.Body(ComposerContent.Display(SessionContent.FromToolResult(result)));
                    // Empty output still distinguishes completion from a missing result.
                    lines.Add(new TranscriptLine(kind, body, toolName, result.CallId));

                    break;
                case ChatReasoningItem reasoning:
                    var thinking = ReasoningStreamText.Join(reasoning.Content);
                    if (thinking.Length > 0)
                    {
                        lines.Add(new TranscriptLine(TranscriptKind.Thinking, thinking));
                    }

                    break;
                default:
                    break;
            }
        }

        return lines;
    }

    private static bool TryMapMessage(
        ChatMessage message,
        out TranscriptKind kind,
        out string text)
    {
        text = message.Role == ChatRole.User ? ComposerContent.SentText(SessionContent.FromMessage(message)) : message.Text;
        if (message.Role == ChatRole.User
            && message.Text.StartsWith(PursuePrompt.ContinuationMarker, StringComparison.Ordinal))
        {
            kind = TranscriptKind.Note;
            text = "Automatic continuation";
            return true;
        }

        if (message.Role == ChatRole.User)
        {
            kind = TranscriptKind.User;
            return true;
        }

        if (message.Role == ChatRole.Assistant)
        {
            kind = TranscriptKind.Assistant;
            return true;
        }

        if (CompactionSelection.IsSummary(message))
        {
            kind = TranscriptKind.Summary;
            text = message.Text[CompactionPrompt.Marker.Length..].TrimStart('\r', '\n').Trim();
            return true;
        }

        if (ErrorWritten.ArchivedTurnFailure(message) is { } failure)
        {
            kind = TranscriptKind.Error;
            text = failure.ToDisplayText();
            return true;
        }

        kind = TranscriptKind.Note;
        text = string.Empty;
        return false;
    }
}
