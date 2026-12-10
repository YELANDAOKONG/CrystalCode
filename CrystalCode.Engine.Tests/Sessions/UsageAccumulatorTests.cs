using Crystal;

using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class UsageAccumulatorTests
{
    [Fact]
    public void Last_IsTheLatestRound_NotTheSum()
    {
        var usage = new UsageAccumulator();
        usage.Add(new TokenUsage(10, 5, 2));
        usage.Add(new TokenUsage(20, 10, 4));

        Assert.Equal(20, usage.Last?.InputTokenCount);
        Assert.Equal(10, usage.Last?.OutputTokenCount);
        Assert.Equal(4, usage.Last?.ReasoningTokenCount);
        Assert.Equal(30, usage.Build()?.InputTokenCount);
        Assert.Equal(15, usage.Build()?.OutputTokenCount);
    }

    [Fact]
    public void Last_KeepsPreviousSnapshotWhenARoundOmitsUsage()
    {
        var usage = new UsageAccumulator();
        usage.Add(new TokenUsage(80, 5));
        usage.Add(null);

        Assert.Equal(80, usage.Last?.InputTokenCount);
        Assert.Null(usage.Build());
    }

    [Fact]
    public void Preview_AddsCurrentRoundToCompletedTotals()
    {
        var usage = new UsageAccumulator();
        usage.Add(new TokenUsage(10, 5, 2));

        var preview = usage.Preview(new TokenUsage(20, 10, 4));

        Assert.Equal(30, preview?.InputTokenCount);
        Assert.Equal(15, preview?.OutputTokenCount);
        Assert.Equal(6, preview?.ReasoningTokenCount);
    }

    [Theory]
    [InlineData(2L, null, 2L)]
    [InlineData(null, 4L, 4L)]
    [InlineData(null, null, null)]
    [InlineData(null, 0L, 0L)]
    public void PreviewAndBuild_UseTheSameReportedReasoningTotal(long? first, long? second, long? expected)
    {
        var usage = new UsageAccumulator();
        usage.Add(new TokenUsage(10, 5, first));
        var last = new TokenUsage(20, 10, second);

        var preview = usage.Preview(last);
        usage.Add(last);

        Assert.Equal(new TokenUsage(30, 15, expected), preview);
        Assert.Equal(preview, usage.Build());
        Assert.Equal(last, usage.Last);
    }
}
