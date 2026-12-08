using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class TopicCommandsTests
{
    [Fact]
    public void Handle_SetsTheTopicAsTheOperatorsAndSaves()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());
        var naming = new TopicNaming();

        new TopicCommands(host, naming).Handle("set Fix the build");

        Assert.Equal(("Fix the build", "operator"), naming.Snapshot());
        Assert.Equal(1, host.TopicSaves);
        Assert.Equal(["Topic  Fix the build"], host.Notes);
    }

    [Fact]
    public void Handle_ClearKeepsTheSessionFromBeingNamedAgainUnasked()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());
        var naming = new TopicNaming();
        naming.Reset("Old", byOperator: true);

        new TopicCommands(host, naming).Handle("clear");

        Assert.Null(naming.Snapshot().Text);
        Assert.False(naming.TryBeginAutomatic(enabled: true));
        Assert.Equal(["Topic  not set"], host.Notes);
    }

    [Fact]
    public void Handle_RegenerateNeedsTopicNamingOn()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());
        var commands = new TopicCommands(host, new TopicNaming());

        commands.Handle("regenerate");
        Assert.Equal(["Turn topic naming on with /topic on before regenerating."], host.Errors);
        Assert.Empty(host.NamingStarts);

        host.Settings = host.Settings.WithTopicModel(new TopicModelSettings(true));
        commands.Handle("regenerate");
        Assert.Equal([true], host.NamingStarts);
    }

    [Fact]
    public void Handle_TurningNamingOffCancelsARunningRequest()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create().WithTopicModel(new TopicModelSettings(true)));
        var naming = new TopicNaming();
        var completed = 0;
        naming.ActivityChanged += (_, _) => completed++;
        naming.Start(
            () => throw new InvalidOperationException("never opened"),
            new Crystal.Chat.ChatRequest([]),
            announce: false);

        new TopicCommands(host, naming).Handle("off");

        Assert.False(host.Settings.TopicModel.Enabled);
        Assert.False(naming.Running);
        Assert.True(completed > 0);
    }

    [Fact]
    public void Handle_RejectsASlotWhileTheSessionModelIsUsed()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create().WithTopicModel(new TopicModelSettings(true)));

        new TopicCommands(host, new TopicNaming()).Handle("tier fast");

        var error = Assert.Single(host.Errors);
        Assert.StartsWith("The topic model uses the session model", error);
    }

    [Fact]
    public void Handle_SelectsAnOwnModelAndSavesIt()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());

        new TopicCommands(host, new TopicNaming()).Handle("model local side");

        Assert.Equal("side", host.Settings.TopicModel.Model);
        Assert.Equal("side", host.Persisted.TopicModel.Model);
        Assert.Equal(1, host.Saves);
    }

    [Fact]
    public void Handle_SavesASlotOnlyForTheSavedModel()
    {
        var own = new TopicModelSettings(true, "local", "side");
        var settings = SideModelTestSettings.Create().WithTopicModel(own);
        var host = new FakeSettingsHost(settings)
        {
            Persisted = settings.WithTopicModel(new TopicModelSettings(true, "local", "main"))
        };

        new TopicCommands(host, new TopicNaming()).Handle("tier fast");

        Assert.Equal("fast", host.Settings.TopicModel.ServiceTier);
        Assert.Null(host.Persisted.TopicModel.ServiceTier);
        Assert.Equal(0, host.Saves);
    }

    [Fact]
    public void ChangeTitle_RefusesWhileATurnRunsAndRejectsBlankText()
    {
        var host = new FakeSettingsHost(SideModelTestSettings.Create());
        var commands = new TopicCommands(host, new TopicNaming());

        commands.ChangeTitle("   ");
        Assert.Equal(["Use /title <text>."], host.Errors);

        host.SettingsBusy = true;
        commands.ChangeTitle("A title");
        Assert.Equal(["/title"], host.Refused);
    }
}
