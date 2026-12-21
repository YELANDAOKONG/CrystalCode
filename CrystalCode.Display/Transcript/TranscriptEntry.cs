using System.Collections.Immutable;
using CrystalCode.Display.Composer;
using Spectre.Console.Rendering;

namespace CrystalCode.Display.Transcript;

/// <summary>
/// One committed transcript block.
/// </summary>
public sealed record TranscriptEntry(
    TranscriptKind Kind,
    string Text,
    IRenderable? Widget = null,
    string? ToolName = null,
    bool Review = false,
    string? CallId = null)
{
    internal int ChildNoteCount { get; init; }
    internal string? ReportTitle { get; init; }
    internal string? Markdown { get; init; }
    internal ImmutableArray<ComposerAttachment> Attachments { get; init; } = [];
}
