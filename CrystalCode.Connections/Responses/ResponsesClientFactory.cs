using Crystal.Chat;
using Crystal.Multimodal.Chat;

using CrystalCode.Connections.Files;
using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Tools;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Responses;

namespace CrystalCode.Connections.Responses;

/// <summary>
/// Builds the Responses client. It is the one built-in protocol that can
/// send requests through an authentication integration's handler.
/// </summary>
public sealed class ResponsesClientFactory : IChatClientFactory
{
    private const int CombinedDocumentBytes = 50_000_000;

    public bool CanCreate(ProviderProtocol protocol)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        return protocol == ProviderProtocol.Responses;
    }

    /// <summary>
    /// The one built-in tool that takes a single block of text. Offering it
    /// as a free-form tool lets the model write the patch directly instead of
    /// wrapping it in JSON. A model offers it only when the operator declared
    /// <c>textTools</c>.
    /// </summary>
    internal static IReadOnlyList<TextToolBinding> TextToolsFor(ModelSettings model) =>
        model.TextTools ? [new TextToolBinding(ApplyPatchTool.ToolName, ApplyPatchTool.TextProperty)] : [];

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
        return new ResponsesProvider(
            options,
            null, settings.EffectiveHttpHeaders, CredentialHttp.Factory(credential));
    }

    public IStreamingMultimodalChatClient CreateMultimodal(
        HarnessSettings settings,
        ProviderCredential credential) =>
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
            throw new InvalidOperationException("OpenAI Files API requires an API key.");
        }

        var options = CreateOptions(settings, credential) with { RequestContext = requestContext };
        var model = new ResponsesMultimodalProvider(options, null, settings.EffectiveHttpHeaders, CredentialHttp.Factory(credential));
        if (options.RequestBody is { } body && body.TryGetProperty("input", out _))
        {
            return model;
        }

        var files = new MultipartFilesClient(MultipartFilesClient.CreateTransport(), ProviderProtocol.Responses,
            credential.ApiKey, options.RequestTimeout, settings.EffectiveHttpHeaders,
            FileReusePolicy.Create(settings.ActiveProvider, credential.ApiKey, settings.EffectiveHttpHeaders),
            FileUploadPolicy.From(settings.ActiveProvider));
        return new DocumentFilesClient(model, files, fileRequests, requestContext,
            CombinedDocumentBytes - 1, CombinedDocumentBytes);
    }

    private static IStreamingMultimodalChatClient OpenMultimodal(
        HarnessSettings settings, ProviderCredential credential, Func<ProviderRequestContext>? requestContext)
    {
        var options = CreateOptions(settings, credential) with { RequestContext = requestContext };
        return new ResponsesMultimodalProvider(
            options,
            null, settings.EffectiveHttpHeaders, CredentialHttp.Factory(credential));
    }

    // OpenAI routes GPT-5.6 and later automatically. A key on those models
    // partitions cache accounting. Keep stable routing for unversioned aliases.
    private static bool UsesAutomaticRouting(string model)
    {
        if (!model.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var version = model.AsSpan(4);
        var suffix = version.IndexOf('-');
        if (suffix >= 0)
        {
            version = version[..suffix];
        }

        var dot = version.IndexOf('.');
        var major = dot < 0 ? version : version[..dot];
        return int.TryParse(major, out var generation)
            && (generation > 5 || (generation == 5 && dot >= 0
                && int.TryParse(version[(dot + 1)..], out var minor) && minor >= 6));
    }

    internal static ResponsesOptions CreateOptions(
        HarnessSettings settings,
        ProviderCredential credential)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(credential);
        if (settings.ActiveProvider.RequiresApiKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(credential.ApiKey);
        }
        var provider = settings.ActiveProvider;
        var model = settings.ActiveModel;
        var shape = model.Responses;
        var accountEndpoint = credential.Handler is not null;
        var officialEndpoint = provider.BaseUri.AbsoluteUri is
            "https://api.openai.com/v1/" or "https://api.openai.com/v1";
        var chatGpt = officialEndpoint && accountEndpoint && provider.Integration == "chatgpt";
        var openAi = officialEndpoint && (!accountEndpoint || chatGpt);
        var sessionAffinity = chatGpt && shape?.SessionAffinity != false;
        // Honor an existing explicit choice of system-message format.
        var systemAsDeveloper = shape?.SystemAsDeveloper
            ?? (shape?.SystemAsInstructions is null && officialEndpoint);
        return new ResponsesOptions(
            credential.ApiKey,
            settings.Model,
            provider.BaseUri,
            maxTokens: settings.MaxOutputTokens,
            vendorName: provider.Name.Value,
            serviceTier: settings.ServiceTier,
            speed: settings.Speed,
            textTools: TextToolsFor(model),
            modelOptions: model.Options,
            // Account endpoints reject system items and the output token cap.
            requestShape: new ResponsesRequestShape(
                shape?.SystemAsInstructions ?? accountEndpoint,
                shape?.IncludeEncryptedReasoning ?? true,
                shape?.OmitMaxOutputTokens ?? accountEndpoint,
                SystemAsDeveloper: systemAsDeveloper,
                CompleteOverStream: accountEndpoint && officialEndpoint,
                SessionAffinity: sessionAffinity,
                PromptCacheKey: openAi && (shape?.PromptCacheKey ?? !UsesAutomaticRouting(settings.Model)),
                TurnAffinity: chatGpt && (shape?.TurnAffinity ?? sessionAffinity),
                ClientRequestId: openAi && (shape?.ClientRequestId ?? sessionAffinity))
            {
                AudioInput = model.AudioInput,
                HostedVideoInput = model.VideoInput && provider.FilesApi
            })
        {
            TokenCounting = settings.ActiveProvider.TokenCounting,
            RequestBody = settings.EffectiveRequestBody
        };
    }
}
