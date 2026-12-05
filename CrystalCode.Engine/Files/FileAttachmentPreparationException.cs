namespace CrystalCode.Engine.Files;

/// <summary>Preparing an attachment failed before a model request could use it.</summary>
public sealed class FileAttachmentPreparationException : Exception
{
    internal FileAttachmentPreparationException(int attachmentIndex, Exception innerException)
        : base("The model request attachment could not be prepared.", innerException)
    {
        AttachmentIndex = attachmentIndex;
    }

    /// <summary>The zero-based index in the attachment list for this request.</summary>
    public int AttachmentIndex { get; }
}
