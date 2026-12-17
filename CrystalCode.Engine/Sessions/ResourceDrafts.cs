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
        var upload = bytes > ResourceFile.MaximumBytes;
        var byteLimit = upload ? ResourceKinds.MaximumSessionUploadBytes : MaximumDraftBytes;
        if (_nextNumber > int.MaxValue || _drafts.Count >= MaximumDrafts
            || _drafts.Values.Where(entry => (entry.Bytes > ResourceFile.MaximumBytes) == upload)
                .Sum(entry => (long)entry.Bytes) + bytes > byteLimit)
        {
            return false;
        }

        number = (int)_nextNumber++;
        _drafts.Add((kind, number), (content, owner, bytes, false));
        return true;
    }

    public MultimodalContent? GetOwnedDraft((ResourceKind Kind, int Number) key, string? owner) =>
        _drafts.TryGetValue(key, out var draft) && !draft.Queued && draft.Owner == owner ? draft.Content : null;

    public void Transfer((ResourceKind Kind, int Number) key, string? owner)
    {
        var draft = _drafts[key];
        _drafts[key] = (draft.Content, owner, draft.Bytes, draft.Queued);
    }

    public bool Validate(SessionContent content, string? owner, ResourceLimits limits, out string error)
    {
        long inlineBytes = 0;
        long uploadBytes = 0;
        foreach (var positions in content.Attachments.Where(part => part.Kind != ResourceKind.Image)
                     .GroupBy(part => (part.Kind, part.Number)))
        {
            var marker = positions.Key;
            if (!_drafts.TryGetValue(marker, out var draft) || draft.Queued || draft.Owner != owner)
            {
                error = "The prompt contains an unavailable resource attachment.";
                return false;
            }

            var limit = limits.GetMaximumAttachmentBytes(marker.Kind);
            if (limit == 0)
            {
                error = $"The selected model and provider do not support {ResourceKinds.Word(marker.Kind)} input.";
                return false;
            }

            if (draft.Bytes > limit)
            {
                error = "The selected model and provider do not accept this attachment size. Enable file uploads, remove the attachment, or switch models.";
                return false;
            }

            var used = draft.Bytes * (long)positions.Count();
            if (draft.Bytes > ResourceFile.MaximumBytes)
            {
                uploadBytes += used;
            }
            else
            {
                inlineBytes += used;
            }
        }

        error = BudgetError(inlineBytes, uploadBytes, "Prompt");
        return error.Length == 0;
    }

    public string QueueBudgetError(SessionContent content, IReadOnlyList<SessionContent> queued)
    {
        var sizes = queued.Append(content)
            .SelectMany(message => message.Attachments)
            .Where(part => part.Kind != ResourceKind.Image)
            .Select(part => (part.Kind, part.Number))
            .Select(key => _drafts.TryGetValue(key, out var draft) ? (long)draft.Bytes : 0)
            .ToArray();
        return BudgetError(sizes.Where(size => size <= ResourceFile.MaximumBytes).Sum(),
            sizes.Where(size => size > ResourceFile.MaximumBytes).Sum(), "Queued prompt");
    }

    private static string BudgetError(long inlineBytes, long uploadBytes, string subject)
    {
        if (inlineBytes > ResourceFile.MaximumBytes)
        {
            return $"{subject} attachments exceed the 20 MiB combined limit for small files.";
        }

        return uploadBytes > ResourceKinds.MaximumSessionUploadBytes
            ? $"{subject} large attachments exceed the 100 MB combined upload limit."
            : string.Empty;
    }

    public void MarkQueued(SessionContent content, string? owner)
    {
        foreach (var marker in Keys(content))
        {
            if (_drafts.TryGetValue(marker, out var draft) && draft.Owner == owner)
            {
                _drafts[marker] = (draft.Content, draft.Owner, draft.Bytes, true);
            }
        }
    }

    public Dictionary<(ResourceKind Kind, int Number), MultimodalContent> Take(SessionContent content, bool fromQueue)
    {
        var contents = new Dictionary<(ResourceKind Kind, int Number), MultimodalContent>();
        foreach (var marker in Keys(content))
        {
            if (_drafts.TryGetValue(marker, out var draft) && draft.Queued == fromQueue)
            {
                _drafts.Remove(marker);
                contents.Add(marker, draft.Content);
            }
        }

        return contents;
    }

    public void Prune(SessionContent content, string? owner, IReadOnlyList<SessionContent> queued)
    {
        var referenced = queued.Append(content).SelectMany(Keys).ToHashSet();
        foreach (var (key, draft) in _drafts.ToArray())
        {
            if (draft.Owner == owner && !referenced.Contains(key))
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

    public void Unqueue(SessionContent content)
    {
        foreach (var marker in Keys(content))
        {
            if (_drafts.TryGetValue(marker, out var draft))
            {
                _drafts[marker] = (draft.Content, draft.Owner, draft.Bytes, false);
            }
        }
    }

    internal static IEnumerable<(ResourceKind Kind, int Number)> Keys(SessionContent content) =>
        content.Attachments.Where(part => part.Kind != ResourceKind.Image)
            .Select(part => (part.Kind, part.Number)).Distinct();

    public void Restore((ResourceKind Kind, int Number) key, MultimodalContent content, string? owner, int bytes) =>
        _drafts.Add(key, (content, owner, bytes, false));

    public void ReserveThrough(int number) => _nextNumber = Math.Max(_nextNumber, (long)number + 1);

    public void Clear() => _drafts.Clear();
}
