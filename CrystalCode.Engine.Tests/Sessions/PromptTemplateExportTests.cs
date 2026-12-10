using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Exports;
using CrystalCode.Engine.Tests.Tools;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class PromptTemplateExportTests
{
    [Fact]
    public void Write_WritesBuiltInTemplatesWithPlaceholders()
    {
        using var workspace = new TemporaryWorkspace();
        var directory = Path.Combine(workspace.Path, "prompt-export");

        var written = PromptTemplateExport.Write(directory);

        Assert.Equal(24, written.Count);
        foreach (var name in new[] { "image", "audio", "video", "document" })
        {
            var system = Path.Combine(directory, name + ".system.md");
            var user = Path.Combine(directory, name + ".user.md");
            Assert.Contains(system, written);
            Assert.Contains(user, written);
            Assert.Contains("{{env}}", File.ReadAllText(system), StringComparison.Ordinal);
            Assert.Equal("{{question}}", File.ReadAllText(user));
        }
        Assert.Equal(PursuePrompt.SystemText, File.ReadAllText(Path.Combine(directory, "pursue.system.md")));
        Assert.Equal(PursuePrompt.ContinueTemplate, File.ReadAllText(Path.Combine(directory, "pursue.continue.md")));
        Assert.Equal(
            ExtendedApprovalPrompt.SystemText,
            File.ReadAllText(Path.Combine(directory, "review.extended.md")));
        Assert.Contains(
            "{{primary_review}}",
            File.ReadAllText(Path.Combine(directory, "review.extended.user.md")),
            StringComparison.Ordinal);
        var work = File.ReadAllText(Path.Combine(directory, "work.md"));
        Assert.Contains("{{env}}", work, StringComparison.Ordinal);
        Assert.Equal(WorkPrompt.Text, work);
        Assert.Contains("{{conversation}}", File.ReadAllText(Path.Combine(directory, "review.user.md")), StringComparison.Ordinal);
        Assert.Contains("{{prior_summary_section}}", File.ReadAllText(Path.Combine(directory, "compaction.user.md")), StringComparison.Ordinal);
        var guide = File.ReadAllText(Path.Combine(directory, "placeholders.md"));
        foreach (var name in PromptPlaceholder.All)
        {
            Assert.Contains("{{" + name + "}}", guide, StringComparison.Ordinal);
        }
        Assert.Contains("New conversation", File.ReadAllText(Path.Combine(directory, "topic.md")), StringComparison.Ordinal);
        Assert.Equal(
            AgentGeneralPrompt.Text,
            File.ReadAllText(Path.Combine(directory, "agents", "general.md")));
        Assert.Equal(
            AgentWorkPrompt.Text,
            File.ReadAllText(Path.Combine(directory, "agents", "work.md")));
        Assert.Equal(
            AgentPlanPrompt.Text,
            File.ReadAllText(Path.Combine(directory, "agents", "plan.md")));
    }
}
