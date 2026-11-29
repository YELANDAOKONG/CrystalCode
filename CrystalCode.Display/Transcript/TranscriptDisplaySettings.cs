namespace CrystalCode.Display.Transcript;

public sealed record TranscriptDisplaySettings(
    AutoFoldMode ToolCalls = AutoFoldMode.Off,
    AutoFoldMode Thinking = AutoFoldMode.Off,
    AutoFoldMode Process = AutoFoldMode.Off,
    bool ReopenOnNewReply = false)
{
    public static TranscriptDisplaySettings Default { get; } = new();
}
