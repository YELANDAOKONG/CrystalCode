using Crystal.Reasoning;

using CrystalCode.Engine.Configuration;

using Xunit;

namespace CrystalCode.Engine.Tests.Configuration;

public sealed class ThinkingSelectionTests
{
    [Fact]
    public void ToReasoningOptions_OmitsHintsWhenModelDoesNotThink()
    {
        var model = new ModelSettings(1000);
        var selection = ThinkingSelection.Parse("high");

        Assert.Null(selection.ToReasoningOptions(model));
    }

    [Fact]
    public void ToReasoningOptions_FallsBackToAutomaticWhenEffortIsUnavailable()
    {
        var model = new ModelSettings(
            1000,
            thinking: true,
            thinkingEfforts: ["low", "high", "maximum"]);

        var options = ThinkingSelection.Parse("medium").ToReasoningOptions(model);

        Assert.NotNull(options);
        Assert.Equal(ReasoningMode.Automatic, options.Mode);
        Assert.Null(options.Effort);
    }

    [Fact]
    public void ToReasoningOptions_EnablesAllowedEffort()
    {
        var model = new ModelSettings(
            1000,
            thinking: true,
            thinkingEfforts: ["low", "high", "maximum"]);

        var options = ThinkingSelection.Parse("high").ToReasoningOptions(model);

        Assert.NotNull(options);
        Assert.Equal(ReasoningMode.Enabled, options.Mode);
        Assert.Equal(ReasoningEffort.High, options.Effort);
    }

    [Fact]
    public void Parse_TreatsNoneAsOff()
    {
        Assert.Equal(ThinkingSelection.Off, ThinkingSelection.Parse("none"));
    }

    [Fact]
    public void Parse_KeepsMaxDistinctFromMaximum()
    {
        Assert.Equal(new ThinkingSelection("max"), ThinkingSelection.Parse("max"));
        Assert.Equal(new ThinkingSelection("maximum"), ThinkingSelection.Parse("maximum"));
    }

    [Fact]
    public void Parse_AcceptsAnEndpointEffortToken()
    {
        Assert.Equal(new ThinkingSelection("xhigh"), ThinkingSelection.Parse("XHigh"));
        Assert.Equal(new ThinkingSelection("very-high"), ThinkingSelection.Parse("very-high"));
        Assert.Equal(new ThinkingSelection("very_high"), ThinkingSelection.Parse("Very_High"));
    }

    [Fact]
    public void Parse_RejectsATokenThatIsNotAnEffort()
    {
        var exception = Assert.Throws<ArgumentException>(() => ThinkingSelection.Parse("bad effort"));

        Assert.Contains("Thinking effort must be", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToReasoningOptions_DisablesWhenOff()
    {
        var model = new ModelSettings(1000, thinking: true);

        var options = ThinkingSelection.Off.ToReasoningOptions(model);

        Assert.NotNull(options);
        Assert.Equal(ReasoningMode.Disabled, options.Mode);
        Assert.Null(options.Effort);
    }

    [Fact]
    public void Next_CyclesDefaultOffThenModelEfforts()
    {
        var model = new ModelSettings(
            1000,
            thinking: true,
            thinkingEfforts: ["low", "high"]);

        var first = ThinkingSelection.Next(ThinkingSelection.Default, model);
        var second = ThinkingSelection.Next(first, model);
        var third = ThinkingSelection.Next(second, model);
        var fourth = ThinkingSelection.Next(third, model);

        Assert.Equal(ThinkingSelection.Off, first);
        Assert.Equal(new ThinkingSelection("low"), second);
        Assert.Equal(new ThinkingSelection("high"), third);
        Assert.Equal(ThinkingSelection.Default, fourth);
    }

    [Fact]
    public void Next_StartsAtDefaultWhenCurrentEffortIsUnavailable()
    {
        var model = new ModelSettings(
            1000,
            thinking: true,
            thinkingEfforts: ["low", "high"]);

        var next = ThinkingSelection.Next(ThinkingSelection.Parse("medium"), model);

        Assert.Equal(ThinkingSelection.Default, next);
    }

    [Fact]
    public void ToReasoningOptions_UsesAutomaticWhenThinkingCannotBeDisabled()
    {
        var model = new ModelSettings(
            1000,
            thinking: true,
            thinkingEfforts: ["low", "high"],
            thinkingCanDisable: false);

        var options = ThinkingSelection.Off.ToReasoningOptions(model);
        var choices = ThinkingSelection.ChoicesFor(model);

        Assert.NotNull(options);
        Assert.Equal(ReasoningMode.Automatic, options.Mode);
        Assert.DoesNotContain(ThinkingSelection.Off, choices);
        Assert.Equal(
            new ThinkingSelection("low"),
            ThinkingSelection.Next(ThinkingSelection.Default, model));
    }

    [Fact]
    public void ResolveForSideModel_MapsSessionToTheCurrentGearUnlessItIsNative()
    {
        var model = new ModelSettings(
            1000,
            thinking: true,
            thinkingEfforts: ["low", "high"]);
        var nativeModel = new ModelSettings(
            1000,
            thinking: true,
            thinkingEfforts: ["session"]);

        Assert.Equal(
            new ThinkingSelection("high"),
            ThinkingSelection.ResolveForSideModel(
                ThinkingSelection.Parse("session"),
                ThinkingSelection.Parse("high"),
                model));
        Assert.Equal(
            ThinkingSelection.Parse("session"),
            ThinkingSelection.ResolveForSideModel(
                ThinkingSelection.Parse("session"),
                ThinkingSelection.Parse("high"),
                nativeModel));
    }
}
