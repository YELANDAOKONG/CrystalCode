using CrystalCode.Engine.Prompts;

using Xunit;

namespace CrystalCode.Engine.Tests.Prompts;

public sealed class CompactionPromptTests
{
    [Fact]
    public void RequiresDefaultStructure_ExaminesTheTemplateAndItsAttachments()
    {
        Assert.False(CompactionPrompt.RequiresDefaultStructure("{{conversation}}", ["{{todos_section}}"]));
        Assert.True(CompactionPrompt.RequiresDefaultStructure(CompactionPrompt.UserTemplate, []));
        Assert.True(CompactionPrompt.RequiresDefaultStructure("{{conversation}}", ["{{OUTPUT_TEMPLATE}}"]));
    }

    [Fact]
    public void OutputTemplateText_ContainsStableRules()
    {
        var text = CompactionPrompt.OutputTemplateText;

        Assert.Contains("Keep every section and subsection, even when empty.", text, StringComparison.Ordinal);
        Assert.Contains("Preserve exact file paths", text, StringComparison.Ordinal);
        Assert.Contains("Never claim that code was changed, a test passed, or an issue was resolved", text, StringComparison.Ordinal);
        Assert.Contains("Record failed approaches and their outcomes", text, StringComparison.Ordinal);
        Assert.Contains("Base Next Move on the user's latest request", text, StringComparison.Ordinal);
        Assert.Contains("Do not expand the authorized scope.", text, StringComparison.Ordinal);
        Assert.Contains("Do not include secrets", text, StringComparison.Ordinal);
        Assert.Contains("Do not mention the summary process", text, StringComparison.Ordinal);
    }

    [Fact]
    public void OutputTemplateText_UsesExpectedHeadingOrder()
    {
        var headings = CompactionPrompt.OutputTemplateText
            .ReplaceLineEndings("\n")
            .Split('\n')
            .Where(line => line.StartsWith('#'));

        Assert.Equal(
            [
                "## Objective",
                "## User Requirements & Constraints",
                "## Technical Context",
                "## Decisions & Rationale",
                "## Work State",
                "### Completed",
                "### Active",
                "### Blocked",
                "## Implementation Details",
                "## Verification & Evidence",
                "## Known Issues & Risks",
                "## Next Move",
                "## Relevant Files"
            ],
            headings);
    }

    [Fact]
    public void CreateUserContext_WithoutPreviousSummary_TasksAFreshSummary()
    {
        var context = CompactionPrompt.CreateUserContext("turn one", "No todos.", previousSummary: null);

        Assert.Equal("turn one", context.Conversation);
        Assert.Equal(string.Empty, context.PriorSummarySection);
        Assert.Equal(string.Empty, context.TodosSection);
        Assert.Contains("Create a new anchored summary", context.SummaryTask, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateUserContext_WithPreviousSummary_FoldsItAndKeepsTodos()
    {
        var context = CompactionPrompt.CreateUserContext("turn one", "1. Ship the fix.", "Old summary body.");

        Assert.Contains("<prior-summary>", context.PriorSummarySection, StringComparison.Ordinal);
        Assert.Contains("Old summary body.", context.PriorSummarySection, StringComparison.Ordinal);
        Assert.Contains("conversation wins", context.PriorSummarySection, StringComparison.Ordinal);
        Assert.Equal(string.Empty, context.SummaryTask);
        Assert.Contains("Carry each unfinished one", context.TodosSection, StringComparison.Ordinal);
    }
}
