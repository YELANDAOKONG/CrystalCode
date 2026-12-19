using System.Collections.Immutable;

using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Plugins.Models;

namespace CrystalCode.Engine.Estimation;

internal sealed class AdaptiveEstimator : ITrainableTokenEstimator, IStreamingTokenEstimator
{
    private const int Width = TextFeatures.Count;
    private const int Offset = Width * Width;
    private const int Size = Offset + Width;
    private const double Decay = 0.99;
    private const double PriorWeight = 2;
    private readonly double[] _weights = new double[Width];
    private ImmutableArray<double> _snapshot;

    public string Name => "adaptive";
    public int StateVersion => 1;

    public int? Estimate(PluginModel model, string text, ImmutableArray<double> state)
        => Evaluate(TextFeatures.Measure(text), state);

    public Func<string, int?> CreateStream(PluginModel model, ImmutableArray<double> state)
    {
        var features = new TextFeatures();
        return delta => Evaluate(features.Append(delta), state);
    }

    private int? Evaluate(double[] features, ImmutableArray<double> state)
    {
        double total = 0;
        lock (_weights)
        {
            if (_snapshot != state)
            {
                Fit(state);
                _snapshot = state;
            }

            for (var i = 0; i < Width; i++)
            {
                total += features[i] * _weights[i];
            }
        }

        return double.IsFinite(total) ? (int)Math.Min(int.MaxValue, Math.Ceiling(total)) : null;
    }

    public ImmutableArray<double> Learn(PluginModel model, string text, long outputTokens, ImmutableArray<double> state)
    {
        var x = TextFeatures.Measure(text);
        var scale = x.Sum();
        if (scale < 32 || outputTokens < scale * 0.25 || outputTokens > scale * 4)
        {
            return state;
        }

        // Normalize each round so one very long response cannot dominate the fit.
        var data = state.Length == Size && state.All(v => v is >= 0 and <= 401) ? state.ToArray() : new double[Size];
        for (var i = 0; i < Width; i++)
        {
            var factor = x[i] / (scale * scale);
            data[Offset + i] = Decay * data[Offset + i] + factor * outputTokens;
            for (var j = 0; j < Width; j++)
            {
                var index = i * Width + j;
                data[index] = Decay * data[index] + factor * x[j];
            }
        }

        return [.. data];
    }

    private void Fit(ImmutableArray<double> state)
    {
        Array.Fill(_weights, 1);
        if (state.Length != Size || state.Any(v => v is < 0 or > 401))
        {
            return;
        }

        // Bounded coordinate descent for ridge regression around the heuristic prior.
        for (var pass = 0; pass < 32; pass++)
        {
            for (var i = 0; i < Width; i++)
            {
                var residual = state[Offset + i] + PriorWeight;
                for (var j = 0; j < Width; j++)
                {
                    if (i != j)
                    {
                        residual -= state[i * Width + j] * _weights[j];
                    }
                }

                _weights[i] = Math.Clamp(residual / (state[i * Width + i] + PriorWeight), 0.4, 3);
            }
        }
    }
}
