using CrystalCode.Engine.Tools;

namespace CrystalCode.Engine.Formatting;

/// <summary>
/// What formatting one file did, in the terms a file tool needs to finish its
/// result text. <see cref="FormattedBy"/> is set when a formatter succeeded,
/// whether or not it changed the file.
/// </summary>
internal sealed record FormatOutcome(
    string? FormattedBy,
    bool Changed,
    IReadOnlyList<string> Failures)
{
    public static FormatOutcome None { get; } = new(null, false, []);

    /// <summary>
    /// A changed file has different line numbers than the excerpt a tool
    /// would show, so the tool leaves the excerpt out and says so.
    /// </summary>
    public string? ChangedNote => Changed
        ? $"Formatted with {FormattedBy}. Read the file again before editing it further."
        : null;

    /// <summary>One line for each failed formatter. Empty when none failed or failures are not reported.</summary>
    public string FailureNotes => string.Join(ToolOutputText.LineSeparator, Failures);

    /// <summary>The changed note, then the failure lines, for a tool that leaves its excerpt out.</summary>
    public string Notes() =>
        string.Join(
            ToolOutputText.LineSeparator,
            new[] { ChangedNote }.Concat(Failures).OfType<string>());
}
