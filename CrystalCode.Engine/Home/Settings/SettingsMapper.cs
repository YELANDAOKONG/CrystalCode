using System.Text.Json;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home.Providers;

namespace CrystalCode.Engine.Home.Settings;

internal static class SettingsMapper
{
    public static IReadOnlyList<ProviderDefinition> ReadProviders(
        JsonElement? document)
    {
        if (document is null || document.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return [];
        }

        if (document.Value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Providers must be an object.");
        }

        var providers = new List<ProviderDefinition>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in document.Value.EnumerateObject())
        {
            var name = ProviderName.Parse(property.Name).Value;
            if (!names.Add(name))
            {
                throw new InvalidOperationException(
                    $"Provider '{name}' is listed more than once. Use an array under one name.");
            }

            var entry = property.Value;
            if (entry.ValueKind == JsonValueKind.Array)
            {
                if (entry.GetArrayLength() == 0)
                {
                    throw new InvalidOperationException(
                        $"Provider '{name}' must contain at least one protocol.");
                }

                foreach (var variant in entry.EnumerateArray())
                {
                    providers.Add(ReadProvider(name, ReadDocument(name, variant)));
                }
            }
            else
            {
                providers.Add(ReadProvider(name, ReadDocument(name, entry)));
            }
        }

        return providers;
    }

    public static JsonElement WriteProviders(ProviderCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var document = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, variants) in catalog.Providers)
        {
            document[name] = variants.Count == 1
                ? JsonSerializer.SerializeToElement(WriteProvider(variants[0]), HomeJson.Options)
                : JsonSerializer.SerializeToElement(
                    variants.Select(WriteProvider).ToArray(),
                    HomeJson.Options);
        }

        return JsonSerializer.SerializeToElement(document, HomeJson.Options);
    }

    /// <summary>
    /// Reads saved thinking selections in the nested form
    /// <c>{"provider": {"model": "effort"}}</c>. The flat
    /// <c>{"provider/model": "effort"}</c> form is also accepted.
    /// </summary>
    public static IReadOnlyDictionary<ThinkingSelectionKey, ThinkingSelection> ReadThinkingSelections(
        JsonElement? document)
    {
        var selections = new Dictionary<ThinkingSelectionKey, ThinkingSelection>();
        if (document is null
            || document.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return selections;
        }

        if (document.Value.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("thinkingSelections must be an object.");
        }

        foreach (var entry in document.Value.EnumerateObject())
        {
            if (entry.Value.ValueKind == JsonValueKind.Object)
            {
                ReadNestedThinkingSelections(entry, selections);
            }
            else
            {
                ReadFlatThinkingSelection(entry, selections);
            }
        }

        return selections;
    }

    /// <summary>
    /// Writes saved thinking selections in the nested form, sorted by provider
    /// and model.
    /// </summary>
    public static JsonElement WriteThinkingSelections(
        IReadOnlyDictionary<ThinkingSelectionKey, ThinkingSelection> selections)
    {
        ArgumentNullException.ThrowIfNull(selections);
        var document = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (key, selection) in selections
            .OrderBy(pair => pair.Key.Provider.Value, StringComparer.Ordinal)
            .ThenBy(pair => pair.Key.Model, StringComparer.Ordinal))
        {
            if (!document.TryGetValue(key.Provider.Value, out var models))
            {
                models = new Dictionary<string, string>(StringComparer.Ordinal);
                document[key.Provider.Value] = models;
            }

            models[key.Model] = selection.Value;
        }

        return JsonSerializer.SerializeToElement(document, HomeJson.Options);
    }

    /// <summary>
    /// Reads saved context budgets. The stored form is
    /// <c>{"provider": {"model": tokens}}</c>. The older flat
    /// <c>{"provider/model": tokens}</c> form is still accepted; both shapes
    /// may appear in one document while a file is being carried forward.
    /// Values must be positive token counts.
    /// </summary>
    public static IReadOnlyDictionary<ContextSelectionKey, int> ReadContextSelections(
        JsonElement? document)
    {
        var selections = new Dictionary<ContextSelectionKey, int>();
        if (document is null
            || document.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return selections;
        }

        if (document.Value.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("contextSelections must be an object.");
        }

        foreach (var entry in document.Value.EnumerateObject())
        {
            if (entry.Value.ValueKind == JsonValueKind.Object)
            {
                ReadNestedSelections(entry, selections);
            }
            else
            {
                ReadFlatSelection(entry, selections);
            }
        }

        return selections;
    }

    /// <summary>
    /// Writes saved context budgets in the nested form, sorted by provider
    /// and model so the file stays stable across saves.
    /// </summary>
    public static JsonElement WriteContextSelections(
        IReadOnlyDictionary<ContextSelectionKey, int> selections)
    {
        ArgumentNullException.ThrowIfNull(selections);

        var document = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach (var (key, window) in selections
            .OrderBy(pair => pair.Key.Provider.Value, StringComparer.Ordinal)
            .ThenBy(pair => pair.Key.Model, StringComparer.Ordinal))
        {
            if (!document.TryGetValue(key.Provider.Value, out var models))
            {
                models = new Dictionary<string, int>(StringComparer.Ordinal);
                document[key.Provider.Value] = models;
            }

            models[key.Model] = window;
        }

        return JsonSerializer.SerializeToElement(document, HomeJson.Options);
    }

    /// <summary>
    /// Reads saved service-tier or speed tokens. The stored form is
    /// <c>{"provider": {"model": "token"}}</c>. The older flat
    /// <c>{"provider/model": "token"}</c> form is still accepted.
    /// </summary>
    public static IReadOnlyDictionary<ContextSelectionKey, string> ReadTokenSelections(
        JsonElement? document,
        string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var selections = new Dictionary<ContextSelectionKey, string>();
        if (document is null
            || document.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return selections;
        }

        if (document.Value.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException($"{name} must be an object.");
        }

        foreach (var entry in document.Value.EnumerateObject())
        {
            if (entry.Value.ValueKind == JsonValueKind.Object)
            {
                ReadNestedTokens(entry, selections, name);
            }
            else
            {
                ReadFlatToken(entry, selections, name);
            }
        }

        return selections;
    }

    /// <summary>
    /// Writes saved tokens in the nested form, sorted by provider and model.
    /// </summary>
    public static JsonElement WriteTokenSelections(
        IReadOnlyDictionary<ContextSelectionKey, string> selections)
    {
        ArgumentNullException.ThrowIfNull(selections);
        var document = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (key, token) in selections
            .OrderBy(pair => pair.Key.Provider.Value, StringComparer.Ordinal)
            .ThenBy(pair => pair.Key.Model, StringComparer.Ordinal))
        {
            if (!document.TryGetValue(key.Provider.Value, out var models))
            {
                models = new Dictionary<string, string>(StringComparer.Ordinal);
                document[key.Provider.Value] = models;
            }

            models[key.Model] = token;
        }

        return JsonSerializer.SerializeToElement(document, HomeJson.Options);
    }

    private static ProviderDocument ReadDocument(string name, JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                $"Provider '{name}' must be an object or an array of objects.");
        }

        var modelNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in entry.EnumerateObject())
        {
            if (!string.Equals(property.Name, "models", StringComparison.OrdinalIgnoreCase)
                || property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var model in property.Value.EnumerateObject())
            {
                if (!modelNames.Add(model.Name))
                {
                    throw new InvalidOperationException(
                        $"Model '{model.Name}' is configured more than once "
                        + $"for provider '{name}'.");
                }
            }
        }

        return entry.Deserialize<ProviderDocument>(HomeJson.ProviderCatalogSerializerOptions)
            ?? throw new InvalidOperationException($"Provider '{name}' is invalid.");
    }

    private static ProviderDefinition ReadProvider(string name, ProviderDocument entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Protocol))
        {
            throw new InvalidOperationException(
                $"Provider '{name}' is missing protocol.");
        }

        if (string.IsNullOrWhiteSpace(entry.BaseUri)
            || !Uri.TryCreate(entry.BaseUri, UriKind.Absolute, out var baseUri))
        {
            throw new InvalidOperationException(
                $"Provider '{name}' is missing an absolute baseUri.");
        }

        var models = new Dictionary<string, ModelSettings>(StringComparer.Ordinal);
        if (entry.Models is not null)
        {
            foreach (var (model, modelEntry) in entry.Models)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(model);
                ArgumentNullException.ThrowIfNull(modelEntry);
                if (modelEntry.ContextWindow is not { } contextWindow)
                {
                    throw new InvalidOperationException(
                        $"Model '{model}' on provider '{name}' is missing contextWindow.");
                }

                if (modelEntry.TextTools == true
                    && !string.Equals(entry.Protocol.Trim(), ProviderProtocol.Responses.Value, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Model '{model}' on provider '{name}' declares textTools, which only the responses protocol supports.");
                }

                if (modelEntry.Responses is not null
                    && !string.Equals(entry.Protocol.Trim(), ProviderProtocol.Responses.Value, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Model '{model}' on provider '{name}' declares responses, which only the responses protocol supports.");
                }

                if (modelEntry.Options is { ValueKind: not JsonValueKind.Object })
                {
                    throw new InvalidOperationException(
                        $"Model '{model}' on provider '{name}' options must be a JSON object.");
                }

                BodySettings.RejectRemovedSampling(modelEntry.Options, $"Model '{model}' on provider '{name}'");
                if (modelEntry.Responses?.OmitSampling is not null)
                {
                    throw new InvalidOperationException(
                        $"Model '{model}' on provider '{name}' sets responses.omitSampling, which was removed. "
                        + "Use responses.omitMaxOutputTokens to leave out the output token cap.");
                }

                models[model] = new ModelSettings(
                    contextWindow,
                    contextWindows: modelEntry.ContextWindows,
                    maxTokens: modelEntry.MaxTokens,
                    thinking: modelEntry.Thinking ?? false,
                    thinkingEfforts: modelEntry.ThinkingEfforts,
                    thinkingCanDisable: modelEntry.ThinkingCanDisable ?? true,
                    imageInput: modelEntry.ImageInput ?? false,
                    audioInput: modelEntry.AudioInput ?? false,
                    videoInput: modelEntry.VideoInput ?? false,
                    fileInput: modelEntry.FileInput ?? false,
                    textTools: modelEntry.TextTools ?? false,
                    serviceTiers: modelEntry.ServiceTiers,
                    speeds: modelEntry.Speeds,
                    options: modelEntry.Options,
                    responses: modelEntry.Responses is { } shape
                        ? new ResponsesRequestSettings(
                            shape.SystemAsInstructions,
                            shape.IncludeEncryptedReasoning,
                            shape.OmitMaxOutputTokens,
                            shape.SystemAsDeveloper,
                            shape.SessionAffinity,
                            shape.PromptCacheKey,
                            shape.TurnAffinity,
                            shape.ClientRequestId)
                        : null,
                    body: BodySettings.Read(modelEntry.Body, $"Model '{model}' on provider '{name}'"),
                    nativeTools: modelEntry.NativeTools);
            }
        }

        var protocol = ProviderProtocol.Parse(entry.Protocol);
        var type = ProviderTypeText.Parse(name, entry.Type);
        var options = EndpointOptionsReader.Read(name, protocol, entry.Options);
        return new ProviderDefinition(
            ProviderName.Parse(name),
            protocol,
            baseUri,
            models,
            entry.Organization,
            entry.Project,
            entry.ReplayReasoningContent ?? false,
            string.IsNullOrWhiteSpace(entry.TokenLimit)
                ? null
                : TokenLimitStyle.Parse(entry.TokenLimit),
            entry.ApiKeyEnvironment,
            entry.ApiKey,
            entry.RequiresApiKey,
            options.ThinkingDisplay,
            ReadResourceTrim(entry.ResourceTrim),
            entry.RequireAssistantContent ?? false,
            HeaderSettings.Read(entry.HttpHeaders, $"provider {name} httpHeaders", allowNull: true),
            type,
            entry.Integration,
            BodySettings.Read(entry.Body, $"Provider '{name}'"),
            options.FilesApi,
            entry.NativeTools,
            options.TokenCounting,
            options.FileReuse,
            options.FileExpiryHours,
            options.FileUploadStrategy,
            options.FileUploadThreshold);
    }

    private static ResourceTrimOverride? ReadResourceTrim(ProviderResourceTrimDocument? document) =>
        document is null
            ? null
            : new ResourceTrimOverride(
                document.KeepRecent,
                document.Slack,
                document.MaxBytes,
                document.IncludeUserResources);

    private static ProviderResourceTrimDocument? WriteResourceTrim(ResourceTrimOverride? resourceTrim) =>
        resourceTrim is null
            ? null
            : new ProviderResourceTrimDocument
            {
                KeepRecent = resourceTrim.KeepRecent,
                Slack = resourceTrim.Slack,
                MaxBytes = resourceTrim.MaxBytes,
                IncludeUserResources = resourceTrim.IncludeUserResources
            };

    private static ProviderDocument WriteProvider(ProviderDefinition provider)
    {
        var models = new Dictionary<string, ModelDocument>(StringComparer.Ordinal);
        foreach (var (model, settings) in provider.Models)
        {
            models[model] = new ModelDocument
            {
                ContextWindow = settings.ContextWindow,
                ContextWindows = settings.ContextWindows.SequenceEqual([settings.ContextWindow])
                    ? null
                    : [.. settings.ContextWindows],
                Options = settings.Options,
                Body = settings.Body,
                NativeTools = settings.NativeTools,
                MaxTokens = settings.MaxTokens,
                Thinking = settings.Thinking ? true : null,
                ThinkingEfforts = settings.ThinkingEfforts.Count == 0
                    ? null
                    : [.. settings.ThinkingEfforts],
                ImageInput = settings.ImageInput ? true : null,
                ThinkingCanDisable = settings.ThinkingCanDisable ? null : false,
                AudioInput = settings.AudioInput ? true : null,
                VideoInput = settings.VideoInput ? true : null,
                FileInput = settings.FileInput ? true : null,
                TextTools = settings.TextTools ? true : null,
                Responses = settings.Responses is { } responses
                    ? new ResponsesRequestDocument
                    {
                        SystemAsInstructions = responses.SystemAsInstructions,
                        IncludeEncryptedReasoning = responses.IncludeEncryptedReasoning,
                        OmitMaxOutputTokens = responses.OmitMaxOutputTokens,
                        SystemAsDeveloper = responses.SystemAsDeveloper,
                        SessionAffinity = responses.SessionAffinity,
                        PromptCacheKey = responses.PromptCacheKey,
                        TurnAffinity = responses.TurnAffinity,
                        ClientRequestId = responses.ClientRequestId
                    }
                    : null,
                ServiceTiers = settings.ServiceTiers.Count == 0
                    ? null
                    : [.. settings.ServiceTiers],
                Speeds = settings.Speeds.Count == 0
                    ? null
                    : [.. settings.Speeds]
            };
        }

        return new ProviderDocument
        {
            Type = provider.Type == ProviderType.Authentication ? ProviderTypeText.Authentication : null,
            Integration = provider.Integration,
            Protocol = provider.Protocol.Value,
            BaseUri = provider.BaseUri.AbsoluteUri,
            Organization = provider.Organization,
            Project = provider.Project,
            ReplayReasoningContent = provider.ReplayReasoningContent,
            RequireAssistantContent = provider.RequireAssistantContent ? true : null,
            TokenLimit = provider.TokenLimit.Value,
            ApiKeyEnvironment = provider.ApiKeyEnvironment,
            ApiKey = provider.ApiKey,
            RequiresApiKey = provider.Type == ProviderType.Authentication
                || provider.RequiresApiKey == (provider.Protocol != ProviderProtocol.Ollama)
                    ? null
                    : provider.RequiresApiKey,
            Options = EndpointOptionsReader.Write(provider),
            ResourceTrim = WriteResourceTrim(provider.ResourceTrim),
            HttpHeaders = HeaderSettings.Write(provider.HttpHeaders),
            Body = provider.Body,
            NativeTools = provider.NativeTools,
            Models = models
        };
    }

    private static void ReadNestedSelections(
        JsonProperty providerEntry,
        Dictionary<ContextSelectionKey, int> selections)
    {
        if (!ProviderName.TryParse(providerEntry.Name, out var provider) || provider is null)
        {
            throw new JsonException(
                $"contextSelections provider '{providerEntry.Name}' is not a valid provider name.");
        }

        foreach (var modelEntry in providerEntry.Value.EnumerateObject())
        {
            var model = modelEntry.Name;
            if (!IsExactModelId(model))
            {
                throw new JsonException(
                    $"contextSelections model '{model}' under '{provider.Value}' "
                    + "must not be blank or padded with whitespace.");
            }

            if (!TryReadWindow(modelEntry.Value, out var window))
            {
                throw new JsonException(
                    $"contextSelections value for '{provider.Value}/{model}' "
                    + "must be a positive token count.");
            }

            AddSelection(selections, new ContextSelectionKey(provider, model), window);
        }
    }

    private static void ReadNestedThinkingSelections(
        JsonProperty providerEntry,
        Dictionary<ThinkingSelectionKey, ThinkingSelection> selections)
    {
        if (!ProviderName.TryParse(providerEntry.Name, out var provider) || provider is null)
        {
            throw new JsonException(
                $"thinkingSelections provider '{providerEntry.Name}' is not a valid provider name.");
        }

        foreach (var modelEntry in providerEntry.Value.EnumerateObject())
        {
            AddThinkingSelection(
                selections,
                provider,
                modelEntry.Name,
                modelEntry.Value,
                $"thinkingSelections value for '{provider.Value}/{modelEntry.Name}'");
        }
    }

    private static void ReadFlatThinkingSelection(
        JsonProperty entry,
        Dictionary<ThinkingSelectionKey, ThinkingSelection> selections)
    {
        var separator = entry.Name.IndexOf('/');
        if (separator <= 0
            || separator == entry.Name.Length - 1
            || !ProviderName.TryParse(entry.Name[..separator], out var provider)
            || provider is null)
        {
            throw new JsonException(
                $"thinkingSelections key '{entry.Name}' must be provider/model with a valid provider name.");
        }

        var model = entry.Name[(separator + 1)..];
        AddThinkingSelection(
            selections,
            provider,
            model,
            entry.Value,
            $"thinkingSelections value for '{entry.Name}'");
    }

    private static void AddThinkingSelection(
        Dictionary<ThinkingSelectionKey, ThinkingSelection> selections,
        ProviderName provider,
        string model,
        JsonElement value,
        string label)
    {
        if (!IsExactModelId(model))
        {
            throw new JsonException(
                $"thinkingSelections model '{model}' under '{provider.Value}' "
                + "must not be blank or padded with whitespace.");
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new JsonException(label + " must be a thinking selection.");
        }

        ThinkingSelection selection;
        try
        {
            selection = ThinkingSelection.Parse(value.GetString() ?? string.Empty);
        }
        catch (ArgumentException exception)
        {
            throw new JsonException(label + " is invalid.", exception);
        }

        var key = new ThinkingSelectionKey(provider, model);
        if (!selections.TryAdd(key, selection))
        {
            throw new JsonException($"thinkingSelections lists '{key}' more than once.");
        }
    }

    private static void ReadFlatSelection(
        JsonProperty entry,
        Dictionary<ContextSelectionKey, int> selections)
    {
        var separator = entry.Name.IndexOf('/');
        if (separator <= 0
            || separator == entry.Name.Length - 1
            || !ProviderName.TryParse(entry.Name[..separator], out var provider)
            || provider is null)
        {
            throw new JsonException(
                $"contextSelections key '{entry.Name}' must be provider/model "
                + "with a valid provider name.");
        }

        var model = entry.Name[(separator + 1)..];
        if (!IsExactModelId(model))
        {
            throw new JsonException(
                $"contextSelections model '{model}' under '{provider.Value}' "
                + "must not be blank or padded with whitespace.");
        }

        if (!TryReadWindow(entry.Value, out var window))
        {
            throw new JsonException(
                $"contextSelections value for '{entry.Name}' must be a positive token count.");
        }

        AddSelection(selections, new ContextSelectionKey(provider, model), window);
    }

    private static void AddSelection(
        Dictionary<ContextSelectionKey, int> selections,
        ContextSelectionKey key,
        int window)
    {
        if (!selections.TryAdd(key, window))
        {
            throw new JsonException($"contextSelections lists '{key}' more than once.");
        }
    }

    private static bool IsExactModelId(string model) =>
        model.Length > 0 && string.Equals(model, model.Trim(), StringComparison.Ordinal);

    private static void ReadNestedTokens(
        JsonProperty providerEntry,
        Dictionary<ContextSelectionKey, string> selections,
        string name)
    {
        if (!ProviderName.TryParse(providerEntry.Name, out var provider) || provider is null)
        {
            throw new JsonException(
                $"{name} provider '{providerEntry.Name}' is not a valid provider name.");
        }

        foreach (var modelEntry in providerEntry.Value.EnumerateObject())
        {
            var model = modelEntry.Name;
            if (!IsExactModelId(model))
            {
                throw new JsonException(
                    $"{name} model '{model}' under '{provider.Value}' "
                    + "must not be blank or padded with whitespace.");
            }

            if (!TryReadToken(modelEntry.Value, out var token))
            {
                throw new JsonException(
                    $"{name} value for '{provider.Value}/{model}' must be a token that "
                    + "starts with a letter and then uses only letters, digits, underscores, and hyphens.");
            }

            AddToken(selections, new ContextSelectionKey(provider, model), token, name);
        }
    }

    private static void ReadFlatToken(
        JsonProperty entry,
        Dictionary<ContextSelectionKey, string> selections,
        string name)
    {
        var separator = entry.Name.IndexOf('/');
        if (separator <= 0
            || separator == entry.Name.Length - 1
            || !ProviderName.TryParse(entry.Name[..separator], out var provider)
            || provider is null)
        {
            throw new JsonException(
                $"{name} key '{entry.Name}' must be provider/model with a valid provider name.");
        }

        var model = entry.Name[(separator + 1)..];
        if (!IsExactModelId(model))
        {
            throw new JsonException(
                $"{name} model '{model}' under '{provider.Value}' "
                + "must not be blank or padded with whitespace.");
        }

        if (!TryReadToken(entry.Value, out var token))
        {
            throw new JsonException(
                $"{name} value for '{entry.Name}' must be a token that "
                + "starts with a letter and then uses only letters, digits, underscores, and hyphens.");
        }

        AddToken(selections, new ContextSelectionKey(provider, model), token, name);
    }

    private static void AddToken(
        Dictionary<ContextSelectionKey, string> selections,
        ContextSelectionKey key,
        string token,
        string name)
    {
        if (!selections.TryAdd(key, token))
        {
            throw new JsonException($"{name} lists '{key}' more than once.");
        }
    }

    private static bool TryReadToken(JsonElement value, out string token)
    {
        token = string.Empty;
        return value.ValueKind == JsonValueKind.String
            && CatalogToken.TryNormalize(value.GetString() ?? string.Empty, out token);
    }

    private static bool TryReadWindow(JsonElement value, out int window)
    {
        window = 0;
        return value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out window)
            && window > 0;
    }
}
