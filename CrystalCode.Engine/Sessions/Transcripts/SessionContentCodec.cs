using System.Collections.Immutable;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions.Transcripts;

/// <summary>Restores ordered content from transcripts written with attachment markers.</summary>
internal static class SessionContentCodec
{
    public static ImmutableArray<SessionContentPart> DecodeLegacy(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Contains(AttachmentMarkerText.Prefix))
        {
            return [new SessionTextPart(text)];
        }

        var parts = ImmutableArray.CreateBuilder<SessionContentPart>();
        var resourceReferences = new HashSet<(ResourceKind Kind, int Number)>();
        var cursor = 0;
        foreach (var (match, kind, number) in AttachmentMarkerText.Matches(text))
        {
            // The legacy projection sent each non-image resource once per message.
            if (kind != ResourceKind.Image && !resourceReferences.Add((kind, number)))
            {
                continue;
            }

            if (match.Index > cursor)
            {
                parts.Add(new SessionTextPart(AttachmentMarkerText.Display(text[cursor..match.Index])));
            }

            parts.Add(new SessionAttachmentPart(kind, number));
            cursor = match.Index + match.Length;
        }

        if (cursor < text.Length || parts.Count == 0)
        {
            parts.Add(new SessionTextPart(AttachmentMarkerText.Display(text[cursor..])));
        }

        return parts.ToImmutable();
    }
}
