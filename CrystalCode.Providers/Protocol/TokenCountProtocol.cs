using System.Text.Json;

namespace CrystalCode.Providers.Protocol;

/// <summary>Projects the effective generation payload onto the count API's input schema.</summary>
internal sealed class TokenCountProtocol
{
    public static TokenCountProtocol Anthropic { get; } = new("messages/count_tokens", "input_tokens",
        ["model", "messages", "cache_control", "output_config", "system", "thinking", "tool_choice", "tools"]);

    public static TokenCountProtocol Responses { get; } = new("responses/input_tokens", "input_tokens",
        ["conversation", "input", "instructions", "model", "parallel_tool_calls", "personality",
            "previous_response_id", "reasoning", "text", "tool_choice", "tools", "truncation"]);

    public static TokenCountProtocol Gemini { get; } = new("countTokens", "totalTokens", []);

    private readonly string _path;
    private readonly HashSet<string> _fields;

    private TokenCountProtocol(string path, string countField, HashSet<string> fields)
    {
        _path = path;
        CountField = countField;
        _fields = fields;
    }

    public string CountField { get; }

    public string Path(string model) =>
        this == Gemini ? $"models/{Uri.EscapeDataString(model)}:{_path}" : _path;

    public byte[] WriteBody(byte[] body, string model)
    {
        using var document = JsonDocument.Parse(body);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (this == Gemini)
            {
                writer.WriteStartObject("generateContentRequest");
                writer.WriteString("model", $"models/{model}");
            }

            foreach (var field in document.RootElement.EnumerateObject())
            {
                if (this == Gemini ? field.Name != "model" : _fields.Contains(field.Name))
                {
                    field.WriteTo(writer);
                }
            }

            if (this == Gemini)
            {
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }
}
