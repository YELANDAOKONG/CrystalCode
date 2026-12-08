using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Arguments;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SlotSelectionTests
{
    private static readonly ModelSettings Model = new(
        2000,
        contextWindows: [1000, 2000],
        serviceTiers: ["flex", "default"]);

    [Fact]
    public void TryResolve_CyclesTheTierThroughItsValuesAndBackToUnset()
    {
        Assert.True(Resolve(SideModelSlot.ServiceTier, null, serviceTier: null, out var first, out _));
        Assert.Equal("flex", first.Token);
        Assert.True(Resolve(SideModelSlot.ServiceTier, null, serviceTier: "default", out var last, out _));
        Assert.Null(last.Token);
    }

    [Fact]
    public void TryResolve_NamesTheAvailableTiersWhenTheValueIsUnknown()
    {
        Assert.False(Resolve(SideModelSlot.ServiceTier, "slow", serviceTier: null, out _, out var error));
        Assert.Equal("Service tier is not available for the approval model. Available: unset, flex, default", error);
    }

    [Fact]
    public void TryResolve_ReportsAModelWithoutSpeeds()
    {
        Assert.False(Resolve(SideModelSlot.Speed, "fast", serviceTier: null, out _, out var error));
        Assert.Equal("Speed is not available for the approval model.", error);
    }

    [Fact]
    public void TryResolve_ReturnsToUnsetAfterTheLastContextBudget()
    {
        var request = new ApprovalSlotArguments.Request(SideModelSlot.Context, null);

        Assert.True(SlotSelection.TryResolve(request, Model, null, null, 1000, "approval model", out var next, out _));
        Assert.Equal(2000, next.Window);
        Assert.True(SlotSelection.TryResolve(request, Model, null, null, 2000, "approval model", out var wrapped, out _));
        Assert.Null(wrapped.Window);
    }

    [Theory]
    [InlineData("--select openai gpt", true, "openai gpt")]
    [InlineData("--SELECT", true, "")]
    [InlineData("--selected", false, "--selected")]
    [InlineData("openai gpt", false, "openai gpt")]
    public void Take_RemovesOnlyTheSelectFlag(string input, bool expected, string remaining)
    {
        var selection = input;

        Assert.Equal(expected, SideModelSelectionFlag.Take(ref selection));
        Assert.Equal(remaining, selection);
    }

    private static bool Resolve(
        SideModelSlot slot,
        string? token,
        string? serviceTier,
        out (string? Token, int? Window) selected,
        out string error) =>
        SlotSelection.TryResolve(
            new ApprovalSlotArguments.Request(slot, token),
            Model,
            serviceTier,
            null,
            null,
            "approval model",
            out selected,
            out error);
}
