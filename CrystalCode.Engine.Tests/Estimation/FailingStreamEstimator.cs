using System.Collections.Immutable;

using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Plugins.Models;

namespace CrystalCode.Engine.Tests.Estimation;

internal sealed class FailingStreamEstimator : IStreamingTokenEstimator
{
    public string Name => "stream";

    public int? Estimate(PluginModel model, string text, ImmutableArray<double> state) =>
        throw new InvalidOperationException();

    public Func<string, int?> CreateStream(PluginModel model, ImmutableArray<double> state) =>
        delta => delta == "abcd" ? 10 : throw new InvalidOperationException();
}
