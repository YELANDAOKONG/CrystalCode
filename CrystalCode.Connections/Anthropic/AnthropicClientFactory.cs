using Crystal.Chat;
using Crystal.Multimodal.Chat;

using CrystalCode.Connections.Files;
using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Anthropic;

namespace CrystalCode.Connections.Anthropic;

public sealed class AnthropicClientFactory : IChatClientFactory
{
    private const int MaximumRequestBytes = 128_000_000;

    public bool CanCreate(ProviderProtocol protocol)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        return protocol == ProviderProtocol.Anthropic;
    }

    public IStreamingChatClient Create(HarnessSettings settings, string apiKey) =>
        Create(settings, new ProviderCredential(apiKey));

    public IStreamingMultimodalChatClient CreateMultimodal(
        HarnessSettings settings,
        string apiKey) =>
        CreateMultimodal(settings, new ProviderCredential(apiKey));

    public IStreamingChatClient Create(HarnessSettings settings, ProviderCredential credential) =>
        OpenText(settings, credential, null);

    public IStreamingChatClient Create(
        HarnessSettings settings, ProviderCredential credential, Func<ProviderRequestContext> requestContext) =>
        OpenText(settings, credential, requestContext);

    private static IStreamingChatClient OpenText(
        HarnessSettings settings, ProviderCredential credential, Func<ProviderRequestContext>? requestContext)
    {
        var options = CreateOptions(settings, credential) with { RequestContext = requestContext };
        return new AnthropicProvider(options, null, settings.EffectiveHttpHeaders, CredentialHttp.Factory(credential));
    }

    public IStreamingMultimodalChatClient CreateMultimodal(HarnessSettings settings, ProviderCredential credential) =>
        OpenMultimodal(settings, credential, null);

    public IStreamingMultimodalChatClient CreateMultimodal(
        HarnessSettings settings, ProviderCredential credential, Func<ProviderRequestContext> requestContext) =>
        OpenMultimodal(settings, credential, requestContext);

    public IStreamingMultimodalChatClient CreateMultimodal(
        HarnessSettings settings, ProviderCredential credential, Func<ProviderRequestContext> requestContext,
        MultimodalFileRequests fileRequests)
    {
        if (!settings.ActiveProvider.FilesApi)
        {
            return OpenMultimodal(settings, credential, requestContext);
        }

        if (credential.Handler is not null)
        {
            throw new InvalidOperationException("Anthropic Files API requires an API key.");
        }

        var options = CreateOptions(settings, credential) with { RequestContext = requestContext };
        var model = new AnthropicMultimodalProvider(options, null, settings.EffectiveHttpHeaders, CredentialHttp.Factory(credential));
        if (options.RequestBody is { } body && body.TryGetProperty("messages", out _))
        {
            return model;
        }

        var files = new MultipartFilesClient(MultipartFilesClient.CreateTransport(), ProviderProtocol.Anthropic,
            credential.ApiKey, options.RequestTimeout, settings.EffectiveHttpHeaders,
            FileReusePolicy.Create(settings.ActiveProvider, credential.ApiKey, settings.EffectiveHttpHeaders),
            FileUploadPolicy.From(settings.ActiveProvider));
        return new DocumentFilesClient(model, files, fileRequests, requestContext,
            ResourceKinds.MaximumSessionUploadBytes, null, model.MeasureRequest, MaximumRequestBytes);
    }

    private static IStreamingMultimodalChatClient OpenMultimodal(
        HarnessSettings settings, ProviderCredential credential, Func<ProviderRequestContext>? requestContext)
    {
        var options = CreateOptions(settings, credential) with { RequestContext = requestContext };
        return new AnthropicMultimodalProvider(options, null, settings.EffectiveHttpHeaders, CredentialHttp.Factory(credential));
    }

    private static AnthropicOptions CreateOptions(HarnessSettings settings, ProviderCredential credential)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(credential);
        if (settings.ActiveProvider.RequiresApiKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(credential.ApiKey);
        }
        var provider = settings.ActiveProvider;
        var model = settings.ActiveModel;
        return new AnthropicOptions(
            credential.ApiKey,
            settings.Model,
            provider.BaseUri,
            maxTokens: settings.MaxOutputTokens,
            vendorName: provider.Name.Value,
            summarizeThinking: provider.ThinkingDisplay != ThinkingDisplay.Omitted,
            serviceTier: settings.ServiceTier,
            speed: settings.Speed,
            modelOptions: model.Options)
        {
            TokenCounting = settings.ActiveProvider.TokenCounting,
            RequestBody = settings.EffectiveRequestBody
        };
    }
}
