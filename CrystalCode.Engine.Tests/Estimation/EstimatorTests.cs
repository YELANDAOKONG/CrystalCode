using System.Collections.Immutable;
using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;
using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Estimation;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Tests.Home;
using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Plugins.Models;

using Xunit;

namespace CrystalCode.Engine.Tests.Estimation;

public sealed class EstimatorTests
{
    private static PluginModel Model(string provider = "provider", string name = "model", string path = "v1") =>
        new(provider, "responses", name, 10000, 4000, "off", false, baseUri: new Uri($"https://example.test/{path}"));

    [Theory]
    [InlineData("classic")]
    [InlineData("heuristic")]
    [InlineData("adaptive")]
    public void Progress_MatchesWholeTextAcrossSplitRunsAndUnicode(string name)
    {
        using var home = new TemporaryHome();
        using var scope = new EstimationScope(home.Home, Model(), new("builtin", name), () => null, Assert.Fail);
        const string text = "abcdeFGHIJKLM123456789  {}你好😀\r\n끝";
        var count = scope.Progress(new ChatReasoningTextDelta(0, 0, 0, ReasoningTextKind.Trace, "abc"));
        Assert.Equal(1, count);
        foreach (var c in text.Skip(3))
        {
            count = scope.Progress(new ChatTextDelta(0, 1, ChatRole.Assistant, c.ToString()));
        }

        Assert.Equal(TokenEstimator.Text(text), count);
        scope.ResetStream();
        Assert.Equal(1, scope.Progress(new ChatTextDelta(0, 0, ChatRole.Assistant, "x")));
    }

    [Fact]
    public void Progress_FailureFallsBackForTheEntireAttempt()
    {
        var stream = new StreamEstimate(new FailingStreamEstimator(), Model(), []);
        Assert.Equal(10, stream.Append("abcd"));
        Assert.Equal(3, stream.Append("你好"));
        Assert.Equal(4, stream.Append("abcd"));
    }

    [Fact]
    public void Progress_NonStreamingPluginCommitsBoundedBlocks()
    {
        var stream = new StreamEstimate(new LearningEstimator(), Model(), []);
        Assert.Equal(5, stream.Append("a"));
        Assert.Equal(5, stream.Append(new string('b', 255)));
        Assert.Equal(10, stream.Append("c"));
    }

    [Fact]
    public void Progress_UsesTheAdaptiveSnapshot()
    {
        var estimator = new AdaptiveEstimator();
        var text = new string('字', 100);
        var state = estimator.Learn(Model(), text, 60, []);
        var stream = new StreamEstimate(estimator, Model(), state);
        stream.Append(text[..50]);
        var result = stream.Append(text[50..]);
        Assert.Equal(estimator.Estimate(Model(), text, state), result);
        Assert.True(result < 100);
    }

    [Fact]
    public async Task Store_ConcurrentCommitRecomputesAndResetRejectsOldTurns()
    {
        using var home = new TemporaryHome();
        EstimatorStore Open() => new(home.Home, Model(), "builtin", "adaptive", 1);
        var first = Open();
        var second = Open();
        await first.UpdateAsync(_ => [1]);
        using var started = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var pending = Task.Run(async () => await first.UpdateAsync(state =>
        {
            started.Set();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(5)));
            return [state[0] + 1];
        }));
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        await second.UpdateAsync(state => [state[0] + 2]);
        resume.Set();
        Assert.Equal(4, (await pending)[0]);
        second.Reset();
        Assert.Empty(await first.UpdateAsync(_ => [99]));
        Assert.Empty(Open().Read());
        await Open().UpdateAsync(_ => [5]);
        Assert.Equal(5, Open().Read()[0]);
    }

    [Fact]
    public async Task Store_IsolatesEveryIdentityAndMergesUpdates()
    {
        using var home = new TemporaryHome();
        EstimatorStore Store(PluginModel? model = null, string owner = "builtin", string name = "adaptive", int version = 1) =>
            new(home.Home, model ?? Model(), owner, name, version);
        var first = Store();
        var second = Store();
        await first.UpdateAsync(_ => [1]);
        await second.UpdateAsync(state => [state[0] + 2]);
        Assert.Equal(3, first.Read()[0]);
        Assert.Empty(Store(Model("other")).Read());
        Assert.Empty(Store(Model(name: "other")).Read());
        Assert.Empty(Store(Model(path: "other")).Read());
        Assert.Empty(Store(owner: "plugin").Read());
        Assert.Empty(Store(name: "other").Read());
        Assert.Empty(Store(version: 2).Read());
        await first.UpdateAsync(_ => [double.NaN]);
        Assert.Equal(3, second.Read()[0]);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(home.Root, "estimators"), "*.json"));
        File.WriteAllText(file, "[8]");
        Assert.Equal(8, first.Read()[0]);
        await second.UpdateAsync(state => [state[0] + 1], _ => 0.25);
        await second.UpdateAsync(state => state);
        Assert.Equal(9, first.Read()[0]);
        var stats = first.Statistics(1);
        Assert.Equal(1, stats.AcceptedSamples);
        Assert.Equal(1, stats.RejectedSamples);
        Assert.Equal(0.25, stats.MeanAbsolutePercentageError);
        Assert.NotNull(stats.LastUpdated);
        File.WriteAllText(file, "broken");
        Assert.Empty(second.Read());
        await first.UpdateAsync(_ => [4]);
        Assert.Equal(4, second.Read()[0]);
    }

    [Fact]
    public async Task Plugin_LearnsOnlyCleanOutputAndRestoresState()
    {
        using var home = new TemporaryHome();
        var plugin = new LearningEstimator();
        var selection = new EstimatorSelection("plugin", plugin.Name, "example");
        EstimationScope Open() => new(home.Home, Model(), selection, () => plugin, Assert.Fail);
        using (Open())
        {
            Assert.Equal(5, TokenEstimator.Text("test"));
            await EstimationScope.Current!.ObserveAsync(Response(12, 1));
            Assert.Equal(5, TokenEstimator.Text("test"));
            await EstimationScope.Current.ObserveAsync(Response(12, 0));
            Assert.Equal(12, TokenEstimator.Text("test"));
            using (new EstimationScope(home.Home, Model(), EstimatorSelection.Classic, () => null, Assert.Fail))
            {
                Assert.Equal(1, TokenEstimator.Text("test"));
            }
            Assert.Equal(12, TokenEstimator.Text("test"));
        }

        Assert.Equal(1, TokenEstimator.Text("test"));
        using (Open())
        {
            Assert.Equal(12, TokenEstimator.Text("test"));
        }
    }

    private static ChatResponse Response(int tokens, int reasoning) =>
        new([new ChatCandidate([new ChatMessage(ChatRole.Assistant, "private text")], FinishReason.Stop)],
            new TokenUsage(42, tokens, reasoning));

    [Fact]
    public void Adaptive_AdjustsWithRepeatedObservationsAndSkipsOutliers()
    {
        var model = Model();
        var adaptive = new AdaptiveEstimator();
        var text = new string('字', 100);
        ImmutableArray<double> state = [];
        Assert.Equal(100, adaptive.Estimate(model, text, state));
        for (var i = 0; i < 30; i++)
        {
            state = adaptive.Learn(model, text, 60, state);
        }

        Assert.InRange(adaptive.Estimate(model, text, state)!.Value, 60, 65);
        Assert.Equal(state, adaptive.Learn(model, text, 5000, state));
        Assert.Equal(state, adaptive.Learn(model, "a", 1, state));
    }

    [Theory]
    [InlineData("provider", null, null)]
    [InlineData("auto", null, null)]
    [InlineData("plugin", "custom", "example")]
    [InlineData("builtin", "classic", null)]
    [InlineData("builtin", "default", null)]
    [InlineData("builtin", "adaptive", null)]
    [InlineData("builtin", "heuristic", null)]
    public void Selection_RoundTrips(string type, string? name, string? plugin)
    {
        using var home = new TemporaryHome();
        var store = new DiskSettingsStore(home.Home);
        var settings = store.LoadOrCreate();
        Assert.Equal(EstimatorSelection.Classic, settings.TokenEstimator);
        var choice = new EstimatorSelection(type, name, plugin);
        store.Save(settings.WithTokenEstimator(choice).WithEstimatedTokens(true));
        Assert.Equal(choice, store.Load().TokenEstimator);
        using var json = JsonDocument.Parse(File.ReadAllText(home.Home.ConfigPath));
        Assert.Equal(type, json.RootElement.GetProperty("tokenEstimator").GetProperty("type").GetString());
    }
}
