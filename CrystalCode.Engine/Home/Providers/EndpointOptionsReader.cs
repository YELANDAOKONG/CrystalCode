using System.Text.Json;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Home.Providers;

/// <summary>
/// Reads and writes the endpoint <c>options</c> object. The document shape is
/// an open object of JSON scalars. Recognized names are interpreted per protocol.
/// </summary>
internal static class EndpointOptionsReader
{
    public static (ThinkingDisplay? ThinkingDisplay, bool FilesApi) Read(
        string provider,
        ProviderProtocol protocol,
        JsonElement? options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(protocol);
        if (options is null
            || options.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return default;
        }

        if (options.Value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                $"Provider '{provider}' options must be an object.");
        }

        ThinkingDisplay? display = null;
        var filesApi = false;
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

            if (property.Name.Equals("filesApi", StringComparison.OrdinalIgnoreCase)
                && (protocol == ProviderProtocol.Gemini || protocol == ProviderProtocol.Anthropic || protocol == ProviderProtocol.Responses))
            {
                if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw new InvalidOperationException(
                        $"Provider '{provider}' option 'filesApi' must be a JSON boolean.");
                }

                filesApi = property.Value.GetBoolean();
                continue;
            }

            throw new InvalidOperationException(
                $"Option '{property.Name}' is not valid for protocol '{protocol.Value}' on provider '{provider}'.");
        }

        return (display == ThinkingDisplay.Summarized ? null : display, filesApi);
    }

    public static JsonElement? Write(ProviderDefinition endpoint)
    {
        if (endpoint.FilesApi)
        {
            return endpoint.ThinkingDisplay == ThinkingDisplay.Omitted
                ? JsonSerializer.SerializeToElement(new { filesApi = true, thinkingDisplay = ThinkingDisplay.Omitted.Value }, HomeJson.Options)
                : JsonSerializer.SerializeToElement(new { filesApi = true }, HomeJson.Options);
        }

        return endpoint.ThinkingDisplay == ThinkingDisplay.Omitted
            ? JsonSerializer.SerializeToElement(new { thinkingDisplay = ThinkingDisplay.Omitted.Value }, HomeJson.Options)
            : null;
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
