using CrystalCode.Engine.Sessions;

namespace CrystalCode.Bridge.Prompts;

/// <summary>The staged attachment reference or the reason staging failed.</summary>
internal sealed record PromptAttachmentResult(SessionAttachmentPart? Attachment, string Error);
