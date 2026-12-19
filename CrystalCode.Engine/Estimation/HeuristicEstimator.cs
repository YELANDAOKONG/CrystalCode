using System.Collections.Immutable;

using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Plugins.Models;

namespace CrystalCode.Engine.Estimation;

internal sealed class HeuristicEstimator : IStreamingTokenEstimator
{
    public string Name => "heuristic";

    public int? Estimate(PluginModel model, string text, ImmutableArray<double> state) =>
        Evaluate(TextFeatures.Measure(text));

    public Func<string, int?> CreateStream(PluginModel model, ImmutableArray<double> state)
    {
        var features = new TextFeatures();
        return delta => Evaluate(features.Append(delta));
    }

    private static int Evaluate(double[] features) =>
        (int)Math.Min(int.MaxValue, Math.Ceiling(features.Sum()));
}
