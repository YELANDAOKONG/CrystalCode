using Crystal.Chat;
using Crystal.Multimodal.Chat;

using CrystalCode.Connections.Files;
using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Gemini;

namespace CrystalCode.Connections.Gemini;

public sealed class GeminiClientFactory : IChatClientFactory
{
    private readonly Func<TimeSpan, HttpMessageHandler> _createFilesHandler;
    private readonly int _inlineRequestLimit;

    public GeminiClientFactory()
        : this(_ => new SocketsHttpHandler { AllowAutoRedirect = false })
    {
    }

    internal GeminiClientFactory(
        Func<TimeSpan, HttpMessageHandler> createFilesHandler,
        int inlineRequestLimit = GeminiUploadMultimodalClient.DefaultInlineRequestLimit)
    {
        _createFilesHandler = createFilesHandler;
        _inlineRequestLimit = inlineRequestLimit;
    }

    public bool CanCreate(ProviderProtocol protocol)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        return protocol == ProviderProtocol.Gemini;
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
        return new GeminiProvider(options, null, settings.EffectiveHttpHeaders, CredentialHttp.Factory(credential));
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
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.ActiveProvider.FilesApi)
        {
            return OpenMultimodal(settings, credential, requestContext);
        }

        ArgumentNullException.ThrowIfNull(fileRequests);
        var options = CreateOptions(settings, credential) with { RequestContext = requestContext };
        if (credential.Handler is not null || string.IsNullOrWhiteSpace(credential.ApiKey))
        {
            throw new InvalidOperationException("Gemini Files API requires an API key.");
        }

        var transport = credential.CreateInferenceHttpClient(options.RequestTimeout, _createFilesHandler(options.RequestTimeout));
        HttpClient? filesTransport = null;
        try
        {
            // Upload and processing deadlines belong to GeminiFilesClient.
            filesTransport = new HttpClient(_createFilesHandler(Timeout.InfiniteTimeSpan))
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            var provider = new GeminiMultimodalProvider(options, transport, settings.EffectiveHttpHeaders);
            var files = new GeminiFilesClient(filesTransport, credential.ApiKey, options.RequestTimeout);
            return new GeminiUploadMultimodalClient(provider, files, fileRequests, transport, filesTransport, _inlineRequestLimit,
                () => requestContext().ReportAttachmentUpload,
                FileReusePolicy.Create(settings.ActiveProvider, credential.ApiKey, settings.EffectiveHttpHeaders),
                FileUploadPolicy.From(settings.ActiveProvider));
        }
        catch
        {
            transport.Dispose();
            filesTransport?.Dispose();
            throw;
        }
    }

    private static IStreamingMultimodalChatClient OpenMultimodal(
        HarnessSettings settings, ProviderCredential credential, Func<ProviderRequestContext>? requestContext)
    {
        var options = CreateOptions(settings, credential) with { RequestContext = requestContext };
        return new GeminiMultimodalProvider(options, null, settings.EffectiveHttpHeaders, CredentialHttp.Factory(credential));
    }

    private static GeminiOptions CreateOptions(HarnessSettings settings, ProviderCredential credential)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(credential);
        if (settings.ActiveProvider.RequiresApiKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(credential.ApiKey);
        }
        var provider = settings.ActiveProvider;
        var model = settings.ActiveModel;
        return new GeminiOptions(
            credential.ApiKey,
            settings.Model,
            provider.BaseUri,
            maxTokens: settings.MaxOutputTokens,
            vendorName: provider.Name.Value,
            serviceTier: settings.ServiceTier,
            speed: settings.Speed,
            modelOptions: model.Options)
        {
            TokenCounting = settings.ActiveProvider.TokenCounting,
            RequestBody = settings.EffectiveRequestBody
        };
    }
}
