namespace CrystalCode.Engine.Formatting;

/// <summary>One configured entry as <c>/formatters</c> shows it. It carries no command text.</summary>
internal sealed record FormatterEntryStatus(
    string Name,
    string Kind,
    IReadOnlyList<string> Extensions,
    string State);
