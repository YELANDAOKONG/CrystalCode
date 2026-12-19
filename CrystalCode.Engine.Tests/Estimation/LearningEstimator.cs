using System.Collections.Immutable;

using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Plugins.Models;

namespace CrystalCode.Engine.Tests.Estimation;

internal sealed class LearningEstimator : ITrainableTokenEstimator
{
    public string Name => "custom";
    public int StateVersion => 1;

    public int? Estimate(PluginModel model, string text, ImmutableArray<double> state) =>
        state.IsEmpty ? 5 : (int)state[0];

    public ImmutableArray<double> Learn(PluginModel model, string text, long outputTokens, ImmutableArray<double> state) =>
        [outputTokens];
}
