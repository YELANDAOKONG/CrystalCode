namespace CrystalCode.Engine.Files;

/// <summary>A provider confirmed that a remote reference in the sent request is missing or expired.</summary>
public sealed class RemoteFileReferenceMissingException : Exception
{
    public RemoteFileReferenceMissingException(int attachmentIndex)
        : base("The provider reported a missing or expired file reference.")
    {
        ArgumentOutOfRangeException.ThrowIfNegative(attachmentIndex);
        AttachmentIndex = attachmentIndex;
    }

    /// <summary>The zero-based index in the attachment list for this request.</summary>
    public int AttachmentIndex { get; }
}
