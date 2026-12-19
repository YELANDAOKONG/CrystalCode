using System.Collections.Immutable;

using CrystalCode.Plugins.Models;

namespace CrystalCode.Plugins.Estimation.Interfaces;

/// <summary>Local, synchronous and thread-safe. Return null for unsupported models or text.</summary>
public interface ITokenEstimator
{
    string Name { get; }

    int? Estimate(PluginModel model, string text, ImmutableArray<double> state);
}
