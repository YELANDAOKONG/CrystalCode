using System.Text.Json;

using Crystal.Chat;

namespace CrystalCode.Engine.Events;

/// <summary>
/// Plain error text for the transcript.
/// </summary>
public sealed record ErrorWritten(string Text) : SessionEvent
{
    private const string ArchivePrefix = "## Turn failed\n";

    /// <summary>Whether this host-authored error belongs to the conversation.</summary>
    public bool TurnFailure { get; init; }

    /// <summary>Structured request facts when this error represents a failed turn.</summary>
    public TurnFailureDetails? Failure { get; init; }

    internal ChatMessage ToArchiveMessage() => new(
        ChatRole.System,
        ArchivePrefix + JsonSerializer.Serialize(Failure ?? new TurnFailureDetails(Text, null, null, Text)));

    public static TurnFailureDetails? ArchivedTurnFailure(ChatItem item)
    {
        if (item is not ChatMessage message
            || message.Role != ChatRole.System
            || !message.Text.StartsWith(ArchivePrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var archived = message.Text[ArchivePrefix.Length..];
        try
        {
            return JsonSerializer.Deserialize<TurnFailureDetails>(archived)
                ?? new TurnFailureDetails(archived, null, null, archived);
        }
        catch (JsonException)
        {
            return new TurnFailureDetails(archived, null, null, archived);
        }
    }
}
