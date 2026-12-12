using CrystalCode.Plugins.Clients;
using CrystalCode.Plugins.Hooks;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>Shares one inference context across the authentication handler and its resends.</summary>
internal sealed class PluginHttpHooks(Func<PluginHookPipeline> currentPipeline, Func<PluginHttpContext> capture)
{
    private readonly AsyncLocal<(PluginHookPipeline Pipeline, PluginHttpContext Context)?> _active = new();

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
        var context = capture() with
        {
            InferenceId = Guid.NewGuid(),
            Reasoning = reasoning,
            IsStreaming = request.Options.TryGetValue(ProviderHttpRequestOptions.IsStreaming, out var stream) ? stream : null,
            IsMultimodal = request.Options.TryGetValue(ProviderHttpRequestOptions.IsMultimodal, out var multimodal) ? multimodal : null
        };
        _active.Value = (pipeline, context);
        return _active.Value;
    }
}
