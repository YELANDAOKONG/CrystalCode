using System.Collections.Immutable;

using CrystalCode.Plugins.Models;

namespace CrystalCode.Plugins.Estimation.Interfaces;

/// <summary>Pure update of host-owned statistics. Empty state indicates cold start.</summary>
public interface ITrainableTokenEstimator : ITokenEstimator
{
    int StateVersion { get; }

    /// <summary>Return aggregate statistics only. Return the original state to skip a sample.</summary>
    ImmutableArray<double> Learn(PluginModel model, string text, long outputTokens, ImmutableArray<double> state);
}
