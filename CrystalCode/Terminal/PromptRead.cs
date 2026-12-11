using CrystalCode.Engine.Sessions;

namespace CrystalCode.Terminal;

/// <summary>One structured prompt submission or the end of the active turn.</summary>
public sealed record PromptRead(SessionContent Content, bool TurnEnded)
{
    public bool IsQuickPrompt { get; init; }

    public static PromptRead Ended { get; } = new(SessionContent.Literal(string.Empty), true);
}
