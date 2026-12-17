using System.Text.Json;

using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions.Transcripts;
using CrystalCode.Engine.Tools;

namespace CrystalCode.Engine.Sessions;

internal static class SessionCheckpoint
{
    public static IReadOnlyList<ChatItem> CompleteCalls(IEnumerable<ChatItem> source, IReadOnlyList<ChildSessionDocument> children)
    {
        var items = source.ToList();
        var completed = items.OfType<ToolResult>().Select(result => result.CallId).ToHashSet(StringComparer.Ordinal);
        foreach (var call in items.OfType<ToolCall>().ToArray())
        {
            if (completed.Contains(call.CallId))
            {
                continue;
            }
            var child = call.Name == TaskTool.ToolName ? children.LastOrDefault(value => value.ParentCallId == call.CallId) : null;
            var output = child is null
                ? "Tool execution did not complete before this checkpoint. Inspect existing effects before retrying."
                : JsonSerializer.Serialize(new
                {
                    sessionId = child.Id, status = child.Status,
                    output = child.Status == "completed"
                        ? TranscriptCodec.Read(child.Archive.ToList()).OfType<ChatMessage>()
                            .LastOrDefault(message => message.Role == ChatRole.Assistant)?.Text
                        : "The child did not finish before this checkpoint. Inspect it and continue using sessionId; do not duplicate its work."
                });
            items.Add(new ToolResult(call.CallId, output, child?.Status == "completed" ? ToolResultStatus.Success : ToolResultStatus.Failure));
        }
        return items;
    }
}
