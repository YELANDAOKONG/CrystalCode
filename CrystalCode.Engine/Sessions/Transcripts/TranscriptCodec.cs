using Crystal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;
using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;

namespace CrystalCode.Engine.Sessions.Transcripts;

/// <summary>
/// Converts live transcript items to and from the session document.
/// </summary>
public static class TranscriptCodec
{
    public static List<SessionItemDocument> Write(IEnumerable<ChatItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var documents = new List<SessionItemDocument>();
        foreach (var item in items)
        {
            switch (item)
            {
                case ChatMessage message:
                    documents.Add(WriteMessage(message));
                    break;
                case ToolCall call:
                    documents.Add(
                        new SessionItemDocument
                        {
                            Kind = "tool_call",
                            CallId = call.CallId,
                            Name = call.Name,
                            Arguments = call.Arguments,
                            InputKind = call.InputKind.Value
                        });
                    break;
                case ToolResult result:
                    documents.Add(WriteContent(new SessionItemDocument
                    {
                        Kind = "tool_result",
                        CallId = result.CallId,
                        Status = result.Status.Value
                    }, SessionContent.FromToolResult(result)));
                    break;
                case ChatReasoningItem reasoning:
                    documents.Add(WriteReasoning(reasoning));
                    break;
                default:
                    break;
            }
        }

        return documents;
    }

    private static SessionItemDocument WriteMessage(ChatMessage message)
    {
        var document = new SessionItemDocument { Kind = "message", Role = message.Role.Value };
        return WriteContent(document, SessionContent.FromMessage(message));
    }

    private static SessionItemDocument WriteContent(SessionItemDocument document, SessionContent content)
    {
        if (!content.Attachments.Any() && !content.Text.Contains(AttachmentMarkerText.Prefix))
        {
            document.Text = content.Text;
            return document;
        }

        document.Content =
        [
            .. content.Parts.Select(part => part switch
            {
                SessionTextPart text => new SessionContentPartDocument { Text = text.Text },
                SessionAttachmentPart media => new SessionContentPartDocument
                {
                    AttachmentKind = media.Kind,
                    AttachmentNumber = media.Number
                },
                _ => throw new InvalidOperationException("Unsupported session content part.")
            })
        ];
        return document;
    }

    public static List<ChatItem> Read(IEnumerable<SessionItemDocument> documents, IReadOnlySet<int>? legacyImageNumbers = null)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var items = new List<ChatItem>();
        foreach (var document in documents)
        {
            if (TryRead(document, legacyImageNumbers, out var item))
            {
                items.Add(item);
            }
        }

        return items;
    }

    public static bool HasConversation(IReadOnlyList<ChatItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var item in items)
        {
            if (item is ChatMessage { Role.Value: "user" })
            {
                return true;
            }

            if (CompactionSelection.IsSummary(item))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryRead(SessionItemDocument document, IReadOnlySet<int>? legacyImageNumbers, out ChatItem item)
    {
        item = null!;
        var kind = document.Kind?.Trim().ToLowerInvariant();
        try
        {
            switch (kind)
            {
                case "message":
                    return TryReadMessage(document, legacyImageNumbers, out item);
                case "tool_call":
                    if (string.IsNullOrWhiteSpace(document.CallId)
                        || string.IsNullOrWhiteSpace(document.Name)
                        || document.Arguments is null)
                    {
                        return false;
                    }

                    if (!TryReadInputKind(document.InputKind, out var inputKind))
                    {
                        return false;
                    }

                    // Sessions saved before empty arguments were normalized hold
                    // the empty string for a call with no parameters. Replaying
                    // that to a provider that parses the arguments would fail.
                    item = new ToolCall(
                        document.CallId,
                        document.Name,
                        inputKind == ToolInputKind.Json && string.IsNullOrWhiteSpace(document.Arguments)
                            ? "{}"
                            : document.Arguments,
                        inputKind);
                    return true;
                case "tool_result":
                    if (string.IsNullOrWhiteSpace(document.CallId)
                        || (document.Text is null && document.Content is null))
                    {
                        return false;
                    }

                    var status = string.IsNullOrWhiteSpace(document.Status)
                        ? ToolResultStatus.Success
                        : new ToolResultStatus(document.Status);
                    item = ReadContent(document, legacyImageNumbers).ToToolResult(document.CallId, status);
                    return true;
                case "reasoning":
                    return TryReadReasoning(document, out item);
                default:
                    return false;
            }
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool TryReadMessage(
        SessionItemDocument document,
        IReadOnlySet<int>? legacyImageNumbers,
        out ChatItem item)
    {
        item = null!;
        if (string.IsNullOrWhiteSpace(document.Role))
        {
            return false;
        }

        var role = new ChatRole(document.Role);
        if (document.Content is null && document.Text is null)
        {
            return false;
        }

        item = role == ChatRole.User || document.Content is not null
            ? ReadContent(document, role == ChatRole.User ? legacyImageNumbers : null).ToMessage(role)
            : new ChatMessage(role, document.Text!);
        return true;
    }

    private static SessionContent ReadContent(SessionItemDocument document, IReadOnlySet<int>? legacyImageNumbers)
    {
        if (document.Content is not { } saved)
        {
            var body = document.Text!;
            if (legacyImageNumbers is not null)
            {
                body = AttachmentMarkerText.TagLegacyText(body, legacyImageNumbers);
            }

            return SessionContent.Legacy(body);
        }

        var parts = new List<SessionContentPart>();
        foreach (var part in saved)
        {
            if (part is { Text: { } text, AttachmentKind: null, AttachmentNumber: null })
            {
                parts.Add(new SessionTextPart(text));
            }
            else if (part is { Text: null, AttachmentKind: { } kind, AttachmentNumber: > 0 }
                && ResourceKinds.All.Contains(kind))
            {
                parts.Add(new SessionAttachmentPart(kind, part.AttachmentNumber.Value));
            }
        }

        return new SessionContent(parts);
    }

    private static SessionItemDocument WriteReasoning(ChatReasoningItem reasoning)
    {
        var segments = new List<SessionReasoningSegment>();
        foreach (var segment in reasoning.Content.TextSegments)
        {
            segments.Add(new SessionReasoningSegment
            {
                Text = segment.Text,
                Kind = segment.Kind.Value
            });
        }

        var state = reasoning.Content.State;
        return new SessionItemDocument
        {
            Kind = "reasoning",
            Segments = segments.Count == 0 ? null : segments,
            StateFormat = state?.Format,
            StateData = state is null ? null : Convert.ToBase64String(state.Data.Span)
        };
    }

    private static bool TryReadInputKind(
        string? value,
        out ToolInputKind inputKind)
    {
        if (string.IsNullOrWhiteSpace(value)
            || string.Equals(
                value,
                ToolInputKind.Json.Value,
                StringComparison.OrdinalIgnoreCase))
        {
            inputKind = ToolInputKind.Json;
            return true;
        }

        if (string.Equals(
                value,
                ToolInputKind.Text.Value,
                StringComparison.OrdinalIgnoreCase))
        {
            inputKind = ToolInputKind.Text;
            return true;
        }

        inputKind = null!;
        return false;
    }

    private static bool TryReadReasoning(SessionItemDocument document, out ChatItem item)
    {
        item = null!;
        var segments = new List<ReasoningText>();
        if (document.Segments is not null)
        {
            foreach (var segment in document.Segments)
            {
                if (string.IsNullOrEmpty(segment.Text)
                    || string.IsNullOrWhiteSpace(segment.Kind))
                {
                    continue;
                }

                segments.Add(new ReasoningText(segment.Text, new ReasoningTextKind(segment.Kind)));
            }
        }

        OpaqueReasoningState? state = null;
        if (!string.IsNullOrWhiteSpace(document.StateFormat)
            && !string.IsNullOrWhiteSpace(document.StateData))
        {
            byte[] data;
            try
            {
                data = Convert.FromBase64String(document.StateData);
            }
            catch (FormatException)
            {
                return false;
            }

            if (data.Length == 0)
            {
                return false;
            }

            state = new OpaqueReasoningState(document.StateFormat, data);
        }

        if (segments.Count == 0 && state is null)
        {
            return false;
        }

        item = new ChatReasoningItem(new ReasoningContent(segments, state));
        return true;
    }
}
