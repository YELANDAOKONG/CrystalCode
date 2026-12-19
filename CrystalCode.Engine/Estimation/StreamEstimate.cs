using System.Collections.Immutable;
using System.Text;

using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Plugins.Models;

namespace CrystalCode.Engine.Estimation;

/// <summary>One model attempt. Keep classic current so a failed estimator never loses earlier text.</summary>
internal sealed class StreamEstimate
{
    private const int BlockSize = 256;
    private Func<string, int?>? _append;
    private long _ascii;
    private long _other;
    private char? _pending;
    private int _count;

    internal StreamEstimate(ITokenEstimator? estimator, PluginModel model, ImmutableArray<double> state)
    {
        if (estimator is IStreamingTokenEstimator streaming)
        {
            _append = streaming.CreateStream(model, state);
        }
        else if (estimator is not null)
        {
            // Keep short deltas together so single-character chunks do not round up independently.
            var tail = string.Empty;
            long committed = 0;
            _append = delta =>
            {
                tail += delta;
                var estimate = estimator.Estimate(model, tail, state);
                if (estimate is null or <= 0)
                {
                    return null;
                }

                var total = (int)Math.Min(int.MaxValue, committed + estimate.Value);
                if (tail.Length >= BlockSize)
                {
                    committed = total;
                    tail = string.Empty;
                }

                return total;
            };
        }
    }

    internal int Append(string delta)
    {
        if (_pending is char high)
        {
            delta = high + delta;
            _pending = null;
        }

        if (delta.Length > 0 && char.IsHighSurrogate(delta[^1]))
        {
            _pending = delta[^1];
            delta = delta[..^1];
        }

        if (delta.Length == 0)
        {
            return _count;
        }

        foreach (var rune in delta.EnumerateRunes())
        {
            if (rune.IsAscii)
            {
                _ascii++;
            }
            else
            {
                _other++;
            }
        }

        if (_append is not null)
        {
            try
            {
                if (_append(delta) is int value && value > 0)
                {
                    return _count = value;
                }
            }
            catch (Exception)
            {
                // A progress callback cannot interrupt inference or expose the text in an error.
            }

            _append = null;
        }

        return _count = (int)Math.Min(int.MaxValue, (_ascii + 3) / 4 + _other);
    }
}
