using System.Collections.Immutable;

using Crystal;
using Crystal.Chat;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Plugins.Models;

namespace CrystalCode.Engine.Estimation;

/// <summary>Flows with one async turn, including compaction. Child turns bind their own model.</summary>
internal sealed class EstimationScope : IDisposable
{
    private static readonly AsyncLocal<EstimationScope?> Slot = new();
    private readonly EstimationScope? _previous;
    private readonly PluginModel _model;
    private readonly EstimatorStore? _store;
    private readonly Action<string> _note;
    private ITokenEstimator? _estimator;
    private StreamEstimate? _stream;
    private readonly AsyncLocal<bool> _estimating = new();
    private ImmutableArray<double> _state = [];

    public EstimationScope(CrystalHome home, PluginModel model, EstimatorSelection selection,
        Func<ITokenEstimator?> resolve, Action<string> note)
    {
        _model = model;
        selection = selection.ResolveDefault();
        _selection = selection;
        _note = note;
        _previous = Slot.Value;
        Slot.Value = this;
        try
        {
            _estimator = selection.Type switch
            {
                "builtin" when selection.Name == "adaptive" => new AdaptiveEstimator(),
                "builtin" when selection.Name == "heuristic" => new HeuristicEstimator(),
                "builtin" => null,
                _ => resolve()
            };
            if (_estimator is null && selection.Type is "plugin" or "provider")
            {
                Disable();
            }

            if (_estimator is ITrainableTokenEstimator trainable)
            {
                var owner = selection.Type switch
                {
                    "plugin" => "plugin/" + selection.Plugin,
                    "builtin" => "builtin",
                    _ => $"provider/{trainable.GetType().Assembly.GetName().Name}/{trainable.GetType().FullName}"
                };
                _store = new EstimatorStore(home, model, owner, trainable.Name, trainable.StateVersion);
                _state = _store.Read();
            }
        }
        catch (Exception)
        {
            Disable();
        }
    }

    private readonly EstimatorSelection _selection;

    internal EstimatorSelection Resolved => _estimator is null ? EstimatorSelection.Classic :
        _selection.Type == "auto" ? new("provider") : _selection;

    internal EstimatorStatistics Statistics(bool reset)
    {
        if (_store is null || _estimator is not ITrainableTokenEstimator learner)
        {
            if (reset)
            {
                throw new InvalidOperationException("The active estimator has no learning state.");
            }

            return new(false);
        }

        try
        {
            if (reset)
            {
                _store.Reset();
            }

            return _store.Statistics(learner.StateVersion);
        }
        catch (Exception)
        {
            throw new InvalidOperationException("Estimator statistics are unavailable.");
        }
    }

    internal static EstimationScope? Current => Slot.Value;

    internal void ResetStream() => _stream = null;

    internal int? Progress(ChatStreamEvent item)
    {
        var delta = item switch
        {
            ChatReasoningTextDelta reasoning => reasoning.Text,
            ChatTextDelta text => text.Text,
            _ => null
        };
        if (string.IsNullOrEmpty(delta))
        {
            return null;
        }

        if (_stream is null)
        {
            try
            {
                _stream = new StreamEstimate(_estimator, _model, _state);
            }
            catch (Exception)
            {
                _stream = new StreamEstimate(null, _model, []);
            }
        }

        return _stream.Append(delta);
    }

    internal int? Estimate(string text)
    {
        if (_estimator is null || _estimating.Value)
        {
            return null;
        }

        _estimating.Value = true;
        try
        {
            var estimate = _estimator.Estimate(_model, text, _state);
            if (estimate is null or > 0)
            {
                return estimate;
            }
        }
        catch (Exception)
        {
            // Do not expose plugin exceptions or input text.
        }
        finally
        {
            _estimating.Value = false;
        }

        Disable();
        return null;
    }

    internal async ValueTask ObserveAsync(ChatResponse response, CancellationToken cancellationToken = default)
    {
        if (_estimator is not ITrainableTokenEstimator learner || _store is null
            || response.Usage is not { OutputTokenCount: > 0, ReasoningTokenCount: null or 0 } usage
            || response.Candidates is not [{ Items: [ChatMessage message] } candidate]
            || candidate.FinishReason != FinishReason.Stop || message.Role != ChatRole.Assistant
            || string.IsNullOrWhiteSpace(message.Text))
        {
            return;
        }

        try
        {
            _state = await _store.UpdateAsync(
                state => learner.Learn(_model, message.Text, usage.OutputTokenCount, state),
                state =>
                {
                    try
                    {
                        return learner.Estimate(_model, message.Text, state) is int predicted && predicted > 0
                            ? Math.Abs((double)predicted / usage.OutputTokenCount - 1) : null;
                    }
                    catch (Exception)
                    {
                        // An optional measurement must not discard a successful learning update.
                        return null;
                    }
                }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The turn owns cancellation. An interrupted sample is optional.
        }
        catch (Exception)
        {
            Disable();
        }
    }

    private void Disable()
    {
        _estimator = null;
        _note("Token estimator unavailable. Using classic for this operation.");
    }

    public void Dispose() => Slot.Value = _previous;
}
