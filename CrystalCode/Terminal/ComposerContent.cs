using System.Text;

using CrystalCode.Display.Composer;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Terminal;

internal static class ComposerContent
{
    public static ComposerDraft ToDraft(SessionContent content)
    {
        var offset = 0;
        var attachments = new List<ComposerAttachment>();
        foreach (var part in content.Parts)
        {
            switch (part)
            {
                case SessionTextPart text:
                    offset += text.Text.Length;
                    break;
                case SessionAttachmentPart attachment:
                    attachments.Add(new ComposerAttachment(offset, ResourceKinds.Title(attachment.Kind), attachment.Number));
                    break;
                default:
                    throw new InvalidOperationException("Unsupported session content part.");
            }
        }

        return new ComposerDraft(content.Text, [.. attachments]);
    }

    public static SessionContent ToSession(ComposerDraft draft)
    {
        var parts = new List<SessionContentPart>();
        var offset = 0;
        foreach (var attachment in draft.Attachments)
        {
            if (attachment.Offset > offset)
            {
                parts.Add(new SessionTextPart(draft.Text[offset..attachment.Offset]));
            }

            if (!ResourceKinds.TryParse(attachment.Kind, out var kind))
            {
                throw new InvalidOperationException("Unknown attachment kind.");
            }

            parts.Add(new SessionAttachmentPart(kind, attachment.Number));
            offset = attachment.Offset;
        }

        if (offset < draft.Text.Length)
        {
            parts.Add(new SessionTextPart(draft.Text[offset..]));
        }

        return new SessionContent(parts);
    }

    public static string SentText(SessionContent content) =>
        string.IsNullOrWhiteSpace(content.Text) && content.Parts.Any(static part => part is SessionAttachmentPart)
            ? string.Empty : content.Text;

    public static string Display(SessionContent content)
    {
        var text = new StringBuilder();
        foreach (var part in content.Parts)
        {
            switch (part)
            {
                case SessionTextPart literal:
                    text.Append(literal.Text);
                    break;
                case SessionAttachmentPart attachment:
                    text.Append('[').Append(ResourceKinds.Title(attachment.Kind)).Append(" #").Append(attachment.Number).Append(']');
                    break;
                default:
                    throw new InvalidOperationException("Unsupported session content part.");
            }
        }

        return text.ToString();
    }
}
