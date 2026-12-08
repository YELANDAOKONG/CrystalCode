using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class CompactionCommandsTests
{
    [Fact]
    public void Handle_RejectsAnUnknownArgument()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());

        new CompactionCommands(host).Handle("bogus");

        Assert.Equal(
            ["Compact accepts no argument, or full, model, thinking, tier, speed, context, summary, auto, and micro."],
            host.Errors);
    }

    [Fact]
    public void Handle_RefusesTurningOnWithoutAModel()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());

        new CompactionCommands(host).Handle("model on");

        Assert.Equal(["Set a compaction model before turning it on."], host.Errors);
        Assert.False(host.Settings.CompactionModel.Enabled);
    }

    [Fact]
    public void Handle_SelectsAndSavesTheModelAndSwapsTheClient()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());

        new CompactionCommands(host).Handle("model local side");

        Assert.Empty(host.Errors);
        Assert.Equal("side", host.Settings.CompactionModel.Model);
        Assert.Equal("side", host.Persisted.CompactionModel.Model);
        Assert.Equal(1, host.Saves);
        Assert.Equal(1, host.Replaced);
    }

    [Fact]
    public void Handle_KeepsTheSwitchWhenOnlySelectingAnotherModel()
    {
        var settings = SideModelTestSettings.Create()
            .WithCompactionModel(new CompactionModelSettings(true, "local", "side"));
        var host = new FakeSettingsHost(settings);

        new CompactionCommands(host).Handle("model --select local main");

        Assert.Equal("main", host.Settings.CompactionModel.Model);
        Assert.True(host.Settings.CompactionModel.Enabled);
    }

    [Fact]
    public void Handle_RefusesAModelChangeWhileATurnRuns()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create()) { TurnActive = true };

        new CompactionCommands(host).Handle("model local side");

        Assert.Equal(["Finish the current turn before changing the compaction model."], host.Errors);
        Assert.Equal(0, host.Saves);
    }

    [Fact]
    public void Handle_KeepsTheSettingsWhenTheClientCannotBePrepared()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create()) { PrepareError = "No credentials." };

        new CompactionCommands(host).Handle("model local side");

        Assert.Equal(["No credentials."], host.Errors);
        Assert.Null(host.Settings.CompactionModel.Model);
        Assert.Equal(0, host.Saves);
    }

    [Fact]
    public void Handle_SetsThinkingAndRebuildsTheCompactor()
    {
        var settings = SideModelTestSettings.Create()
            .WithCompactionModel(new CompactionModelSettings(true, "local", "side"));
        var host = new FakeSettingsHost(settings);

        new CompactionCommands(host).Handle("thinking high");

        Assert.Empty(host.Errors);
        Assert.Equal("high", host.Settings.CompactionModel.ThinkingEffort.Value);
        Assert.Equal(1, host.CompactorRefreshes);
    }

    [Fact]
    public void Handle_RejectsThinkingForAModelWithoutIt()
    {
        var settings = SideModelTestSettings.Create()
            .WithCompactionModel(new CompactionModelSettings(true, "local", "main"));
        var host = new FakeSettingsHost(settings);

        new CompactionCommands(host).Handle("thinking high");

        Assert.Equal(["The compaction model does not support thinking."], host.Errors);
        Assert.Equal(0, host.CompactorRefreshes);
    }

    [Fact]
    public void Handle_SavesASlotOnlyWhenTheSavedModelIsTheSame()
    {
        var active = new CompactionModelSettings(true, "local", "side");
        var settings = SideModelTestSettings.Create().WithCompactionModel(active);
        var host = new FakeSettingsHost(settings)
        {
            Persisted = settings.WithCompactionModel(new CompactionModelSettings(true, "local", "main"))
        };

        new CompactionCommands(host).Handle("tier fast");

        Assert.Equal("fast", host.Settings.CompactionModel.ServiceTier);
        Assert.Null(host.Persisted.CompactionModel.ServiceTier);
        Assert.Equal(0, host.Saves);
        Assert.Equal(1, host.Ensured);
    }

    [Fact]
    public void Handle_SavesASlotForTheSameSavedModel()
    {
        var settings = SideModelTestSettings.Create()
            .WithCompactionModel(new CompactionModelSettings(true, "local", "side"));
        var host = new FakeSettingsHost(settings);

        new CompactionCommands(host).Handle("tier fast");

        Assert.Equal("fast", host.Persisted.CompactionModel.ServiceTier);
        Assert.Equal(1, host.Saves);
        Assert.Equal(["Compaction tier  Fast"], host.Notes);
    }

    [Fact]
    public void Handle_TogglesMicrocompactionAndRefusesDuringACompaction()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());
        var commands = new CompactionCommands(host);

        commands.Handle("micro off");
        Assert.False(host.Settings.MicroCompaction.Enabled);
        Assert.Equal(1, host.OptionPublishes);

        host.CompactionRunning = true;
        commands.Handle("micro on");
        Assert.Equal(["Finish the current turn before changing microcompaction."], host.Errors);
        Assert.False(host.Settings.MicroCompaction.Enabled);
    }

    [Fact]
    public void ChangeSummary_TogglesTheAutomaticSummaryApartFromTheManualOne()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());
        var commands = new CompactionCommands(host);
        var manual = host.Settings.ShowCompactionSummary;

        commands.ChangeSummary("auto on");

        Assert.True(host.Settings.ShowAutomaticCompactionSummary);
        Assert.Equal(manual, host.Settings.ShowCompactionSummary);
    }
}
