using System.Collections.Immutable;

namespace CrystalCode.Display.Composer;

/// <summary>A snapshot of the editable text and its ordered attachments.</summary>
public sealed record ComposerDraft(string Text, ImmutableArray<ComposerAttachment> Attachments)
{
    public static ComposerDraft Literal(string text) => new(text, []);
}
