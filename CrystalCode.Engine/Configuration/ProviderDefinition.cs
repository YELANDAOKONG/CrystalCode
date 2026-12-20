using System.Collections.ObjectModel;

namespace CrystalCode.Engine.Configuration;

/// <summary>
/// One named provider endpoint and its model table.
/// </summary>
public sealed record ProviderDefinition
{
    public ProviderDefinition(
        ProviderName name,
        ProviderProtocol protocol,
        Uri baseUri,
        IReadOnlyDictionary<string, ModelSettings> models,
        string? organization = null,
        string? project = null,
        bool replayReasoningContent = false,
        TokenLimitStyle? tokenLimit = null,
        string? apiKeyEnvironment = null,
        string? apiKey = null,
        bool? requiresApiKey = null,
        ThinkingDisplay? thinkingDisplay = null,
        ResourceTrimOverride? resourceTrim = null,
        bool requireAssistantContent = false,
        IReadOnlyDictionary<string, string?>? httpHeaders = null,
        ProviderType type = ProviderType.Key,
        string? integration = null,
        System.Text.Json.JsonElement? body = null,
        bool filesApi = false,
        System.Text.Json.JsonElement? nativeTools = null,
        bool tokenCounting = false,
        bool fileReuse = true,
        int? fileExpiryHours = null,
        string fileUploadStrategy = "auto",
        int fileUploadThreshold = DefaultFileUploadThreshold)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(protocol);
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentNullException.ThrowIfNull(models);

        if (!baseUri.IsAbsoluteUri)
        {
            throw new ArgumentException("Base URI must be absolute.", nameof(baseUri));
        }

        if (thinkingDisplay is not null
            && thinkingDisplay != ThinkingDisplay.Summarized
            && thinkingDisplay != ThinkingDisplay.Omitted)
        {
            throw new ArgumentException(
                "Thinking display must be summarized or omitted.",
                nameof(thinkingDisplay));
        }

        if (thinkingDisplay is not null && protocol != ProviderProtocol.Anthropic)
        {
            throw new ArgumentException(
                "Thinking display is only valid for the anthropic protocol.",
                nameof(thinkingDisplay));
        }

        if (tokenCounting && protocol != ProviderProtocol.Anthropic
            && protocol != ProviderProtocol.Responses && protocol != ProviderProtocol.Gemini)
        {
            throw new ArgumentException($"Protocol '{protocol.Value}' does not support token counting.", nameof(tokenCounting));
        }

        if (filesApi && (type != ProviderType.Key || requiresApiKey == false || !IsOfficialFilesEndpoint(protocol, baseUri)))
        {
            var endpoint = protocol == ProviderProtocol.Gemini ? "an official Gemini Developer API endpoint"
                : "an official Anthropic or OpenAI Responses endpoint";
            throw new ArgumentException(
                $"Provider '{name.Value}' can enable the Files API only on {endpoint} using an API key.",
                nameof(filesApi));
        }

        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type));
        }

        if (type == ProviderType.Authentication)
        {
            if (string.IsNullOrWhiteSpace(integration))
            {
                throw new ArgumentException(
                    $"Provider '{name.Value}' has type authentication and needs an integration.",
                    nameof(integration));
            }

            if (models.Count == 0)
            {
                throw new ArgumentException(
                    $"Provider '{name.Value}' has type authentication and must list its own models.",
                    nameof(models));
            }
        }
        else if (!string.IsNullOrWhiteSpace(integration))
        {
            throw new ArgumentException(
                $"Provider '{name.Value}' names an integration but its type is not authentication.",
                nameof(integration));
        }

        Name = name;
        Type = type;
        Integration = type == ProviderType.Authentication ? integration!.Trim() : null;
        Protocol = protocol;
        BaseUri = baseUri;
        Models = new ReadOnlyDictionary<string, ModelSettings>(
            new Dictionary<string, ModelSettings>(models, StringComparer.Ordinal));
        Organization = organization;
        Project = project;
        ReplayReasoningContent = replayReasoningContent
            || protocol == ProviderProtocol.DeepSeek;
        RequireAssistantContent = requireAssistantContent;
        TokenLimit = tokenLimit ?? TokenLimitStyle.ForProtocol(protocol);
        ApiKeyEnvironment = apiKeyEnvironment;
        ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        RequiresApiKey = type == ProviderType.Key
            && (requiresApiKey ?? protocol != ProviderProtocol.Ollama);
        ResourceTrim = resourceTrim;
        HttpHeaders = HeaderSettings.Copy(httpHeaders);
        NativeTools = NativeToolSettings.Read(nativeTools);
        Body = body is { ValueKind: System.Text.Json.JsonValueKind.Object } ? body.Value.Clone() : null;
        if (fileExpiryHours is { } hours && (!filesApi || !fileReuse || protocol == ProviderProtocol.Gemini
            || hours < 1 || hours > (protocol == ProviderProtocol.Anthropic ? 2160 : 720)))
        {
            throw new ArgumentException(
                "File expiry requires reusable uploads and must be 1 to 720 hours for OpenAI or 1 to 2160 hours for Anthropic.",
                nameof(fileExpiryHours));
        }

        if (fileUploadStrategy is not ("auto" or "always" or "largeOnly"))
        {
            throw new ArgumentException("File upload strategy must be auto, always or largeOnly.", nameof(fileUploadStrategy));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fileUploadThreshold);
        FileUploadStrategy = fileUploadStrategy;
        FileUploadThreshold = fileUploadThreshold;
        FilesApi = filesApi;
        FileReuse = fileReuse;
        FileExpiryHours = fileExpiryHours;
        TokenCounting = tokenCounting;
        ThinkingDisplay = thinkingDisplay == ThinkingDisplay.Omitted
            ? ThinkingDisplay.Omitted
            : null;
    }

    public ProviderName Name { get; }

    public ProviderType Type { get; }

    /// <summary>
    /// Gets the registered authentication integration id, or null for a key provider.
    /// </summary>
    public string? Integration { get; }

    public ProviderProtocol Protocol { get; }

    public Uri BaseUri { get; }

    public IReadOnlyDictionary<string, ModelSettings> Models { get; }

    public string? Organization { get; }

    public string? Project { get; }

    public bool ReplayReasoningContent { get; }

    /// <summary>
    /// Gets whether an assistant message with no text is sent with an empty
    /// string content. Only the <c>openai</c> protocol uses it.
    /// </summary>
    public bool RequireAssistantContent { get; }

    public TokenLimitStyle TokenLimit { get; }

    public string? ApiKeyEnvironment { get; }

    /// <summary>
    /// Gets the configured API key text: a literal value, <c>{env:NAME}</c>,
    /// or <c>{file:path}</c>.
    /// </summary>
    public string? ApiKey { get; }

    public bool RequiresApiKey { get; }

    /// <summary>
    /// Gets the Anthropic thinking-text request. Null uses summarized text
    /// and is not written to a provider file.
    /// </summary>
    public ThinkingDisplay? ThinkingDisplay { get; }

    public const int DefaultFileUploadThreshold = 256 * 1024;

    public string FileUploadStrategy { get; }

    public int FileUploadThreshold { get; }

    /// <summary>Gets whether this endpoint explicitly enables the Files API.</summary>
    public bool FilesApi { get; }

    public bool FileReuse { get; }

    public int? FileExpiryHours { get; }

    /// <summary>Whether the endpoint allows explicit input token count requests.</summary>
    public bool TokenCounting { get; }

    /// <summary>
    /// Gets the resource trim limits this endpoint sets, or null to use the global ones.
    /// </summary>
    public ResourceTrimOverride? ResourceTrim { get; }

    public IReadOnlyDictionary<string, string?> HttpHeaders { get; }

    /// <summary>
    /// Gets the JSON object merged into every request body sent to this
    /// endpoint. A model's own body is applied after it.
    /// </summary>
    public System.Text.Json.JsonElement? Body { get; }

    /// <summary>Provider-native declarations. An empty array explicitly disables inheritance.</summary>
    public System.Text.Json.JsonElement? NativeTools { get; }

    /// <summary>
    /// Returns this endpoint with a different model table and every other
    /// setting unchanged.
    /// </summary>
    public ProviderDefinition WithModels(IReadOnlyDictionary<string, ModelSettings> models) => new(
        Name,
        Protocol,
        BaseUri,
        models,
        Organization,
        Project,
        ReplayReasoningContent,
        TokenLimit,
        ApiKeyEnvironment,
        ApiKey,
        RequiresApiKey,
        ThinkingDisplay,
        ResourceTrim,
        RequireAssistantContent,
        HttpHeaders,
        Type,
        Integration,
        Body,
        FilesApi,
        NativeTools,
        TokenCounting,
        FileReuse,
        FileExpiryHours,
        FileUploadStrategy,
        FileUploadThreshold);

    public bool TryGetModel(string model, out ModelSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return Models.TryGetValue(model, out settings!);
    }

    private static bool IsOfficialFilesEndpoint(ProviderProtocol protocol, Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0
        && ((protocol == ProviderProtocol.Gemini && uri.IdnHost == "generativelanguage.googleapis.com"
                && uri.AbsolutePath is "/v1" or "/v1/" or "/v1beta" or "/v1beta/")
            || (uri.AbsolutePath is "/v1" or "/v1/"
                && ((protocol == ProviderProtocol.Anthropic && uri.IdnHost == "api.anthropic.com")
                    || (protocol == ProviderProtocol.Responses && uri.IdnHost == "api.openai.com"))));

    public override string ToString() => Name.Value;
}
