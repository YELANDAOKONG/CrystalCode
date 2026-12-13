using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Engine.Tools.Todos;

using Xunit;
using CrystalCode.Terminal;

namespace CrystalCode.Tests.Terminal;

public sealed class ProgressTextTests
{
    [Fact]
    public void Running_UsesCommandCaptionForBash()
    {
        Assert.Equal("Running Command", ProgressText.Running(BashTool.ToolName));
    }

    [Theory]
    [InlineData(BackgroundBashStartTool.ToolName, "Starting Background Command")]
    [InlineData(BackgroundBashStatusTool.ToolName, "Checking Background Command")]
    [InlineData(BackgroundBashLogsTool.ToolName, "Reading Background Logs")]
    [InlineData(BackgroundBashStopTool.ToolName, "Stopping Background Command")]
    public void Running_MapsBackgroundBashTools(string name, string expected)
    {
        Assert.Equal(expected, ProgressText.Running(name));
    }

    [Theory]
    [InlineData(ReadTool.ToolName, "Reading")]
    [InlineData(ListTool.ToolName, "Listing")]
    [InlineData(TreeTool.ToolName, "Listing")]
    [InlineData(EditTool.ToolName, "Editing")]
    [InlineData(WriteTool.ToolName, "Writing File")]
    [InlineData(ApplyPatchTool.ToolName, "Applying Patch")]
    [InlineData(GrepTool.ToolName, "Searching")]
    [InlineData(SearchTool.ToolName, "Searching")]
    [InlineData(TodoWriteTool.ToolName, "Updating Todos")]
    [InlineData(TodoReadTool.ToolName, "Reading Todos")]
    public void Running_MapsKnownTools(string name, string expected)
    {
        Assert.Equal(expected, ProgressText.Running(name));
    }

    [Fact]
    public void Calling_TitleCasesTheTool()
    {
        Assert.Equal("Calling TodoWrite", ProgressText.Calling("todowrite"));
        Assert.Equal("Calling TodoRead", ProgressText.Calling("todoread"));
    }

    [Fact]
    public void Retrying_UsesElapsedCaption()
    {
        Assert.Equal(
            "Retrying In 8s (Attempt 2)",
            ProgressText.Retrying(2, TimeSpan.FromSeconds(8)));
        Assert.Equal(
            "Retrying In 1s (Attempt 1)",
            ProgressText.Retrying(1, TimeSpan.FromMilliseconds(1)));
        Assert.Equal("Retrying (Attempt 1)", ProgressText.Retrying(1, TimeSpan.Zero));
        Assert.Equal("Retrying (Attempt 3)", ProgressText.Retrying(3, TimeSpan.FromSeconds(-5)));
    }

    [Fact]
    public void Running_UnknownToolKeepsToken()
    {
        Assert.Equal("Running: Custom Tool", ProgressText.Running("custom_tool"));
    }
}
