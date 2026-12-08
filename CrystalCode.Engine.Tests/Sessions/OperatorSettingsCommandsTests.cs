using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Formatting;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Arguments;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class OperatorSettingsCommandsTests
{
    private static (OperatorSettingsCommands Commands, FakeSettingsHost Host) Create(HarnessSettings? settings = null)
    {
        var host = new FakeSettingsHost(settings ?? SideModelTestSettings.Create());
        return (new OperatorSettingsCommands(host), host);
    }

    private static HarnessSettings WithNotifyCommand() =>
        SideModelTestSettings.Create().WithOperatorNotify(
            new OperatorNotifySettings(false, ["notify-send", "done"], null, 0, 10));

    [Fact]
    public async Task ChangeNotifyAsync_RefusesTurningOnWithoutATarget()
    {
        var (commands, host) = Create();

        await commands.ChangeNotifyAsync("on", CancellationToken.None);

        Assert.Equal(
            ["Set operatorNotify.command or operatorNotify.plugin in config.json before turning notification on."],
            host.Errors);
        Assert.Equal(0, host.Saves);
    }

    [Fact]
    public async Task ChangeNotifyAsync_TurnsOnWhenACommandIsSet()
    {
        var (commands, host) = Create(WithNotifyCommand());

        await commands.ChangeNotifyAsync("on", CancellationToken.None);

        Assert.True(host.Settings.OperatorNotify.Enabled);
        Assert.True(host.Persisted.OperatorNotify.Enabled);
        Assert.Equal(["Operator notification  on"], host.Notes);
    }

    [Fact]
    public async Task ChangeNotifyAsync_TestReportsSuccessOrTheFailure()
    {
        var (commands, host) = Create(WithNotifyCommand());

        await commands.ChangeNotifyAsync("test", CancellationToken.None);
        host.NotificationFailure = "exit code 2";
        await commands.ChangeNotifyAsync("test", CancellationToken.None);

        Assert.Equal(2, host.NotificationTests);
        Assert.Equal(
            [
                "Running the operator notification command.",
                "Operator notification command exited with code 0.",
                "Running the operator notification command."
            ],
            host.Notes);
        Assert.Equal(["Operator notification test failed: exit code 2"], host.Errors);
    }

    [Fact]
    public async Task ChangeNotifyAsync_RejectsAnUnknownWord()
    {
        var (commands, host) = Create();

        await commands.ChangeNotifyAsync("loud", CancellationToken.None);

        Assert.Equal([OperatorNotifyArguments.Usage], host.Errors);
    }

    [Fact]
    public void ChangeFormatters_RefusesTurningOnWithoutEntries()
    {
        var (commands, host) = Create();

        commands.ChangeFormatters("on");

        Assert.Equal(["Set formatter.entries in config.json before turning formatters on."], host.Errors);
    }

    [Fact]
    public void ChangeFormatters_NamesAnEntryThatDoesNotExist()
    {
        var (commands, host) = Create();

        commands.ChangeFormatters("enable csharp");

        Assert.Equal(["No formatter entry is named 'csharp'. Entries are written in config.json."], host.Errors);
    }

    [Fact]
    public void ChangeFormatters_MergesOnlyTheChangedFieldIntoTheSavedCopy()
    {
        var entry = new FormatterEntry("fmt", ["fmt", "$FILE"], null, [".cs"], null, null, true);
        var active = new FormatterSettings(false, FormatterScope.All, FormatterLineEndings.Preserve, false, [entry]);
        var saved = new FormatterSettings(false, FormatterScope.All, FormatterLineEndings.Preserve, true, [entry]);
        var settings = SideModelTestSettings.Create().WithFormatter(active);
        var host = new FakeSettingsHost(settings) { Persisted = settings.WithFormatter(saved) };

        new OperatorSettingsCommands(host).ChangeFormatters("on");

        Assert.True(host.Settings.Formatter.Enabled);
        Assert.True(host.Persisted.Formatter.Enabled);
        Assert.True(host.Persisted.Formatter.ReportFailures);
        Assert.False(host.Settings.Formatter.ReportFailures);
    }

    [Fact]
    public void ChangeRules_ShowsWithNoArgumentAndReloadsAfterAChange()
    {
        var (commands, host) = Create();

        commands.ChangeRules(string.Empty);
        Assert.Equal(0, host.PromptReloads);

        commands.ChangeRules("project off");

        Assert.False(host.Settings.RuleFiles.Project);
        Assert.True(host.Settings.RuleFiles.Global);
        Assert.Equal(1, host.PromptReloads);
    }

    [Fact]
    public void ChangeRules_RefusesWhileATurnRuns()
    {
        var (commands, host) = Create();
        host.TurnActive = true;

        commands.ChangeRules("off");

        Assert.Equal(["Finish the current turn before changing rule files."], host.Errors);
        Assert.Equal(0, host.PromptReloads);
    }

    [Fact]
    public void ChangeResourceTrim_SwitchesAutomaticTrimmingWithoutTrimming()
    {
        var (commands, host) = Create();

        commands.ChangeResourceTrim("off");

        Assert.False(host.Settings.ResourceTrim.Enabled);
        Assert.Empty(host.Trims);
        Assert.Equal(["Resource trim  Off"], host.Notes);
    }

    [Fact]
    public void ChangeResourceTrim_TrimsTheRequestedNumberAndReportsTheSize()
    {
        var (commands, host) = Create();
        host.TrimmedResources = 3;

        commands.ChangeResourceTrim("2");

        Assert.Equal(2, Assert.Single(host.Trims).Keep);
        Assert.Equal(["Left 3 resource(s), 3.0 MiB, out of model requests"], host.Notes);
    }

    [Fact]
    public void ChangeResourceTrim_SaysSoWhenThereIsNothingToTrim()
    {
        var (commands, host) = Create();

        commands.ChangeResourceTrim(string.Empty);

        Assert.Equal(["No resources to trim"], host.Notes);
        Assert.Equal(host.Settings.EffectiveResourceTrim.KeepRecent, Assert.Single(host.Trims).Keep);
    }

    [Fact]
    public void ChangeResourceTrim_RefusesWhileACompactionRuns()
    {
        var (commands, host) = Create();
        host.CompactionRunning = true;

        commands.ChangeResourceTrim("1");

        Assert.Equal(["Finish the current turn before trimming resources."], host.Errors);
        Assert.Empty(host.Trims);
    }
}
