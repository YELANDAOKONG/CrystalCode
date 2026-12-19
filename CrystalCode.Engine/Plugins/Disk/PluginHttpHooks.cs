using Crystal.Reasoning;

using CrystalCode.Plugins.Clients;
using CrystalCode.Plugins.Hooks;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>Shares one inference context across the authentication handler and its resends.</summary>
internal sealed class PluginHttpHooks(Func<PluginHookPipeline> currentPipeline, Func<PluginHttpContext> capture)
{
    private readonly AsyncLocal<PluginHttpContext?> _model = new();

    internal PluginHookPipeline Pipeline => currentPipeline();

    internal PluginHttpContext StartModel(bool streaming, bool multimodal, ReasoningOptions? reasoning)
    {
        var context = capture();
        var modelPurpose = context.Purpose switch
        {
            PluginHttpPurpose.Turn => context.Mode == "plan" ? PluginModelPurpose.Plan : PluginModelPurpose.Work,
            PluginHttpPurpose.SideQuestion => PluginModelPurpose.Side,
            PluginHttpPurpose.Compaction => PluginModelPurpose.Compaction,
            PluginHttpPurpose.Review => PluginModelPurpose.Review,
            PluginHttpPurpose.ExtendedReview => PluginModelPurpose.ExtendedReview,
            PluginHttpPurpose.TopicNaming => PluginModelPurpose.TopicNaming,
            PluginHttpPurpose.ResourceDescription => PluginModelPurpose.ResourceDescription,
            PluginHttpPurpose.Pursue => PluginModelPurpose.Pursue,
            PluginHttpPurpose.PursueCompaction => PluginModelPurpose.PursueCompaction,
            PluginHttpPurpose.PluginClient => PluginModelPurpose.PluginClient,
            _ => throw new ArgumentOutOfRangeException(nameof(context.Purpose))
        };
        return _model.Value = context with
        {
            ModelPurpose = modelPurpose,
            InferenceId = Guid.NewGuid(),
            IsStreaming = streaming,
            IsMultimodal = multimodal,
            Reasoning = reasoning
        };
    }

    private readonly AsyncLocal<(PluginHookPipeline Pipeline, PluginHttpContext Context)?> _active = new();

    internal PluginHttpContext Prepared(PluginHttpContext context, ReasoningOptions? reasoning) =>
        _model.Value = context with { Reasoning = reasoning };

    public HttpMessageHandler WrapRequest(HttpMessageHandler inner) =>
        new PluginHttpRequestHandler(inner, () => _active.Value);

    public HttpMessageHandler WrapResponse(HttpMessageHandler inner) =>
        new PluginHttpResponseHandler(inner, this);

    public (PluginHookPipeline Pipeline, PluginHttpContext Context)? Begin(HttpRequestMessage request)
    {
        var pipeline = currentPipeline();
        if (pipeline.RawHooks.Count == 0)
        {
            _active.Value = null;
            return null;
        }

        request.Options.TryGetValue(ProviderHttpRequestOptions.Reasoning, out var reasoning);
        var model = _model.Value;
        var context = (model ?? capture()) with
        {
            InferenceId = model?.InferenceId ?? Guid.NewGuid(),
            Reasoning = reasoning ?? model?.Reasoning,
            IsStreaming = request.Options.TryGetValue(ProviderHttpRequestOptions.IsStreaming, out var stream) ? stream : model?.IsStreaming,
            IsMultimodal = request.Options.TryGetValue(ProviderHttpRequestOptions.IsMultimodal, out var multimodal) ? multimodal : model?.IsMultimodal
        };
        _active.Value = (pipeline, context);
        return _active.Value;
    }
}
