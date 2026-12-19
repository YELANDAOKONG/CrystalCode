using System.Collections.Immutable;

using CrystalCode.Plugins.Models;

namespace CrystalCode.Plugins.Estimation.Interfaces;

/// <summary>Optional per-attempt incremental estimation for text and reasoning progress.</summary>
public interface IStreamingTokenEstimator : ITokenEstimator
{
    /// <summary>
    /// Return a fresh accumulator. Each invocation receives only new text and returns
    /// the cumulative token estimate, or null to use classic for the rest of the attempt.
    /// </summary>
    Func<string, int?> CreateStream(PluginModel model, ImmutableArray<double> state);
}
