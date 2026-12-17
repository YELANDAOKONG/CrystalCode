using Crystal.Chat;
using Crystal.Multimodal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Sessions;

internal sealed class SessionResources
{
    private IDictionary<int, ImageAttachment> _images = new Dictionary<int, ImageAttachment>();
    private readonly object _attachmentsGate = new();
    private List<SessionAttachmentDocument> _unavailableAttachments = [];
    private readonly List<(int Number, string? Origin)> _pendingImages = [];
    private readonly ResourceDrafts _resourceDrafts = new();
    private Dictionary<(ResourceKind Kind, int Number), MultimodalContent> _resources = [];
    private readonly Dictionary<int, string?> _draftImages = [];
    private int _nextImageNumber = 1;

    public SessionResources()
    {
    }

    public SessionResources(IDictionary<int, ImageAttachment> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        _images = images;
        _nextImageNumber = images.Keys.DefaultIfEmpty(0).Max() + 1;
    }

    public IReadOnlyList<SessionAttachmentDocument> Unavailable => _unavailableAttachments;
    public bool HasPendingImages => _pendingImages.Count > 0;

    public void QueueImage(int number, string? origin) => _pendingImages.Add((number, origin));

    public void StageImage(int number, string? origin) => _draftImages[number] = origin;

    private bool OwnsImage(int number, string? origin) =>
        _draftImages.TryGetValue(number, out var owner) && owner == origin;

    public void RestoreDraft(SessionContent content, string? origin)
    {
        var numbers = content.Attachments.Where(part => part.Kind == ResourceKind.Image).Select(part => part.Number);
        var resources = ResourceDrafts.Keys(content);
        foreach (var number in numbers)
        {
            _draftImages[number] = origin;
        }

        lock (_attachmentsGate)
        {
            foreach (var key in resources)
            {
                var resource = _resources[key];
                var (_, _, source) = ResourceFile.InlineDetails(resource);
                _resourceDrafts.Restore(key, resource, origin, checked((int)source.Length!.Value));
                _resources.Remove(key);
            }
        }

    }

    public bool Holds(SessionContent content)
    {
        lock (_attachmentsGate)
        {
            return content.Attachments.All(part => part.Kind == ResourceKind.Image
                ? _images.ContainsKey(part.Number)
                : _resources.ContainsKey((part.Kind, part.Number)));
        }
    }

    public bool TryTransferDraftAttachments(SessionContent draft, string? previousOrigin, string? origin, IReadOnlyList<SessionContent> queued)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var images = draft.Attachments.Where(part => part.Kind == ResourceKind.Image)
            .Select(part => part.Number).Distinct().ToArray();
        var queuedImages = queued.SelectMany(item => item.Attachments)
            .Where(part => part.Kind == ResourceKind.Image).Select(part => part.Number).ToHashSet();
        var resources = ResourceDrafts.Keys(draft).ToArray();
        if (images.Any(number => queuedImages.Contains(number)
                || !_draftImages.TryGetValue(number, out var owner) || owner != previousOrigin)
            || resources.Any(key => _resourceDrafts.GetOwnedDraft(key, previousOrigin) is null))
        {
            return false;
        }

        foreach (var number in images)
        {
            _draftImages[number] = origin;
        }

        foreach (var key in resources)
        {
            _resourceDrafts.Transfer(key, origin);
        }

        return true;
    }

    public bool TryGetImage(int number, out ImageAttachment? image)
    {
        lock (_attachmentsGate)
        {
            return _images.TryGetValue(number, out image);
        }
    }

    /// <summary>Gets media for a held attachment in the parent session.</summary>
    public (string MimeType, string? FileName, ReadOnlyMemory<byte>? Data, Uri? Uri)? GetAttachment(ResourceKind kind, int number)
    {
        lock (_attachmentsGate)
        {
            if (kind == ResourceKind.Image)
            {
                return _images.TryGetValue(number, out var image)
                    ? (image.MimeType, null, image.Data, image.Uri)
                    : null;
            }

            if (!_resources.TryGetValue((kind, number), out var content))
            {
                return null;
            }

            var (mimeType, fileName, source) = ResourceFile.InlineDetails(content);
            return (mimeType, fileName, source.Data, null);
        }
    }

    /// <summary>Gets committed media or the current origin's unqueued draft media.</summary>
    public (string MimeType, string? FileName, ReadOnlyMemory<byte>? Data, Uri? Uri)? GetAttachmentForOrigin(
        ResourceKind kind, int number, bool includeDraft, string? origin, MessageQueue queue)
    {
        if (kind == ResourceKind.Image)
        {
            if (_draftImages.TryGetValue(number, out var owner)
                && (!includeDraft || owner != origin || queue.Contents().Any(content =>
                    content.Attachments.Any(part => part.Kind == kind && part.Number == number))))
            {
                return null;
            }
        }
        else if (includeDraft && _resourceDrafts.GetOwnedDraft((kind, number), origin) is { } draft)
        {
            var (mimeType, fileName, source) = ResourceFile.InlineDetails(draft);
            return (mimeType, fileName, source.Data, null);
        }

        return GetAttachment(kind, number);
    }

    public void Clear()
    {
        lock (_attachmentsGate)
        {
            _images.Clear();
            _resources.Clear();
            _resourceDrafts.Clear();
            _nextImageNumber = 1;
        }
        _unavailableAttachments.Clear();
        _pendingImages.Clear();
        _draftImages.Clear();
    }

    public void Restore(SessionDocument document, Dictionary<int, ImageAttachment> availableImages,
        Dictionary<(ResourceKind Kind, int Number), MultimodalContent> availableResources)
    {
        lock (_attachmentsGate)
        {
            _images = availableImages;
            _resources = availableResources;
        }

        _resourceDrafts.Clear();
        _resourceDrafts.ReserveThrough(document.Attachments
            .Where(static attachment => attachment is not null && attachment.Kind != ResourceKind.Image)
            .Select(static attachment => attachment.Number).DefaultIfEmpty(0).Max());
        _unavailableAttachments = document.Attachments
            .Where(attachment => attachment is not null
                && attachment.Number > 0
                && (attachment.Kind == ResourceKind.Image
                    ? !availableImages.ContainsKey(attachment.Number)
                    : !availableResources.ContainsKey((attachment.Kind, attachment.Number))))
            .ToList();
        _pendingImages.Clear();
        _draftImages.Clear();
        lock (_attachmentsGate)
        {
            _nextImageNumber = Math.Max(NextImageNumber(), (document.Children ?? [])
                .Where(child => child is not null).SelectMany(child => child.Attachments ?? [])
                .Where(attachment => attachment.Kind == ResourceKind.Image).Select(attachment => attachment.Number).DefaultIfEmpty(0).Max() + 1);
        }
    }

    public Dictionary<(ResourceKind Kind, int Number), MultimodalContent> Take(SessionContent content, bool fromQueue)
    {
        var resources = _resourceDrafts.Take(content, fromQueue);
        foreach (var part in content.Attachments)
        {
            if (part.Kind == ResourceKind.Image)
            {
                _draftImages.Remove(part.Number);
            }
        }

        return resources;
    }

    public void Commit(IReadOnlyDictionary<(ResourceKind Kind, int Number), MultimodalContent> resources)
    {
        lock (_attachmentsGate)
        {
            foreach (var (key, resource) in resources)
            {
                _resources.Add(key, resource);
            }
        }
    }

    public SessionContent AttachPendingImages(SessionContent input, string? origin)
    {
        var mine = _pendingImages.Where(pending => pending.Origin == origin).ToArray();
        if (mine.Length == 0)
        {
            return input;
        }

        var parts = new List<SessionContentPart>();
        foreach (var pending in mine)
        {
            if (parts.Count > 0)
            {
                parts.Add(new SessionTextPart(" "));
            }

            parts.Add(new SessionAttachmentPart(ResourceKind.Image, pending.Number));
        }

        _pendingImages.RemoveAll(pending => pending.Origin == origin);
        var attachments = new SessionContent(parts);
        return input.IsEmpty ? attachments : input.Append(attachments, "\n\n");
    }

    private int NextImageNumber() =>
        ImageSnapshot().Keys.Concat(_unavailableAttachments
            .Where(static attachment => attachment.Kind == ResourceKind.Image)
            .Select(static attachment => attachment.Number))
            .DefaultIfEmpty(0)
            .Max() + 1;

    public int ReserveImageNumber()
    {
        lock (_attachmentsGate)
        {
            return _nextImageNumber++;
        }
    }

    public void AddImage(ImageAttachment image)
    {
        lock (_attachmentsGate)
        {
            _images.Add(image.Number, image);
        }
    }

    public Dictionary<int, ImageAttachment> ImageSnapshot()
    {
        lock (_attachmentsGate)
        {
            return new Dictionary<int, ImageAttachment>(_images);
        }
    }

    public Dictionary<(ResourceKind Kind, int Number), MultimodalContent> ResourceSnapshot()
    {
        lock (_attachmentsGate)
        {
            return new Dictionary<(ResourceKind Kind, int Number), MultimodalContent>(_resources);
        }
    }

    public void AdvanceImageNumber()
    {
        lock (_attachmentsGate)
        {
            _nextImageNumber = Math.Max(_nextImageNumber, NextImageNumber());
        }
    }

    public void DiscardDrafts(SessionArchive archive, IReadOnlyList<ChatItem> transcript)
    {
        PruneDraftImages(SessionContent.Literal(string.Empty), [], null, archive, transcript, allOrigins: true);
        _resourceDrafts.Clear();
    }

    public void PruneDrafts(SessionContent input, string? origin, IReadOnlyList<SessionContent> queued,
        SessionArchive archive, IReadOnlyList<ChatItem> transcript, bool retainDraftImages)
    {
        _resourceDrafts.Prune(input, origin, queued);
        if (!retainDraftImages)
        {
            PruneDraftImages(input, queued, origin, archive, transcript, allOrigins: false);
        }
    }

    private void PruneDraftImages(SessionContent input, IReadOnlyList<SessionContent> queued, string? origin,
        SessionArchive archive, IReadOnlyList<ChatItem> transcript, bool allOrigins)
    {
        if (_draftImages.Count == 0)
        {
            return;
        }

        var referenced = archive.SnapshotWithReferences(transcript).References;
        var draftNumbers = queued.Append(input).SelectMany(content => content.Attachments)
            .Where(part => part.Kind == ResourceKind.Image).Select(part => part.Number).ToHashSet();
        foreach (var (number, owner) in _draftImages.ToArray())
        {
            if (!allOrigins && owner != origin)
            {
                continue;
            }

            if (draftNumbers.Contains(number))
            {
                continue;
            }

            _draftImages.Remove(number);
            if (!referenced.Contains((ResourceKind.Image, number)))
            {
                lock (_attachmentsGate)
                {
                    _images.Remove(number);
                }
            }
        }
    }

    public bool TryAdd(ResourceKind kind, MultimodalContent content, string? origin, int bytes, out int number) =>
        _resourceDrafts.TryAdd(kind, content, origin, bytes, out number);

    public bool Validate(SessionContent content, string? origin, ResourceLimits limits, out string error) =>
        _resourceDrafts.Validate(content, origin, limits, out error);

    public string SubmissionError(SessionContent content, string? origin, ResourceLimits limits,
        IReadOnlyList<SessionContent> queued, bool forQueue, bool requireOwnedImages)
    {
        if (limits.GetMaximumAttachmentBytes(ResourceKind.Image) == 0)
        {
            var images = ImageSnapshot();
            if (content.Attachments.Any(part => part.Kind == ResourceKind.Image && images.ContainsKey(part.Number)))
            {
                return "The selected model and provider do not support image input. Remove the images or switch to a model that supports them.";
            }
        }

        if (requireOwnedImages && content.Attachments.Any(part => part.Kind == ResourceKind.Image
            && (!OwnsImage(part.Number, origin) || queued.Any(item => item.Attachments.Contains(part)))))
        {
            return "The prompt contains an unavailable image attachment.";
        }

        if (!Validate(content, origin, limits, out var error))
        {
            return error;
        }

        return forQueue ? _resourceDrafts.QueueBudgetError(content, queued) : string.Empty;
    }

    public void MarkQueued(SessionContent content, string? origin) => _resourceDrafts.MarkQueued(content, origin);

    public void Unqueue(SessionContent content) => _resourceDrafts.Unqueue(content);

    public void DiscardQueued() => _resourceDrafts.DiscardQueued();
}
