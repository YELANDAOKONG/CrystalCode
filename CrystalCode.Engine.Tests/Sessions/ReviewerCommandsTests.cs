using Crystal;
using Crystal.Chat;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class ReviewerCommandsTests
{
    private static readonly ProviderName Provider = new("local");

    [Fact]
    public void TryHandle_LeavesAnApprovalModeToTheSession()
    {
        var host = new FakeSettingsHost(Settings());
        var commands = new ReviewerCommands(host);

        Assert.False(commands.TryHandle("auto"));
        Assert.False(commands.TryHandle(string.Empty));
        Assert.Empty(host.Errors);
        Assert.Empty(host.Notes);
    }

    [Fact]
    public void TryHandle_RefusesTurningOnAReviewerWithoutAModel()
    {
        var host = new FakeSettingsHost(Settings());
        var commands = new ReviewerCommands(host);

        Assert.True(commands.TryHandle("model on"));

        Assert.Equal(["Set an approval model before turning it on."], host.Errors);
        Assert.False(host.Settings.ApprovalModel.Enabled);
    }

    [Fact]
    public void TryHandle_SelectsTheModelAndSavesIt()
    {
        var host = new FakeSettingsHost(Settings());
        var commands = new ReviewerCommands(host);

        Assert.True(commands.TryHandle("model local reviewer"));

        Assert.Empty(host.Errors);
        Assert.Equal("reviewer", host.Settings.ApprovalModel.Model);
        Assert.Equal("reviewer", host.Persisted.ApprovalModel.Model);
        Assert.Equal(1, host.Saves);
        Assert.Equal(1, host.Rebuilds);
    }

    [Fact]
    public void TryHandle_RefusesAModelChangeWhileATurnRuns()
    {
        var host = new FakeSettingsHost(Settings()) { TurnActive = true, SettingsBusy = true };
        var commands = new ReviewerCommands(host);

        Assert.True(commands.TryHandle("model local reviewer"));

        Assert.Equal(["Finish the current turn before changing the approval model."], host.Errors);
        Assert.Equal(0, host.Saves);
    }

    [Fact]
    public void TryHandle_HoldsThinkingUntilTheTurnEnds()
    {
        var host = new FakeSettingsHost(Settings(approvalModel: Reviewer())) { SettingsBusy = true };
        var commands = new ReviewerCommands(host);

        Assert.True(commands.TryHandle("thinking high"));

        Assert.Equal(1, host.Deferrals);
        Assert.Equal(0, host.Saves);
        Assert.Equal("high", commands.Pending.ApprovalThinking?.Value);
        Assert.Equal(ThinkingSelection.Default, host.Settings.ApprovalModel.ThinkingEffort);
    }

    [Fact]
    public void TryHandle_DropsAPendingThinkingThatNamesTheActiveGear()
    {
        var host = new FakeSettingsHost(Settings(approvalModel: Reviewer())) { SettingsBusy = true };
        var commands = new ReviewerCommands(host);
        commands.TryHandle("thinking high");

        commands.TryHandle("thinking default");

        Assert.Null(commands.Pending.ApprovalThinking);
        Assert.Equal(1, host.KeptActive);
    }

    [Fact]
    public void ApplyPending_AppliesWhatTheTurnHeldAndClearsIt()
    {
        var host = new FakeSettingsHost(Settings(approvalModel: Reviewer())) { SettingsBusy = true };
        var commands = new ReviewerCommands(host);
        commands.TryHandle("thinking high");
        commands.TryHandle("extended trigger medium");
        commands.TryHandle("extended primary off");

        host.SettingsBusy = false;
        var taken = commands.TakePending();
        Assert.Null(commands.Pending.ApprovalThinking);
        Assert.Null(commands.Pending.ExtendedTrigger);
        Assert.Null(commands.Pending.ExtendedPrimary);
        commands.ApplyPending(taken);

        Assert.Equal("high", host.Settings.ApprovalModel.ThinkingEffort.Value);
        Assert.Equal("medium", host.Settings.ExtendedApproval.Trigger.Value);
        Assert.False(host.Settings.ExtendedApproval.IncludePrimaryReview);
        Assert.Empty(host.Errors);
    }

    [Fact]
    public void TryHandle_RefusesASlotChangeWhileCompactionRuns()
    {
        var host = new FakeSettingsHost(Settings(approvalModel: Reviewer())) { CompactionRunning = true };
        var commands = new ReviewerCommands(host);

        Assert.True(commands.TryHandle("tier fast"));

        Assert.Equal(["Finish the current turn before switching the approval model service tier."], host.Errors);
    }

    [Fact]
    public void TryHandle_KeepsTheSettingsWhenTheClientCannotBePrepared()
    {
        var host = new FakeSettingsHost(Settings()) { PrepareError = "No credentials." };
        var commands = new ReviewerCommands(host);

        Assert.True(commands.TryHandle("model local reviewer"));

        Assert.Equal(["No credentials."], host.Errors);
        Assert.Equal(0, host.Saves);
        Assert.Equal(0, host.Replaced);
        Assert.Null(host.Settings.ApprovalModel.Model);
    }

    private static ApprovalModelSettings Reviewer() => new(true, Provider.Value, "reviewer");

    private static HarnessSettings Settings(ApprovalModelSettings? approvalModel = null)
    {
        var catalog = new ProviderCatalog(
        [
            new ProviderDefinition(
                Provider,
                ProviderProtocol.OpenAI,
                new Uri("https://example.test/v1/"),
                new Dictionary<string, ModelSettings>(StringComparer.Ordinal)
                {
                    ["main"] = new(1000),
                    ["reviewer"] = new(
                        1000,
                        thinking: true,
                        thinkingEfforts: ["low", "high"],
                        serviceTiers: ["fast"])
                })
        ]);
        var settings = new HarnessSettings(Provider, "main", ApprovalMode.Default, 0.8, catalog);
        return approvalModel is null ? settings : settings.WithApprovalModel(approvalModel);
    }
}
