namespace CrystalCode.Engine.Tests.Sessions;

internal static class CompactionTestSummary
{
    public static string Create(string detail) =>
        string.Join('\n',
        [
            "## Objective",
            "- Continue the coding work.",
            "",
            "## Important Details",
            $"- {detail}",
            "",
            "## Work State",
            "### Completed",
            "- Reviewed earlier work.",
            "",
            "### Active",
            "- Continue the task.",
            "",
            "### Blocked",
            "- (none)",
            "",
            "## Next Move",
            "1. Continue the task.",
            "2. (none)",
            "",
            "## Relevant Files",
            "- (none)"
        ]);
}
