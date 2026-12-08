namespace CrystalCode.Engine.Configuration;

/// <summary>
/// Status-bar label for a set context budget. An unset budget is blank.
/// </summary>
internal static class ContextStatus
{
    public static string For(int? contextWindow) =>
        contextWindow is int window ? "Context " + ContextWindowSelection.Format(window) : string.Empty;
}
