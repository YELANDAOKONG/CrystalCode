using System.Text.Json;
using System.Text.Json.Nodes;

using Crystal;
using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Reasoning;
using Crystal.Tools;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Compatible;
using CrystalCode.Providers.Protocol;
using CrystalCode.Providers.Protocol.Interfaces;

namespace CrystalCode.Providers.Anthropic;

internal sealed class AnthropicMultimodalCodec : IMultimodalProtocolCodec
{
    private readonly AnthropicCodec _textCodec;
    private readonly string _vendorName;
    private readonly bool _officialEndpoint;

    public ProviderRequestUsage? ReadRequestUsage(JsonElement root, ProviderRequestUsage previous) =>
        AnthropicCodec.ReadRequestUsage(root, previous);

    public AnthropicMultimodalCodec(string vendorName, bool summarizeThinking = true, bool officialEndpoint = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vendorName);
        _vendorName = vendorName;
        _officialEndpoint = officialEndpoint;
        _textCodec = new AnthropicCodec(vendorName, summarizeThinking);
    }

    public string Path => _textCodec.Path;

    public MultimodalChatCapabilities Capabilities { get; } = new(
        [
            new MultimodalContentCapability(ContentModality.Text),
            new MultimodalContentCapability(
                ContentModality.Image,
                [MediaSourceKind.Inline, MediaSourceKind.Uri]),
            new MultimodalContentCapability(
                ContentModality.File,
                [MediaSourceKind.Inline, MediaSourceKind.Uri])
        ],
        [new MultimodalContentCapability(ContentModality.Text)],
        supportsTools: true,
        supportsReasoningOptions: true);

    public byte[] WriteRequest(
        ProtocolOptions options,
        MultimodalChatRequest request,
        bool stream)
    {
        ArgumentNullException.ThrowIfNull(request);
        JsonOutputGuard.Reject(request.JsonOutput, _vendorName);
        var media = new Dictionary<string, MultimodalContent>(StringComparer.Ordinal);
        var items = request.Items.Select(item => ConvertItem(item, media)).ToArray();
        var bytes = _textCodec.WriteRequest(
            options,
            new ChatRequest(items, request.Tools, request.Reasoning),
            stream);
        if (media.Count == 0)
        {
            return bytes;
        }

        var root = JsonNode.Parse(bytes)?.AsObject()
            ?? throw new JsonException("Anthropic request body was not a JSON object.");
        var messages = root["messages"]?.AsArray()
            ?? throw new JsonException("Anthropic request body was missing messages.");
        foreach (var messageNode in messages)
        {
            var blocks = messageNode?["content"]?.AsArray();
            if (blocks is null)
            {
                continue;
            }

            ExpandBlocks(blocks, media);
        }

        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    public IReadOnlyList<string> ReservedHeaders => _textCodec.ReservedHeaders;

    public void AddHeaders(HttpRequestMessage request, string apiKey) =>
        _textCodec.AddHeaders(request, apiKey);

    public MultimodalChatResponse ReadResponse(JsonElement root) =>
        CompatibleMultimodalOutput.Convert(_textCodec.ReadResponse(root));

    public IMultimodalProtocolStreamParser CreateStreamParser() =>
        new StreamParser(_textCodec.CreateStreamParser());

    public Exception CreateException(
        string message,
        int? statusCode = null,
        Exception? innerException = null,
        string? errorCode = null,
        TimeSpan? retryAfter = null,
        string? providerMessage = null) =>
        _textCodec.CreateException(message, statusCode, innerException, errorCode, retryAfter, providerMessage);

    private static ChatItem ConvertItem(
        MultimodalChatItem item,
        IDictionary<string, MultimodalContent> media) => item switch
    {
        MultimodalMessage message => new ChatMessage(
            new ChatRole(message.Role.Value),
            FlattenContents(message.Role, message.Contents, media)),
        MultimodalReasoningItem reasoning => new ChatReasoningItem(
            new ReasoningContent(
                reasoning.Content.Parts.Select(ConvertReasoningPart),
                reasoning.Content.State)),
        MultimodalToolCall call when call.Contents.Count == 0 =>
            new ToolCall(
                call.CallId,
                call.Name,
                call.Arguments,
                call.InputKind),
        MultimodalToolCall => throw new NotSupportedException(
            "Anthropic does not support multimodal tool-call content."),
        MultimodalToolResult result => new ToolResult(
            result.CallId,
            FlattenContents(null, result.Contents, media),
            result.Status == MultimodalToolResultStatus.Success
                ? ToolResultStatus.Success
                : ToolResultStatus.Failure),
        _ => throw new NotSupportedException(
            $"Anthropic does not support {item.GetType().Name}.")
    };

    private static ReasoningText ConvertReasoningPart(MultimodalReasoningPart part)
    {
        if (part.Content is not TextContent text)
        {
            throw new NotSupportedException(
                $"Anthropic does not support {part.Content.Modality.Value} reasoning output replay.");
        }

        return new ReasoningText(
            text.Text,
            part.Kind == MultimodalReasoningKind.Trace
                ? ReasoningTextKind.Trace
                : ReasoningTextKind.Summary);
    }

    private static string FlattenContents(
        MultimodalChatRole? role,
        IReadOnlyList<MultimodalContent> contents,
        IDictionary<string, MultimodalContent> media)
    {
        var text = new System.Text.StringBuilder();
        foreach (var content in contents)
        {
            switch (content)
            {
                case TextContent value:
                    text.Append(value.Text);
                    break;
                case ImageContent or FileContent when role is null || role == MultimodalChatRole.User:
                    var token = $"\u001fcrystal-media-{Guid.NewGuid():N}\u001f";
                    media.Add(token, content);
                    text.Append(token);
                    break;
                case ImageContent or FileContent:
                    throw new NotSupportedException(
                        $"Anthropic accepts {content.Modality.Value} input only in user and tool messages.");
                default:
                    throw new NotSupportedException(
                        $"Anthropic does not support {content.Modality.Value} input.");
            }
        }

        return text.ToString();
    }

    private void ExpandBlocks(
        JsonArray blocks,
        IReadOnlyDictionary<string, MultimodalContent> media)
    {
        for (var index = blocks.Count - 1; index >= 0; index--)
        {
            var block = blocks[index]?.AsObject();
            var type = block?["type"]?.GetValue<string>();
            if (type == "text" && block?["text"] is JsonValue textValue
                && textValue.TryGetValue<string>(out var text))
            {
                ReplaceBlock(blocks, index, Expand(text, media));
            }
            else if (type == "tool_result" && block?["content"] is JsonValue contentValue
                && contentValue.TryGetValue<string>(out var content))
            {
                var expanded = Expand(content, media);
                if (expanded.Count > 0)
                {
                    block["content"] = expanded;
                }
            }
        }
    }

    private static void ReplaceBlock(JsonArray blocks, int index, JsonArray replacement)
    {
        if (replacement.Count == 0)
        {
            return;
        }

        // Image expansion splits one text block into several; keep a prompt
        // cache breakpoint that sat on the original block on the last part so
        // the conversation prefix stays cacheable.
        var hasCacheControl = blocks[index]?["cache_control"] is not null;
        var count = replacement.Count;
        blocks.RemoveAt(index);
        for (var replacementIndex = replacement.Count - 1; replacementIndex >= 0; replacementIndex--)
        {
            var node = replacement[replacementIndex];
            replacement.RemoveAt(replacementIndex);
            blocks.Insert(index, node);
        }

        if (hasCacheControl && blocks[index + count - 1] is JsonObject last)
        {
            last["cache_control"] = CacheControl();
        }
    }

    private static JsonObject CacheControl() => new()
    {
        ["type"] = "ephemeral"
    };

    private JsonArray Expand(
        string text,
        IReadOnlyDictionary<string, MultimodalContent> media)
    {
        var matches = media
            .Where(pair => text.Contains(pair.Key, StringComparison.Ordinal))
            .OrderBy(pair => text.IndexOf(pair.Key, StringComparison.Ordinal))
            .ToArray();
        var blocks = new JsonArray();
        if (matches.Length == 0)
        {
            return blocks;
        }

        var cursor = 0;
        foreach (var (token, item) in matches)
        {
            var index = text.IndexOf(token, cursor, StringComparison.Ordinal);
            if (index > cursor)
            {
                blocks.Add(TextBlock(text[cursor..index]));
            }

            blocks.Add(item switch
            {
                ImageContent image => ImageBlock(image.Image),
                FileContent file => DocumentBlock(file.File),
                _ => throw new NotSupportedException(
                    $"Anthropic does not support {item.Modality.Value} input.")
            });
            cursor = index + token.Length;
        }

        if (cursor < text.Length)
        {
            blocks.Add(TextBlock(text[cursor..]));
        }

        return blocks;
    }

    private static JsonObject TextBlock(string text) => new()
    {
        ["type"] = "text",
        ["text"] = text
    };

    private JsonObject ImageBlock(ImageMedia image)
    {
        var type = MediaTypes.RequireOnOfficialEndpoint(
            _officialEndpoint, _vendorName, "image", image.MimeType.Value, MediaTypes.AnthropicImages);
        return image.Source switch
        {
            var source when ProviderFileSource.TryGetId(source, out var id) => new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "file", ["file_id"] = id }
            },
            InlineMediaSource inline => new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject
                {
                    ["type"] = "base64",
                    ["media_type"] = type,
                    ["data"] = Convert.ToBase64String(inline.Data.Span)
                }
            },
            UriMediaSource uri when uri.Uri.Scheme is "http" or "https" => new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject
                {
                    ["type"] = "url",
                    ["url"] = uri.Uri.AbsoluteUri
                }
            },
            UriMediaSource => throw new NotSupportedException(
                "Anthropic image URIs must be HTTP(S)."),
            _ => throw new NotSupportedException(
                $"Anthropic does not support image source {image.Source.Kind.Value}.")

        };
    }

    // Documents are PDF, sent as base64 or by URL, or plain text, sent as text.
    private static string DecodeText(ReadOnlySpan<byte> data)
    {
        try
        {
            return new System.Text.UTF8Encoding(false, true).GetString(data);
        }
        catch (System.Text.DecoderFallbackException)
        {
            throw new NotSupportedException("Anthropic text documents must be valid UTF-8.");
        }
    }

    private JsonObject DocumentBlock(FileMedia file)
    {
        var type = MediaTypes.RequireOnOfficialEndpoint(
            _officialEndpoint, _vendorName, "document", file.MimeType.Value, MediaTypes.AnthropicDocuments);
        JsonObject source = (file.Source, type) switch
        {
            (var media, _) when ProviderFileSource.TryGetId(media, out var id) => new JsonObject
            {
                ["type"] = "file",
                ["file_id"] = id
            },
            (InlineMediaSource inline, "application/pdf") => new JsonObject
            {
                ["type"] = "base64",
                ["media_type"] = type,
                ["data"] = Convert.ToBase64String(inline.Data.Span)
            },
            (InlineMediaSource inline, _) => new JsonObject
            {
                ["type"] = "text",
                ["media_type"] = type,
                ["data"] = DecodeText(inline.Data.Span)
            },
            (UriMediaSource uri, "application/pdf") when uri.Uri.Scheme is "http" or "https" => new JsonObject
            {
                ["type"] = "url",
                ["url"] = uri.Uri.AbsoluteUri
            },
            (UriMediaSource, _) => throw new NotSupportedException(
                "Anthropic document URIs must be HTTP(S) and point to a PDF."),
            _ => throw new NotSupportedException(
                $"Anthropic does not support document source {file.Source.Kind.Value}.")
        };
        var block = new JsonObject { ["type"] = "document", ["source"] = source };
        if (file.FileName is { } name)
        {
            block["title"] = name;
        }

        return block;
    }

    private sealed class StreamParser : IMultimodalProtocolStreamParser
    {
        private readonly IProtocolStreamParser _parser;
        private readonly CompatibleMultimodalOutput _output = new();

        public StreamParser(IProtocolStreamParser parser)
        {
            _parser = parser;
        }

        public bool IsComplete => _parser.IsComplete;

        public IReadOnlyList<MultimodalChatStreamEvent> Parse(JsonElement root)
        {
            var result = new List<MultimodalChatStreamEvent>();
            foreach (var streamEvent in _parser.Parse(root))
            {
                result.AddRange(_output.Convert(streamEvent));
            }

            return result;
        }
    }
}
