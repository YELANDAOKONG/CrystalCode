using Crystal.Chat;
using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Gemini;

namespace CrystalCode.Connections.Gemini;

public sealed class GeminiClientFactory : IChatClientFactory
{
    private readonly Func<TimeSpan, HttpClient> _createFilesTransport;
    private readonly int _inlineRequestLimit;

    public GeminiClientFactory()
        : this(timeout => new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = timeout })
    {
    }

    internal GeminiClientFactory(
        Func<TimeSpan, HttpClient> createFilesTransport,
        int inlineRequestLimit = GeminiUploadMultimodalClient.DefaultInlineRequestLimit)
    {
        _createFilesTransport = createFilesTransport;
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
        return new GeminiProvider(options, CredentialHttp.Client(credential, options.RequestTimeout), settings.EffectiveHttpHeaders);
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

        var transport = _createFilesTransport(options.RequestTimeout);
        // Upload and processing deadlines belong to GeminiFilesClient. A client-wide timeout
        // would cap a large upload at the chat request budget.
        var filesTransport = _createFilesTransport(Timeout.InfiniteTimeSpan);
        try
        {
            var provider = new GeminiMultimodalProvider(options, transport, settings.EffectiveHttpHeaders);
            var files = new GeminiFilesClient(filesTransport, credential.ApiKey, options.RequestTimeout);
            return new GeminiUploadMultimodalClient(provider, files, fileRequests, transport, filesTransport, _inlineRequestLimit,
                () => requestContext().ReportAttachmentUpload);
        }
        catch
        {
            transport.Dispose();
            filesTransport.Dispose();
            throw;
        }
    }

    private static IStreamingMultimodalChatClient OpenMultimodal(
        HarnessSettings settings, ProviderCredential credential, Func<ProviderRequestContext>? requestContext)
    {
        var options = CreateOptions(settings, credential) with { RequestContext = requestContext };
        return new GeminiMultimodalProvider(options, CredentialHttp.Client(credential, options.RequestTimeout), settings.EffectiveHttpHeaders);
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
            RequestBody = settings.EffectiveRequestBody
        };
    }
}
