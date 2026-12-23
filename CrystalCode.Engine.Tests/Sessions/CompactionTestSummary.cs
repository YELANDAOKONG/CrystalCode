namespace CrystalCode.Engine.Tests.Sessions;

internal static class CompactionTestSummary
{
    public static string Create(string detail) =>
        string.Join('\n',
        [
            "## Objective",
            "- Continue the coding work.",
            "",
            "## User Requirements & Constraints",
            "- (none)",
            "",
            "## Technical Context",
            $"- {detail}",
            "",
            "## Decisions & Rationale",
            "- (none)",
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
            "## Implementation Details",
            "- (none)",
            "",
            "## Verification & Evidence",
            "- (none)",
            "",
            "## Known Issues & Risks",
            "- (none)",
            "",
            "## Next Move",
            "1. Continue the task.",
            "2. (none)",
            "3. (none)",
            "",
            "## Relevant Files",
            "- (none)"
        ]);
}
