using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Home;

/// <summary>Validates session media and prepares attachment references for the destination.</summary>
internal sealed class SessionConversionMedia(
    CrystalHome sourceHome, CrystalHome destinationHome, bool sharedMedia, bool dryRun)
{
    private readonly AttachmentBlobStore _source = new(sourceHome);
    private readonly AttachmentBlobStore _destination = new(destinationHome);

    public void Prepare(SessionDocument document)
    {
        document.Attachments = PrepareAttachments(document.Attachments, "Parent session");
        if (document.Children is null)
        {
            throw new InvalidDataException("The child session list is missing.");
        }

        for (var index = 0; index < document.Children.Count; index++)
        {
            var child = document.Children[index]
                ?? throw new InvalidDataException($"Child session {index + 1} is missing.");
            document.Children[index] = child with
            {
                Attachments = [.. PrepareAttachments(child.Attachments, $"Child session {index + 1}")]
            };
        }
    }

    private List<SessionAttachmentDocument> PrepareAttachments(
        IEnumerable<SessionAttachmentDocument>? attachments, string scope)
    {
        if (attachments is null)
        {
            throw new InvalidDataException($"{scope} has no attachment list.");
        }

        var prepared = new List<SessionAttachmentDocument>();
        var numbers = new HashSet<(ResourceKind Kind, int Number)>();
        foreach (var attachment in attachments)
        {
            if (attachment is null || attachment.Number <= 0 || string.IsNullOrWhiteSpace(attachment.MimeType)
                || !ResourceKinds.All.Contains(attachment.Kind))
            {
                throw new InvalidDataException($"{scope} contains invalid attachment metadata.");
            }

            var label = $"{scope} {ResourceKinds.Word(attachment.Kind)} attachment {attachment.Number}";
            if (!numbers.Add((attachment.Kind, attachment.Number)))
            {
                throw new InvalidDataException($"{label} is duplicated.");
            }

            prepared.Add(PrepareAttachment(attachment, attachment.MimeType, label));
        }

        return prepared;
    }

    private SessionAttachmentDocument PrepareAttachment(
        SessionAttachmentDocument attachment, string mimeType, string label)
    {
        if (attachment.Data is { } inline)
        {
            if (inline.Length == 0 || inline.Length > ResourceFile.MaximumBytes
                || !ResourceFile.MatchesMimeType(attachment.Kind, mimeType, inline))
            {
                throw new InvalidDataException($"{label} has invalid inline data.");
            }

            return Store(attachment, mimeType, inline);
        }

        if (attachment.ContentHash is not null)
        {
            if (!_source.TryLoad(attachment.Kind, attachment.ContentHash, mimeType, out var data))
            {
                throw new InvalidDataException($"{label} has missing or invalid media.");
            }

            return sharedMedia ? attachment : Store(attachment, mimeType, data);
        }

        if (attachment.Kind == ResourceKind.Image && SessionMapper.ReadImage(attachment, mimeType, data: null) is not null)
        {
            return attachment;
        }

        throw new InvalidDataException($"{label} has no valid content.");
    }

    private SessionAttachmentDocument Store(SessionAttachmentDocument attachment, string mimeType, byte[] data) =>
        dryRun ? attachment : attachment with
        {
            ContentHash = _destination.Store(attachment.Kind, data, mimeType),
            Data = null,
            Uri = null
        };
}
