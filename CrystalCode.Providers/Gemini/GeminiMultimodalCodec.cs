using System.Text.Json;
using System.Text.Json.Nodes;

using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Compatible;
using CrystalCode.Providers.Protocol;
using CrystalCode.Providers.Protocol.Interfaces;

namespace CrystalCode.Providers.Gemini;

internal sealed class GeminiMultimodalCodec : IMultimodalProtocolCodec
{
    private static readonly Dictionary<string, string[]> SupportedTypes = new(StringComparer.Ordinal)
    {
        ["image"] = ["image/png", "image/jpeg", "image/webp", "image/heic", "image/heif"],
        ["audio"] =
        [
            "audio/wav", "audio/mp3", "audio/aiff", "audio/aac", "audio/ogg", "audio/flac",
            "audio/mpeg", "audio/m4a", "audio/l16", "audio/opus", "audio/alaw", "audio/mulaw",
            "audio/webm"
        ],
        ["video"] =
        [
            "video/mp4", "video/mpeg", "video/mov", "video/quicktime", "video/avi", "video/x-flv", "video/mpg",
            "video/webm", "video/wmv", "video/3gpp"
        ]
    };

    private static readonly MediaSourceKind[] MediaKinds = [MediaSourceKind.Inline, MediaSourceKind.Uri];

    private readonly GeminiCodec _text;
    private readonly bool _legacyFunctionResponses;

    public Func<JsonElement, ProviderRequestUsage, ProviderRequestUsage?> CreateRequestUsageReader() =>
        _text.CreateRequestUsageReader();

    public GeminiMultimodalCodec(string model)
    {
        _text = new GeminiCodec(model);
        _legacyFunctionResponses = model.StartsWith("gemini-1.", StringComparison.Ordinal)
            || model.StartsWith("gemini-2.", StringComparison.Ordinal);
    }

    public string Path => _text.Path;

    public string GetPath(bool stream) => _text.GetPath(stream);

    public MultimodalChatCapabilities Capabilities { get; } = new(
        [
            new MultimodalContentCapability(ContentModality.Text),
            new MultimodalContentCapability(ContentModality.Image, MediaKinds),
            new MultimodalContentCapability(ContentModality.Audio, MediaKinds),
            new MultimodalContentCapability(ContentModality.Video, MediaKinds),
            new MultimodalContentCapability(ContentModality.File, MediaKinds)
        ],
        [new MultimodalContentCapability(ContentModality.Text)],
        supportsTools: true,
        supportsReasoningOptions: true);

    public IReadOnlyList<string> ReservedHeaders => _text.ReservedHeaders;

    public void AddHeaders(HttpRequestMessage request, string apiKey) =>
        _text.AddHeaders(request, apiKey);

    public byte[] WriteRequest(
        ProtocolOptions options,
        MultimodalChatRequest request,
        bool stream)
    {
        JsonOutputGuard.Reject(request.JsonOutput, "Gemini");
        var bridge = new NativeMultimodalRequest(
            ContentModality.Audio, ContentModality.Video, ContentModality.File);
        var body = _text.WriteRequest(options, bridge.Convert(request), stream);
        if (bridge.Media.Count == 0)
        {
            return body;
        }

        var root = JsonNode.Parse(body)?.AsObject()
            ?? throw new JsonException("Gemini request body was invalid.");
        foreach (var contentNode in root["contents"]!.AsArray())
        {
            var content = contentNode!.AsObject();
            var parts = content["parts"]!.AsArray();
            List<JsonObject>? legacyMedia = _legacyFunctionResponses ? [] : null;
            for (var index = parts.Count - 1; index >= 0; index--)
            {
                var part = parts[index]!.AsObject();
                if (part["functionResponse"] is JsonObject functionResponse)
                {
                    AttachFunctionMedia(functionResponse, bridge.Media, legacyMedia);
                    continue;
                }

                if (part["text"] is not JsonValue textValue
                    || !textValue.TryGetValue<string>(out var text))
                {
                    continue;
                }

                var expanded = Expand(text, bridge.Media);
                if (expanded.Count == 0)
                {
                    continue;
                }

                parts.RemoveAt(index);
                for (var itemIndex = expanded.Count - 1; itemIndex >= 0; itemIndex--)
                {
                    var replacement = expanded[itemIndex];
                    expanded.RemoveAt(itemIndex);
                    parts.Insert(index, replacement);
                }
            }

            if (legacyMedia is not null)
            {
                foreach (var part in legacyMedia)
                {
                    parts.Add(part);
                }
            }
        }

        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    public MultimodalChatResponse ReadResponse(JsonElement root) =>
        CompatibleMultimodalOutput.Convert(_text.ReadResponse(root));

    public IMultimodalProtocolStreamParser CreateStreamParser() =>
        new NativeMultimodalStreamParser(_text.CreateStreamParser());

    public Exception CreateException(
        string message,
        int? statusCode = null,
        Exception? innerException = null,
        string? errorCode = null,
        TimeSpan? retryAfter = null,
        string? providerMessage = null) =>
        _text.CreateException(message, statusCode, innerException, errorCode, retryAfter, providerMessage);

    private static void AttachFunctionMedia(
        JsonObject functionResponse,
        IReadOnlyDictionary<string, MultimodalContent> media,
        List<JsonObject>? legacyMedia)
    {
        if (functionResponse["response"] is not JsonObject response)
        {
            return;
        }

        var key = ResponseTextKey(response);
        if (key is null
            || response[key] is not JsonValue value
            || !value.TryGetValue<string>(out var text))
        {
            return;
        }

        var taken = TakeMedia(text, media);
        if (taken.Media.Count == 0)
        {
            return;
        }

        response[key] = taken.Text;
        var parts = new JsonArray();
        var adjacent = new List<JsonObject>();
        foreach (var item in taken.Media)
        {
            var part = MediaPart(item);
            if (legacyMedia is not null && item is AudioContent or VideoContent or FileContent)
            {
                adjacent.Add(part);
            }
            else
            {
                parts.Add(part);
            }
        }

        // Older Gemini models accept the resource in the user turn after the function responses.
        legacyMedia?.InsertRange(0, adjacent);
        if (parts.Count > 0)
        {
            functionResponse["parts"] = parts;
        }
    }

    private static string? ResponseTextKey(JsonObject response)
    {
        if (response["result"] is JsonValue)
        {
            return "result";
        }

        if (response["error"] is JsonValue)
        {
            return "error";
        }

        return null;
    }

    private readonly record struct TakenMedia(string Text, IReadOnlyList<MultimodalContent> Media);

    private static TakenMedia TakeMedia(
        string text,
        IReadOnlyDictionary<string, MultimodalContent> media)
    {
        var matches = media
            .Where(pair => text.Contains(pair.Key, StringComparison.Ordinal))
            .OrderBy(pair => text.IndexOf(pair.Key, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length == 0)
        {
            return new TakenMedia(text, []);
        }

        var kept = text;
        var found = new List<MultimodalContent>(matches.Length);
        foreach (var (token, item) in matches)
        {
            found.Add(item);
            kept = kept.Replace(token, string.Empty, StringComparison.Ordinal);
        }

        return new TakenMedia(kept, found);
    }

    private static JsonObject MediaPart(MultimodalContent content)
    {
        var (source, mimeType) = content switch
        {
            ImageContent image => (image.Image.Source, image.Image.MimeType.Value),
            AudioContent audio => (audio.Audio.Source, audio.Audio.MimeType.Value),
            VideoContent video => (video.Video.Source, video.Video.MimeType.Value),
            FileContent file => (file.File.Source, file.File.MimeType.Value),
            _ => throw new NotSupportedException(
                $"Gemini does not accept {content.Modality.Value} input.")
        };

        var modality = content.Modality.Value;
        if (SupportedTypes.TryGetValue(modality, out var supported))
        {
            MediaTypes.Require("Gemini", modality, mimeType, supported);
        }

        return source switch
        {
            InlineMediaSource inline => new JsonObject
            {
                ["inlineData"] = new JsonObject
                {
                    ["mimeType"] = mimeType,
                    ["data"] = Convert.ToBase64String(inline.Data.Span)
                }
            },
            UriMediaSource uri when uri.Uri.Scheme is "http" or "https" or "gs" => new JsonObject
            {
                ["fileData"] = new JsonObject
                {
                    ["mimeType"] = mimeType,
                    ["fileUri"] = uri.Uri.AbsoluteUri
                }
            },
            UriMediaSource => throw new NotSupportedException(
                "Gemini file URIs must use HTTP, HTTPS, or gs://."),
            _ => throw new NotSupportedException(
                $"Gemini {modality} input must use inline bytes or a URI.")
        };
    }

    private static JsonArray Expand(
        string text,
        IReadOnlyDictionary<string, MultimodalContent> media)
    {
        var matches = media
            .Where(pair => text.Contains(pair.Key, StringComparison.Ordinal))
            .OrderBy(pair => text.IndexOf(pair.Key, StringComparison.Ordinal))
            .ToArray();
        var parts = new JsonArray();
        var cursor = 0;
        foreach (var (token, item) in matches)
        {
            var index = text.IndexOf(token, cursor, StringComparison.Ordinal);
            if (index > cursor)
            {
                parts.Add(new JsonObject { ["text"] = text[cursor..index] });
            }

            parts.Add(MediaPart(item));
            cursor = index + token.Length;
        }

        if (cursor < text.Length && matches.Length > 0)
        {
            parts.Add(new JsonObject { ["text"] = text[cursor..] });
        }

        return parts;
    }
}
