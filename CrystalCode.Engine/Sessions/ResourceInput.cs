using Crystal.Multimodal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Sessions;

internal sealed class ResourceInput(SessionResources resources, Workspace workspace, ResourceLimits limits, string? origin)
{
    public bool TryAttachImageFile(string path, out ImageAttachment? image, out string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        image = null;
        if (limits.GetMaximumAttachmentBytes(ResourceKind.Image) == 0)
        {
            error = "The selected model and provider do not support image input.";
            return false;
        }

        if (!TryLoadImageFile(path, out var loaded, out _, out error))
        {
            return false;
        }

        resources.StageImage(loaded.Number, origin);
        image = loaded;
        return true;
    }

    private static string AttachmentTooLarge(ResourceKind kind, int limit) =>
        limit == ResourceFile.MaximumBytes
            ? $"The {ResourceKinds.Word(kind)} file exceeds the 20 MiB host limit."
            : FormattableString.Invariant($"The {ResourceKinds.Word(kind)} file exceeds the attachment limit of {limit} bytes.");

    /// <summary>Stages validated media bytes for the caller's draft.</summary>
    public bool TryAttachResource(
        ResourceKind kind,
        ReadOnlyMemory<byte> bytes,
        string? fileName,
        out (int Number, string MimeType) attachment,
        out string error)
    {
        attachment = default;
        if (kind == ResourceKind.Image)
        {
            if (!TryAttachImage(bytes, out var image, out error) || image is null)
            {
                return false;
            }

            attachment = (image.Number, image.MimeType);
            return true;
        }

        var name = ResourceKinds.Word(kind);
        var limit = limits.GetMaximumAttachmentBytes(kind);
        if (limit == 0)
        {
            error = $"The selected model and provider do not support {name} input through this attachment path.";
            return false;
        }

        if (bytes.IsEmpty || bytes.Length > limit)
        {
            error = bytes.IsEmpty ? $"The {name} file is empty." : AttachmentTooLarge(kind, limit);
            return false;
        }

        try
        {
            var content = ResourceFile.FromBytes(kind, bytes, AttachmentFileName(kind, fileName));
            return StageResource(kind, content, bytes.Length, out attachment, out error);
        }
        catch (ResourceInputException exception)
        {
            error = exception.Message;
            return false;
        }
    }

    /// <summary>Stages a local audio, video, or document file after applying the workspace path checks.</summary>
    public (SessionAttachmentPart? Attachment, string Error) TryAttachResourceFile(ResourceKind kind, string path)
    {
        var name = ResourceKinds.Word(kind);
        var limit = limits.GetMaximumAttachmentBytes(kind);
        if (kind == ResourceKind.Image || limit == 0)
        {
            return (null, $"The selected model and provider do not support {name} input through this attachment path.");
        }

        if (Workspace.IsCredentialPath(path))
        {
            return (null, "Reading credential paths is not allowed.");
        }

        if (!workspace.TryResolveExistingFile(path, out var fullPath, out var error))
        {
            return (null, error);
        }

        if (Workspace.IsCredentialPath(fullPath))
        {
            return (null, "Reading credential paths is not allowed.");
        }

        try
        {
            using var stream = ResourceFile.Open(fullPath);
            var length = stream.Length;
            if (length == 0 || length > limit)
            {
                return (null, length == 0 ? $"The {name} file is empty." : AttachmentTooLarge(kind, limit));
            }

            var bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
            {
                return (null, ResourceFile.Changed(kind).Message);
            }

            var resource = ResourceFile.FromBytes(kind, bytes, AttachmentFileName(kind, fullPath));
            return StageResource(kind, resource, (int)length, out var attachment, out error)
                ? (new SessionAttachmentPart(kind, attachment.Number), string.Empty) : (null, error);
        }
        catch (ResourceInputException exception)
        {
            return (null, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, $"The {name} file could not be read.");
        }
    }

    private bool StageResource(
        ResourceKind kind,
        MultimodalContent content,
        int bytes,
        out (int Number, string MimeType) attachment,
        out string error)
    {
        if (!resources.TryAdd(kind, content, origin, bytes, out var number))
        {
            attachment = default;
            error = "Too many resource attachments are waiting to be sent.";
            return false;
        }

        var (mimeType, _, _) = ResourceFile.InlineDetails(content);
        attachment = (number, mimeType);
        error = string.Empty;
        return true;
    }

    private static string AttachmentFileName(ResourceKind kind, string? path)
    {
        var name = Path.GetFileName(path);
        return string.IsNullOrWhiteSpace(name) ? ResourceKinds.Word(kind) : name;
    }

    public bool TryLoadImageFile(string argument, out ImageAttachment image, out string path, out string error)
    {
        image = null!;
        if (!workspace.TryResolveExistingFile(argument, out path, out error))
        {
            return false;
        }

        try
        {
            image = ImageAttachment.Load(path, resources.ReserveImageNumber());
            resources.AddImage(image);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or ArgumentException
            or NotSupportedException)
        {
            error = "Image attachment failed  " + exception.Message;
            return false;
        }
    }

    public bool TryAttachImage(
        ReadOnlyMemory<byte> data,
        out ImageAttachment? image,
        out string error)
    {
        image = null;
        error = string.Empty;
        if (limits.GetMaximumAttachmentBytes(ResourceKind.Image) == 0)
        {
            error = "The selected model and provider do not support image input.";
            return false;
        }

        if (data.IsEmpty)
        {
            error = "The image is empty.";
            return false;
        }

        if (data.Length > ImageAttachment.MaximumBytes)
        {
            error = "The image exceeds the 20 MiB host limit.";
            return false;
        }

        var mimeType = ImageFormat.DetectMimeType(data.Span);
        if (mimeType is null)
        {
            error = "The image is not a supported PNG, JPEG, GIF, or WebP image.";
            return false;
        }

        image = new ImageAttachment(resources.ReserveImageNumber(), mimeType, data);
        resources.AddImage(image);
        resources.StageImage(image.Number, origin);
        return true;
    }
}
