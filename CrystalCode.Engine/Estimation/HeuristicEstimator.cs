using System.Collections.Immutable;

using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Plugins.Models;

namespace CrystalCode.Engine.Estimation;

internal sealed class HeuristicEstimator : ITokenEstimator
{
    public string Name => "heuristic";

    public int? Estimate(PluginModel model, string text, ImmutableArray<double> state) =>
        (int)Math.Min(int.MaxValue, Math.Ceiling(TextFeatures.Measure(text).Sum()));
}
