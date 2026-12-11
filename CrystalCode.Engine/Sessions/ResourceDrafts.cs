using Crystal.Multimodal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Sessions;

/// <summary>Owns short-lived, origin-bound media pending a user turn.</summary>
internal sealed class ResourceDrafts
{
    private const int MaximumDrafts = 16;
    private const long MaximumDraftBytes = 4L * ResourceFile.MaximumBytes;
    private long _nextNumber = 1;
    private readonly Dictionary<(ResourceKind Kind, int Number), (MultimodalContent Content, string? Owner, int Bytes, bool Queued)> _drafts = [];

    public bool TryAdd(ResourceKind kind, MultimodalContent content, string? owner, int bytes, out int number)
    {
        number = 0;
        if (_nextNumber > int.MaxValue || _drafts.Count >= MaximumDrafts
            || _drafts.Values.Sum(entry => (long)entry.Bytes) + bytes > MaximumDraftBytes)
        {
            return false;
        }

        number = (int)_nextNumber++;
        _drafts.Add((kind, number), (content, owner, bytes, false));
        return true;
    }

    public bool Validate(string text, string? owner, bool fromQueue, Func<ResourceKind, bool> accepts, out string error)
    {
        long bytes = 0;
        foreach (var marker in AttachmentMarkerText.DraftMatches(text))
        {
            if (!_drafts.TryGetValue(marker, out var draft) || (fromQueue ? !draft.Queued : draft.Owner != owner))
            {
                error = "The prompt contains an unavailable resource attachment.";
                return false;
            }

            if (!accepts(marker.Kind))
            {
                error = $"The selected model and provider do not support {ResourceKinds.Word(marker.Kind)} input.";
                return false;
            }

            bytes += draft.Bytes;
        }

        error = bytes > ResourceFile.MaximumBytes ? "Prompt attachments exceed the 20 MiB combined limit." : string.Empty;
        return error.Length == 0;
    }

    public void MarkQueued(string text, string? owner)
    {
        foreach (var marker in AttachmentMarkerText.DraftMatches(text))
        {
            if (_drafts.TryGetValue(marker, out var draft) && draft.Owner == owner)
            {
                _drafts[marker] = (draft.Content, draft.Owner, draft.Bytes, true);
            }
        }
    }

    public Dictionary<(ResourceKind Kind, int Number), MultimodalContent> Take(string text)
    {
        var contents = new Dictionary<(ResourceKind Kind, int Number), MultimodalContent>();
        foreach (var marker in AttachmentMarkerText.DraftMatches(text))
        {
            if (_drafts.Remove(marker, out var draft))
            {
                contents.Add(marker, draft.Content);
            }
        }

        return contents;
    }

    public void Prune(string text, string? owner, IReadOnlyList<string> queued)
    {
        foreach (var (key, draft) in _drafts.ToArray())
        {
            var marker = AttachmentMarkerText.Tag(key.Kind, key.Number);
            if (draft.Owner == owner && !text.Contains(marker, StringComparison.Ordinal)
                && !queued.Any(value => value.Contains(marker, StringComparison.Ordinal)))
            {
                _drafts.Remove(key);
            }
        }
    }

    public void DiscardQueued()
    {
        foreach (var (marker, draft) in _drafts.ToArray())
        {
            if (draft.Queued)
            {
                _drafts.Remove(marker);
            }
        }
    }

    public void Unqueue(string text)
    {
        foreach (var marker in AttachmentMarkerText.DraftMatches(text))
        {
            if (_drafts.TryGetValue(marker, out var draft))
            {
                _drafts[marker] = (draft.Content, draft.Owner, draft.Bytes, false);
            }
        }
    }

    public void Restore((ResourceKind Kind, int Number) key, MultimodalContent content, string? owner, int bytes) =>
        _drafts.Add(key, (content, owner, bytes, false));

    public void ReserveThrough(int number) => _nextNumber = Math.Max(_nextNumber, (long)number + 1);

    public void Clear() => _drafts.Clear();
}
