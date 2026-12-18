using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class PreferenceCommandsTests
{
    private static (PreferenceCommands Commands, FakeSettingsHost Host) Create()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());
        return (new PreferenceCommands(host), host);
    }

    [Fact]
    public void ChangeEstimatedTokens_TogglesWithNoArgumentAndAcceptsOnOff()
    {
        var (commands, host) = Create();
        var before = host.Settings.EstimatedTokens;

        commands.ChangeEstimatedTokens(string.Empty);
        Assert.Equal(!before, host.Settings.EstimatedTokens);

        commands.ChangeEstimatedTokens("off");
        Assert.False(host.Settings.EstimatedTokens);
        Assert.Equal("Estimated tokens  Off", host.Notes[^1]);
        Assert.Equal(2, host.PreferencePublishes);
    }

    [Fact]
    public void ChangeEstimatedTokens_RejectsAnythingElse()
    {
        var (commands, host) = Create();

        commands.ChangeEstimatedTokens("maybe");

        Assert.Equal(["Estimated tokens is on or off."], host.Errors);
        Assert.Equal(0, host.Saves);
    }

    [Fact]
    public void ChangeTodos_ListsWithNoArgument()
    {
        var (commands, host) = Create();

        commands.ChangeTodos(string.Empty);

        Assert.Equal(1, host.TodoListings);
    }

    [Theory]
    [InlineData("rows 2")]
    [InlineData("rows 11")]
    [InlineData("rows -3")]
    [InlineData("rows many")]
    public void ChangeTodos_RejectsRowsOutsideTheRange(string argument)
    {
        var (commands, host) = Create();

        commands.ChangeTodos(argument);

        var error = Assert.Single(host.Errors);
        Assert.StartsWith("Todo bar rows is a number from", error);
        Assert.Equal(0, host.Saves);
    }

    [Fact]
    public void ChangeTodos_SetsRowsAndTheBar()
    {
        var (commands, host) = Create();

        commands.ChangeTodos("rows 5");
        commands.ChangeTodos("bar off");

        Assert.Equal(5, host.Settings.TodoBarRows);
        Assert.False(host.Settings.TodoBar);
        Assert.Equal(["Todo bar rows  5", "Todo bar  Off"], host.Notes);
    }

    [Fact]
    public void ChangeTodos_ShowsTheUsageForAnUnknownWord()
    {
        var (commands, host) = Create();

        commands.ChangeTodos("columns 4");

        Assert.Equal(["Usage: /todos, /todos bar [on|off], or /todos rows [3-10]."], host.Errors);
    }

    [Theory]
    [InlineData("tools", VerboseTarget.Tools, "Verbose tools")]
    [InlineData("commands", VerboseTarget.Commands, "Verbose commands")]
    [InlineData("results", VerboseTarget.Results, "Verbose results")]
    [InlineData("calls", VerboseTarget.Calls, "Verbose calls")]
    [InlineData("approvals", VerboseTarget.Approvals, "Verbose approvals")]
    [InlineData("review", VerboseTarget.Review, "Verbose review")]
    [InlineData("thinking", VerboseTarget.Thinking, "Verbose thinking")]
    public void ChangeVerbose_FlipsTheNamedTargetAndSetsItExplicitly(
        string argument,
        VerboseTarget target,
        string label)
    {
        var (commands, host) = Create();
        var initial = host.VerboseState(target);

        commands.ChangeVerbose(argument);
        commands.ChangeVerbose(argument + (initial ? " on" : " off"));

        Assert.Equal([(target, !initial), (target, initial)], host.VerboseChanges);
        Assert.Equal(
            [label + "  " + (initial ? "Off" : "On"), label + "  " + (initial ? "On" : "Off")],
            host.Notes);
    }

    [Fact]
    public void ChangeVerbose_ListsEveryTargetWithNoArgument()
    {
        var (commands, host) = Create();

        commands.ChangeVerbose(string.Empty);

        var note = Assert.Single(host.Notes);
        Assert.StartsWith("Verbose tools  ", note);
        Assert.EndsWith("Verbose thinking  " + (host.VerboseState(VerboseTarget.Thinking) ? "On" : "Off"), note);
        Assert.Equal(7, note.Split("  ·  ").Length);
        Assert.Empty(host.VerboseChanges);
    }

    [Fact]
    public void ChangeStatusLine_ShowsTheCurrentLineWithNoArgument()
    {
        var (commands, host) = Create();

        commands.ChangeStatusLine(string.Empty);

        var note = Assert.Single(host.Notes);
        Assert.StartsWith("Custom status line  ", note);
        Assert.Contains("\nAvailable  ", note);
        Assert.DoesNotContain("\nPlugins", note);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangeStatusLine_ResetPreservesBothSwitches(bool enabled)
    {
        var (commands, host) = Create();
        host.SaveSettings(settings => settings.WithStatusLine(
            new StatusLineSettings(enabled, ["model", "tools"], [new("model", true)], ["tools"], titleCase: false)));

        commands.ChangeStatusLine("reset");

        var line = host.Settings.StatusLine;
        Assert.Equal(enabled, line.Enabled);
        Assert.False(line.TitleCase);
        Assert.Equal(StatusLineSettings.DefaultFields, line.Fields);
        Assert.Empty(line.Rules);
        Assert.Empty(line.DropOrder);
    }

    [Fact]
    public void ChangeStatusLine_TurnsTheLineOffAndRejectsExtraFields()
    {
        var (commands, host) = Create();

        commands.ChangeStatusLine("off");
        Assert.False(host.Settings.StatusLine.Enabled);
        Assert.Equal("Custom status line  Off", host.Notes[^1]);

        commands.ChangeStatusLine("off model");
        Assert.Equal(["Status line on, off, and reset do not accept additional fields."], host.Errors);
    }

    [Fact]
    public void ChangeStatusLine_ReportsAnUnknownFieldWithoutSaving()
    {
        var (commands, host) = Create();

        commands.ChangeStatusLine("nonsense");

        Assert.Single(host.Errors);
        Assert.Equal(0, host.Saves);
    }
}
