using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Arguments;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class PursueSettingsCommandsTests
{
    private static PursueArguments.Request Parse(string argument)
    {
        Assert.True(PursueArguments.TryParse(argument, out var request, out var error), error);
        return request;
    }

    [Fact]
    public void ChangeModel_SelectsAnOwnModelAndShowsTheStatus()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());

        new PursueSettingsCommands(host).ChangeModel(Parse("model local side"));

        Assert.Empty(host.Errors);
        Assert.Equal("side", host.Settings.PursueModel.Model);
        Assert.Equal(1, host.StatusShown);
        Assert.Equal(1, host.OptionPublishes);
    }

    [Fact]
    public void ChangeModel_RejectsASlotWhileTheSessionModelIsUsed()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());

        new PursueSettingsCommands(host).ChangeModel(Parse("tier fast"));

        var error = Assert.Single(host.Errors);
        Assert.StartsWith("The pursue model uses the session model", error);
        Assert.Equal(0, host.StatusShown);
    }

    [Fact]
    public void ChangeModel_CyclesThinkingForAnOwnModel()
    {
        var settings = SideModelTestSettings.Create().WithPursueModel(new PursueModelSettings("local", "side"));
        var host = new FakeSettingsHost(settings);

        new PursueSettingsCommands(host).ChangeModel(Parse("thinking high"));

        Assert.Equal("high", host.Settings.PursueModel.ThinkingEffort.Value);
    }

    [Fact]
    public void ChangeCompaction_NeedsAModelBeforeThinkingOrSlots()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());
        var commands = new PursueSettingsCommands(host);

        commands.ChangeCompaction(Parse("compaction thinking high"));
        commands.ChangeCompaction(Parse("compaction tier fast"));

        Assert.Equal(2, host.Errors.Count);
        Assert.All(host.Errors, error =>
            Assert.Equal("Select a pursue compaction model first with /pursue compaction model <provider model>.", error));
    }

    [Fact]
    public void ChangeCompaction_SelectsAModelAndThenATier()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());
        var commands = new PursueSettingsCommands(host);

        commands.ChangeCompaction(Parse("compaction model local side"));
        commands.ChangeCompaction(Parse("compaction tier fast"));

        Assert.Empty(host.Errors);
        var compaction = host.Settings.PursueModel.Compaction;
        Assert.Equal("side", compaction.Model);
        Assert.Equal("fast", compaction.ServiceTier);
    }
}
