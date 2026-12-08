using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class ResourceModelCommandsTests
{
    [Fact]
    public void Handle_ListsEveryKindWithoutChangingAnything()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());

        new ResourceModelCommands(host).Handle(null);

        Assert.Equal(ResourceKinds.All.Count, host.Notes.Count);
        Assert.Equal(0, host.Saves);
    }

    [Fact]
    public void Handle_RejectsAModelThatDoesNotTakeTheKindsInput()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());

        new ResourceModelCommands(host).Handle("image model local main");

        var error = Assert.Single(host.Errors);
        Assert.Contains("does not accept image input", error);
        Assert.False(host.Settings.ResourceModels.Image.HasSelection);
    }

    [Fact]
    public void Handle_SelectsAVisionModelAndReleasesTheOldDescriber()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());

        new ResourceModelCommands(host).Handle("image model local vision");

        Assert.Empty(host.Errors);
        Assert.Equal("vision", host.Settings.ResourceModels.Image.Model);
        Assert.Equal("vision", host.Persisted.ResourceModels.Image.Model);
        Assert.Equal([ResourceKind.Image], host.ReleasedKinds);
        Assert.Equal(1, host.Rebuilds);
    }

    [Fact]
    public void Handle_RefusesTurningOnWithoutAModel()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());

        new ResourceModelCommands(host).Handle("image on");

        Assert.Equal(["Set the image model before turning it on."], host.Errors);
    }

    [Fact]
    public void Handle_RefusesAChangeWhileATurnRuns()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create()) { TurnActive = true };

        new ResourceModelCommands(host).Handle("image model local vision");

        Assert.Equal(["Finish the current turn before changing the image model."], host.Errors);
        Assert.Empty(host.ReleasedKinds);
    }

    [Fact]
    public void Handle_ReportsAModelWithOneContextBudget()
    {
        var settings = SideModelTestSettings.Create().WithResourceModel(
            ResourceKind.Image, new ResourceModelSettings(true, "local", "vision"));
        var host = new FakeSettingsHost(settings);

        new ResourceModelCommands(host).Handle("image context 1000");

        Assert.Equal(["The image model has one context budget."], host.Errors);
        Assert.Equal(0, host.Saves);
    }

    [Fact]
    public void Handle_KeepsASlotProcessOnlyWhenTheSavedModelDiffers()
    {
        var settings = SideModelTestSettings.Create();
        var withSide = settings.WithResourceModel(
            ResourceKind.Image, new ResourceModelSettings(true, "local", "vision"));
        var host = new FakeSettingsHost(withSide) { Persisted = settings };

        new ResourceModelCommands(host).Handle("image thinking high");

        Assert.Equal(["The image model does not support thinking."], host.Errors);
    }
}
