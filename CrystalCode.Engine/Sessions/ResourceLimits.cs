using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Sessions;

internal sealed class ResourceLimits(HarnessSettings settings, IStreamingMultimodalChatClient? multimodalClient, bool acceptsImages)
{
    private bool AcceptsResourceInput(ResourceKind kind) =>
        multimodalClient is { } client && ResourceKinds.AcceptsInline(kind, settings.ActiveModel, client.Capabilities);

    /// <summary>Maximum draft attachment size for the currently selected model and modality.</summary>
    public int GetMaximumAttachmentBytes(ResourceKind kind)
    {
        if (kind == ResourceKind.Image)
        {
            return acceptsImages ? ResourceFile.MaximumBytes : 0;
        }

        if (!AcceptsResourceInput(kind))
        {
            return 0;
        }

        var uploadLimit = (multimodalClient as IMultimodalFileUploadClient)?.GetMaximumSessionUploadBytes(ResourceKinds.Modality(kind));
        return (int)Math.Clamp(uploadLimit ?? ResourceFile.MaximumBytes,
            ResourceFile.MaximumBytes, ResourceKinds.MaximumSessionUploadBytes);
    }
}
