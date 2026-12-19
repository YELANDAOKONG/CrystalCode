using System.Collections.Immutable;
using System.Text.Json;

using Crystal;
using Crystal.Chat;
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

    [Fact]
    public void Store_IsolatesEveryIdentityAndMergesUpdates()
    {
        using var home = new TemporaryHome();
        EstimatorStore Store(PluginModel? model = null, string owner = "builtin", string name = "adaptive", int version = 1) =>
            new(home.Home, model ?? Model(), owner, name, version);
        var first = Store();
        var second = Store();
        first.Update(_ => [1]);
        second.Update(state => [state[0] + 2]);
        Assert.Equal(3, first.Read()[0]);
        Assert.Empty(Store(Model("other")).Read());
        Assert.Empty(Store(Model(name: "other")).Read());
        Assert.Empty(Store(Model(path: "other")).Read());
        Assert.Empty(Store(owner: "plugin").Read());
        Assert.Empty(Store(name: "other").Read());
        Assert.Empty(Store(version: 2).Read());
        first.Update(_ => [double.NaN]);
        Assert.Equal(3, second.Read()[0]);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(home.Root, "estimators"), "*.json"));
        File.WriteAllText(file, "broken");
        Assert.Empty(second.Read());
        first.Update(_ => [4]);
        Assert.Equal(4, second.Read()[0]);
    }

    [Fact]
    public void Plugin_LearnsOnlyCleanOutputAndRestoresState()
    {
        using var home = new TemporaryHome();
        var plugin = new LearningEstimator();
        var selection = new EstimatorSelection("plugin", plugin.Name, "example");
        EstimationScope Open() => new(home.Home, Model(), selection, () => plugin, Assert.Fail);
        using (Open())
        {
            Assert.Equal(5, TokenEstimator.Text("test"));
            EstimationScope.Current!.Observe(Response(12, 1));
            Assert.Equal(5, TokenEstimator.Text("test"));
            EstimationScope.Current.Observe(Response(12, 0));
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
