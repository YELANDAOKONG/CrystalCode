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
        bool filesApi = false)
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

        if (filesApi && (protocol != ProviderProtocol.Gemini || type != ProviderType.Key
            || requiresApiKey == false || !IsOfficialGeminiEndpoint(baseUri)))
        {
            throw new ArgumentException(
                $"Provider '{name.Value}' can enable the Files API only on an official Gemini Developer API endpoint using an API key.",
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
        Body = body is { ValueKind: System.Text.Json.JsonValueKind.Object } ? body.Value.Clone() : null;
        FilesApi = filesApi;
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

    /// <summary>Gets whether this endpoint explicitly enables the Gemini Files API.</summary>
    public bool FilesApi { get; }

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
        FilesApi);

    public bool TryGetModel(string model, out ModelSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return Models.TryGetValue(model, out settings!);
    }

    private static bool IsOfficialGeminiEndpoint(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        && uri.IdnHost == "generativelanguage.googleapis.com"
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0
        && uri.AbsolutePath is "/v1" or "/v1/" or "/v1beta" or "/v1beta/";

    public override string ToString() => Name.Value;
}
