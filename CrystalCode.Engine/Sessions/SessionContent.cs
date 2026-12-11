using System.Collections.Immutable;
using System.Runtime.CompilerServices;

using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Sessions.Transcripts;

namespace CrystalCode.Engine.Sessions;

/// <summary>Ordered literal text and attachment references for a session message.</summary>
public sealed class SessionContent
{
    // Crystal's text-only items are sealed. The live context and archive
    // share their immutable instances, so retain the typed parts by instance.
    private static readonly ConditionalWeakTable<ChatItem, SessionContent> ItemContents = new();

    public SessionContent(IEnumerable<SessionContentPart> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        Parts = [.. parts];
        if (Parts.Any(part => part is null))
        {
            throw new ArgumentException("Message parts cannot be null.", nameof(parts));
        }

        Text = string.Concat(Parts.OfType<SessionTextPart>().Select(part => part.Text));
    }

    public ImmutableArray<SessionContentPart> Parts { get; }

    public string Text { get; }

    internal IEnumerable<SessionAttachmentPart> Attachments => Parts.OfType<SessionAttachmentPart>();

    internal bool IsEmpty => string.IsNullOrWhiteSpace(Text) && !Attachments.Any();

    internal static SessionContent Literal(string text) => new([new SessionTextPart(text)]);

    internal static SessionContent Legacy(string text) => new(SessionContentCodec.DecodeLegacy(text));

    public static SessionContent FromMessage(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return ItemContents.TryGetValue(message, out var content)
            ? content
            : message.Role == ChatRole.User ? Legacy(message.Text) : Literal(message.Text);
    }

    public static SessionContent FromToolResult(ToolResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return ItemContents.TryGetValue(result, out var content) ? content : Legacy(result.Text);
    }

    internal static bool TryGet(ChatItem item, out SessionContent content) =>
        ItemContents.TryGetValue(item, out content!);

    internal ChatMessage ToMessage(ChatRole role)
    {
        var message = new ChatMessage(role, Text);
        ItemContents.Add(message, this);
        return message;
    }

    internal ToolResult ToToolResult(string callId, ToolResultStatus status)
    {
        var result = new ToolResult(callId, Text, status);
        ItemContents.Add(result, this);
        return result;
    }

    /// <summary>Projects content for a front end that still uses composer markers.</summary>
    public string ToLegacyText() => string.Concat(Parts.Select(part => part switch
    {
        SessionTextPart text => text.Text.Replace(AttachmentMarkerText.Prefix.ToString(), string.Empty, StringComparison.Ordinal),
        SessionAttachmentPart attachment => AttachmentMarkerText.Tag(attachment.Kind, attachment.Number),
        _ => throw new InvalidOperationException("Unsupported session content part.")
    }));

    internal string ToModelText() => string.Concat(Parts.Select(part => part switch
    {
        SessionTextPart text => text.Text,
        SessionAttachmentPart attachment => AttachmentMarkerText.Tag(attachment.Kind, attachment.Number)[1..],
        _ => throw new InvalidOperationException("Unsupported session content part.")
    }));

    internal SessionContent Append(SessionContent next, string separator) =>
        new([.. Parts, new SessionTextPart(separator), .. next.Parts]);
}
