using System.Text.Json;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Home.Providers;

/// <summary>
/// Reads and writes the endpoint <c>options</c> object. The document shape is
/// an open object of JSON scalars. Recognized names are interpreted per protocol.
/// </summary>
internal static class EndpointOptionsReader
{
    public static (ThinkingDisplay? ThinkingDisplay, bool FilesApi, bool TokenCounting, bool FileReuse, int? FileExpiryHours,
        string FileUploadStrategy, int FileUploadThreshold) Read(
        string provider,
        ProviderProtocol protocol,
        JsonElement? options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(protocol);
        if (options is null
            || options.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return (null, false, false, true, null, "auto", ProviderDefinition.DefaultFileUploadThreshold);
        }

        if (options.Value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                $"Provider '{provider}' options must be an object.");
        }

        ThinkingDisplay? display = null;
        var filesApi = false;
        var fileReuse = true;
        var strategy = "auto";
        var threshold = ProviderDefinition.DefaultFileUploadThreshold;
        int? fileExpiryHours = null;
        var tokenCounting = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in options.Value.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                throw new InvalidOperationException(
                    $"Provider '{provider}' option '{property.Name}' is listed more than once.");
            }

            if (!IsScalar(property.Value.ValueKind))
            {
                throw new InvalidOperationException(
                    $"Provider '{provider}' option '{property.Name}' must be a JSON scalar.");
            }

            if (property.Name.Equals("thinkingDisplay", StringComparison.OrdinalIgnoreCase))
            {
                if (protocol != ProviderProtocol.Anthropic)
                {
                    throw new InvalidOperationException(
                        $"Option 'thinkingDisplay' is not valid for protocol '{protocol.Value}' on provider '{provider}'.");
                }

                display = ReadThinkingDisplay(provider, property.Value);
                continue;
            }

            if (property.Name.Equals("fileExpiryHours", StringComparison.OrdinalIgnoreCase)
                && (protocol == ProviderProtocol.Anthropic || protocol == ProviderProtocol.Responses))
            {
                if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out var hours))
                {
                    throw new InvalidOperationException($"Provider '{provider}' option 'fileExpiryHours' must be an integer.");
                }

                fileExpiryHours = hours;
                continue;
            }

            if (property.Name.Equals("fileUploadStrategy", StringComparison.OrdinalIgnoreCase))
            {
                if (property.Value.ValueKind != JsonValueKind.String ||
                    property.Value.GetString() is not ("auto" or "always" or "largeOnly"))
                {
                    throw new InvalidOperationException($"Provider '{provider}' fileUploadStrategy must be auto, always or largeOnly.");
                }

                strategy = property.Value.GetString()!;
                continue;
            }

            if (property.Name.Equals("fileUploadThreshold", StringComparison.OrdinalIgnoreCase))
            {
                if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out threshold) || threshold <= 0)
                {
                    throw new InvalidOperationException($"Provider '{provider}' fileUploadThreshold must be a positive byte count.");
                }

                continue;
            }

            var isReuse = property.Name.Equals("fileReuse", StringComparison.OrdinalIgnoreCase);
            var isCounting = property.Name.Equals("tokenCounting", StringComparison.OrdinalIgnoreCase);
            if ((isReuse || isCounting || property.Name.Equals("filesApi", StringComparison.OrdinalIgnoreCase))
                && (protocol == ProviderProtocol.Gemini || protocol == ProviderProtocol.Anthropic || protocol == ProviderProtocol.Responses))
            {
                if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw new InvalidOperationException(
                        $"Provider '{provider}' option '{property.Name}' must be a JSON boolean.");
                }

                if (isReuse)
                {
                    fileReuse = property.Value.GetBoolean();
                }
                else if (isCounting)
                {
                    tokenCounting = property.Value.GetBoolean();
                }
                else
                {
                    filesApi = property.Value.GetBoolean();
                }

                continue;
            }

            throw new InvalidOperationException(
                $"Option '{property.Name}' is not valid for protocol '{protocol.Value}' on provider '{provider}'.");
        }

        return (display == ThinkingDisplay.Summarized ? null : display, filesApi, tokenCounting, fileReuse, fileExpiryHours, strategy, threshold);
    }

    public static JsonElement? Write(ProviderDefinition endpoint)
    {
        var options = new Dictionary<string, object>();
        if (endpoint.FilesApi)
        {
            options["filesApi"] = true;
        }

        if (endpoint.FileUploadStrategy != "auto")
        {
            options["fileUploadStrategy"] = endpoint.FileUploadStrategy;
        }

        if (endpoint.FileUploadThreshold != ProviderDefinition.DefaultFileUploadThreshold)
        {
            options["fileUploadThreshold"] = endpoint.FileUploadThreshold;
        }

        if (!endpoint.FileReuse)
        {
            options["fileReuse"] = false;
        }

        if (endpoint.FileExpiryHours is { } hours)
        {
            options["fileExpiryHours"] = hours;
        }

        if (endpoint.TokenCounting)
        {
            options["tokenCounting"] = true;
        }

        if (endpoint.ThinkingDisplay == ThinkingDisplay.Omitted)
        {
            options["thinkingDisplay"] = ThinkingDisplay.Omitted.Value;
        }

        return options.Count == 0 ? null : JsonSerializer.SerializeToElement(options, HomeJson.Options);
    }

    private static ThinkingDisplay ReadThinkingDisplay(string provider, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"Provider '{provider}' option 'thinkingDisplay' must be summarized or omitted.");
        }

        try
        {
            return ThinkingDisplay.Parse(value.GetString() ?? "");
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException(
                $"Provider '{provider}' option 'thinkingDisplay' must be summarized or omitted.",
                exception);
        }
    }

    private static bool IsScalar(JsonValueKind kind) =>
        kind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False;
}
