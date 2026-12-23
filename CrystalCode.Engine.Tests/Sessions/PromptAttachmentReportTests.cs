using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class PromptAttachmentReportTests
{
    [Fact]
    public void Create_NumbersActiveAndForcedRowsAndShowsWinningSource()
    {
        var resolution = Resolution(
        [
            new PromptAttachmentEntry("beta", "Beta", "Second\r\nline", PromptAttachmentSource.Workspace, true, true, 0),
            new PromptAttachmentEntry("gamma", "gamma", "", PromptAttachmentSource.Home, true, true, 1),
            new PromptAttachmentEntry("delta", "delta", "", PromptAttachmentSource.Home, false, true, null),
            new PromptAttachmentEntry("alpha", "alpha", string.Empty, PromptAttachmentSource.Home, false, false, null)
        ]);

        var report = PromptAttachmentReport.Create(resolution, enabled: true, forcedNames: ["gamma", "delta"]);

        Assert.Equal("Prompt Attachments", report.Title);
        Assert.Equal(["Process", "On"], report.Blocks[0].Rows[0]);
        Assert.Equal(["Active", "3 of 4"], report.Blocks[0].Rows[1]);
        Assert.Collection(report.Blocks[1].Rows,
            row => Assert.Equal(["1", "beta", "Active", "Workspace"], row),
            row => Assert.Equal(["2", "gamma", "Forced", "Home"], row),
            row => Assert.Equal(["3", "delta", "Forced", "Home"], row),
            row => Assert.Equal(["-", "alpha", "Disabled", "Home"], row));
        Assert.Equal(["beta", "Beta: Second line"], Assert.Single(report.Blocks[2].Rows));
        Assert.Equal("beta, gamma, delta", PromptAttachmentReport.ActiveSummary(resolution));
    }

    [Fact]
    public void Create_DistinguishesAnInactiveManifestFromADisabledOne()
    {
        var resolution = Resolution(
        [
            new PromptAttachmentEntry("alpha", "alpha", "", PromptAttachmentSource.Home, true, false, 0),
            new PromptAttachmentEntry("beta", "beta", "", PromptAttachmentSource.Home, false, false, null)
        ]);

        var report = PromptAttachmentReport.Create(resolution, enabled: false, forcedNames: []);

        Assert.Equal(["Process", "Off"], report.Blocks[0].Rows[0]);
        Assert.Equal(["Active", "0 of 2"], report.Blocks[0].Rows[1]);
        Assert.Equal(["-", "alpha", "Inactive", "Home"], report.Blocks[1].Rows[0]);
        Assert.Equal(["-", "beta", "Disabled", "Home"], report.Blocks[1].Rows[1]);
    }

    [Fact]
    public void Create_ShowsAnExplicitEmptyState()
    {
        var resolution = Resolution([]);
        var report = PromptAttachmentReport.Create(resolution, enabled: true, forcedNames: []);

        Assert.Equal(["Active", "0 of 0"], report.Blocks[0].Rows[1]);
        Assert.Equal("No prompt attachments found.", Assert.Single(report.Blocks[1].Lines));
        Assert.Equal(string.Empty, PromptAttachmentReport.ActiveSummary(resolution));
    }

    private static PromptResolution Resolution(IReadOnlyList<PromptAttachmentEntry> attachments) =>
        new(
            new PromptSet("work", "plan", "review", string.Empty),
            PromptSetNames.Default,
            [],
            PromptSource.BuiltIn,
            PromptSource.BuiltIn,
            PromptSource.BuiltIn,
            [],
            attachments,
            []);
}
