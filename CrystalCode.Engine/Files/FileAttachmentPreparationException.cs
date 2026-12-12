using CrystalCode.Plugins.Clients;

namespace CrystalCode.Engine.Files;

/// <summary>Preparing an attachment failed before a model request could use it.</summary>
public sealed class FileAttachmentPreparationException : Exception
{
    internal FileAttachmentPreparationException(int attachmentIndex, Exception innerException)
        : base(Describe(innerException), innerException)
    {
        AttachmentIndex = attachmentIndex;
    }

    /// <summary>The zero-based index in the attachment list for this request.</summary>
    public int AttachmentIndex { get; }

    private static string Describe(Exception cause) => cause switch
    {
        ChatProviderException { StatusCode: 401 or 403 }
            or ChatProviderException { ErrorCode: "API_KEY_INVALID" or "API_KEY_EXPIRED" or "API_KEY_SERVICE_BLOCKED" } =>
            "The provider rejected the credentials or permissions for the file upload.",
        ChatProviderException { StatusCode: 429 } =>
            "The provider's file upload quota or rate limit was reached.",
        TimeoutException or ChatProviderException { StatusCode: 408 or 504 } =>
            "The file upload or processing timed out.",
        _ => "The model request attachment could not be prepared."
    };
}
