using Crystal.Multimodal;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions;

/// <summary>The held attachments selected for one outgoing model request.</summary>
internal sealed record RequestAttachments(
    IDictionary<int, ImageAttachment> Images,
    IReadOnlyDictionary<(ResourceKind Kind, int Number), MultimodalContent>? Resources = null);
