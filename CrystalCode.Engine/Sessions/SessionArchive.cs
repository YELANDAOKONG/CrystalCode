using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions;

internal sealed class SessionArchive
{
    private readonly object _archiveGate = new();
    private List<ChatItem> _archive = [];

    public void Replace(IEnumerable<ChatItem> items)
    {
        lock (_archiveGate)
        {
            _archive = [.. items];
        }
    }

    public bool TryRemoveLast(ChatMessage message)
    {
        lock (_archiveGate)
        {
            if (_archive.Count == 0
                || !ReferenceEquals(_archive[^1], message))
            {
                return false;
            }

            _archive.RemoveAt(_archive.Count - 1);
        }

        return true;
    }

    public void Record(ChatItem item)
    {
        lock (_archiveGate)
        {
            _archive.Add(item);
        }
    }

    public void Commit(IReadOnlyList<ChatItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_archiveGate)
        {
            foreach (var item in items)
            {
                if (item is ChatMessage message && message.Role == ChatRole.System)
                {
                    continue;
                }

                _archive.Add(item);
            }
        }
    }

    public List<ChatItem> Snapshot()
    {
        lock (_archiveGate)
        {
            return [.. _archive];
        }
    }

    public (List<ChatItem> Items, HashSet<(ResourceKind Kind, int Number)> References) SnapshotWithReferences(
        IReadOnlyList<ChatItem> transcript)
    {
        var items = Snapshot();
        var references = ReferencedAttachmentMarkers(transcript, items);
        lock (_archiveGate)
        {
            if (_archive.Count == items.Count)
            {
                return (items, references);
            }

            items = [.. _archive];
        }

        return (items, ReferencedAttachmentMarkers(transcript, items));
    }

    private static HashSet<(ResourceKind Kind, int Number)> ReferencedAttachmentMarkers(
        IReadOnlyList<ChatItem> transcript, IReadOnlyList<ChatItem> archiveSnapshot) =>
        transcript.Concat(archiveSnapshot)
            .SelectMany(item => item switch
            {
                ChatMessage message when message.Role == ChatRole.User => SessionContent.FromMessage(message).Attachments,
                ToolResult result => SessionContent.FromToolResult(result).Attachments,
                _ => []
            }).Select(part => (part.Kind, part.Number)).ToHashSet();
}
