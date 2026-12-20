using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Reasoning;
using Crystal.Tools;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Protocol;
using CrystalCode.Providers.Protocol.Interfaces;

namespace CrystalCode.Providers.Responses;

internal sealed class ResponsesMultimodalCodec : IMultimodalProtocolCodec
{
    private readonly ResponsesCodec _textCodec;
    private readonly string _vendorName;

    private readonly IReadOnlyList<TextToolBinding> _textTools;
    private readonly ResponsesRequestShape _shape;
    private readonly bool _officialEndpoint;

    public ResponsesMultimodalCodec(
        string vendorName,
        IReadOnlyList<TextToolBinding>? textTools = null,
        ResponsesRequestShape? shape = null,
        bool officialEndpoint = false)
    {
        _vendorName = vendorName;
        _officialEndpoint = officialEndpoint;
        _textTools = textTools ?? [];
        _shape = shape ?? new ResponsesRequestShape();
        var inputs = Capabilities.Inputs.ToList();
        if (_shape.AudioInput)
        {
            inputs.Add(new MultimodalContentCapability(ContentModality.Audio, [MediaSourceKind.Inline]));
        }

        if (_shape.HostedVideoInput)
        {
            inputs.Add(new MultimodalContentCapability(ContentModality.Video, [MediaSourceKind.Uri]));
        }

        Capabilities = new MultimodalChatCapabilities(inputs, Capabilities.Outputs, supportsTools: true, supportsReasoningOptions: true);
        _textCodec = new ResponsesCodec(vendorName, _textTools, _shape);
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

    public void AddHeaders(HttpRequestMessage request, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
    }

    public void AddRequestHeaders(HttpRequestMessage request, ProtocolOptions options) =>
        _textCodec.AddRequestHeaders(request, options);

    public ProviderRequestUsage? ReadRequestUsage(JsonElement root, ProviderRequestUsage previous) =>
        _textCodec.ReadRequestUsage(root, previous);

    public byte[] WriteRequest(
        ProtocolOptions options,
        MultimodalChatRequest request,
        bool stream)
    {
        JsonOutputGuard.Reject(request.JsonOutput, _vendorName);
        if (request.Items.Count == 0)
        {
            throw new ArgumentException(
                $"{_vendorName} requires at least one transcript item.",
                nameof(request));
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("model", options.Model);
            ResponsesRequestRouting.WriteCacheKey(writer, _shape, options.ActiveRequest);
            if (_shape.UseTopLevelInstructions)
            {
                var instructions = string.Join(
                    "\n\n",
                    request.Items.OfType<MultimodalMessage>()
                        .Where(static message => message.Role == MultimodalChatRole.System)
                        .SelectMany(static message => message.Contents.OfType<TextContent>())
                        .Select(static text => text.Text));
                if (instructions.Length > 0)
                {
                    writer.WriteString("instructions", instructions);
                }
            }

            writer.WritePropertyName("input");
            writer.WriteStartArray();
            var folded = _textCodec.FoldedCalls(
                request.Items.OfType<MultimodalToolCall>().Select(static call =>
                    (call.CallId, call.Name, call.Arguments, call.InputKind)),
                request.Tools);
            for (var index = 0; index < request.Items.Count; index++)
            {
                var item = request.Items[index];
                if (_shape.UseTopLevelInstructions
                    && item is MultimodalMessage { Role: var role }
                    && role == MultimodalChatRole.System)
                {
                    continue;
                }

                var phase = item is MultimodalMessage { Role.Value: "assistant" }
                    && index + 1 < request.Items.Count
                    && request.Items[index + 1] is MultimodalReasoningItem metadata
                    ? ResponsesMessagePhase.Get(metadata.Content.State)
                    : null;
                WriteItem(writer, item, folded, phase);
            }

            writer.WriteEndArray();
            WriteTools(writer, request.Tools);
            WriteReasoning(writer, request.Reasoning);
            if (!_shape.OmitMaxOutputTokens && options.MaxTokens is { } maxTokens)
            {
                writer.WriteNumber("max_output_tokens", maxTokens);
            }

            ProcessingSlots.WriteShared(writer, options.ServiceTier, options.Speed, options.VendorName);

            writer.WriteBoolean("store", false);
            if (_shape.IncludeEncryptedReasoning)
            {
                writer.WritePropertyName("include");
                writer.WriteStartArray();
                writer.WriteStringValue("reasoning.encrypted_content");
                writer.WriteEndArray();
            }

            writer.WriteBoolean("stream", stream);
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    public MultimodalChatResponse ReadResponse(JsonElement root) =>
        Convert(_textCodec.ReadResponse(root));

    public Func<JsonElement, MultimodalChatResponse?>? StreamCompletionReader =>
        _shape.CompleteOverStream ? ReadCompletionEvent : null;

    private MultimodalChatResponse? ReadCompletionEvent(JsonElement root) =>
        _textCodec.ReadCompletionEvent(root) is { } response ? Convert(response) : null;

    public IMultimodalProtocolStreamParser CreateStreamParser() =>
        new StreamParser(_textCodec.CreateStreamParser());

    public Exception CreateException(
        string message,
        int? statusCode = null,
        Exception? innerException = null,
        string? errorCode = null,
        TimeSpan? retryAfter = null,
        string? providerMessage = null) =>
        _textCodec.CreateException(
            message,
            statusCode,
            innerException,
            errorCode,
            retryAfter,
            providerMessage);

    private void WriteItem(Utf8JsonWriter writer, MultimodalChatItem item, IReadOnlySet<string> folded, string? phase)
    {
        switch (item)
        {
            case MultimodalMessage message:
                WriteMessage(writer, message, phase);
                break;
            case MultimodalReasoningItem reasoning:
                WriteReasoningItem(writer, reasoning.Content);
                break;
            case MultimodalToolCall toolCall when folded.Contains(toolCall.CallId) && toolCall.Contents.Count == 0:
                ResponsesCodec.WriteCustomCall(
                    writer,
                    toolCall.CallId,
                    toolCall.Name,
                    _textCodec.UnwrapText(toolCall.Name, toolCall.Arguments));
                break;
            case MultimodalToolCall toolCall:
                WriteToolCall(writer, toolCall);
                break;
            case MultimodalToolResult toolResult when folded.Contains(toolResult.CallId):
                WriteCustomResult(writer, toolResult);
                break;
            case MultimodalToolResult toolResult:
                WriteToolResult(writer, toolResult);
                break;
            default:
                throw new NotSupportedException(
                    $"Responses does not support multimodal item type {item.GetType().Name}.");
        }
    }

    private void WriteMessage(Utf8JsonWriter writer, MultimodalMessage message, string? phase)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "message");
        writer.WriteString("role", _shape.MessageRole(message.Role.Value));
        writer.WritePropertyName("content");
        writer.WriteStartArray();
        foreach (var content in message.Contents)
        {
            WriteMessageContent(writer, message.Role, content);
        }

        writer.WriteEndArray();
        if (phase is not null)
        {
            writer.WriteString("phase", phase);
        }
        writer.WriteEndObject();
    }

    private void WriteMessageContent(
        Utf8JsonWriter writer,
        MultimodalChatRole role,
        MultimodalContent content)
    {
        writer.WriteStartObject();
        switch (content)
        {
            case TextContent text:
                writer.WriteString(
                    "type",
                    role == MultimodalChatRole.Assistant ? "output_text" : "input_text");
                writer.WriteString("text", text.Text);
                break;
            case ImageContent image when role != MultimodalChatRole.Assistant:
                WriteInputImage(writer, image.Image);
                break;
            case AudioContent audio when role == MultimodalChatRole.User && _shape.AudioInput:
                WriteInputAudio(writer, audio.Audio);
                break;
            case VideoContent video when role == MultimodalChatRole.User && _shape.HostedVideoInput
                && ProviderFileSource.TryGetId(video.Video.Source, out var videoId):
                writer.WriteString("type", "input_video_reference");
                writer.WriteString("execution", "server");
                writer.WriteString("file_id", videoId);
                break;
            case ImageContent:
                throw new NotSupportedException(
                    "Responses image output replay is not supported.");
            case FileContent file when role != MultimodalChatRole.Assistant:
                WriteInputFile(writer, file.File);
                break;
            case FileContent:
                throw new NotSupportedException(
                    "Responses file output replay is not supported.");
            default:
                throw new NotSupportedException(
                    $"Responses does not support {content.Modality.Value} message input.");
        }

        writer.WriteEndObject();
    }

    private static void WriteReasoningItem(
        Utf8JsonWriter writer,
        MultimodalReasoningContent content)
    {
        if (!ReasoningReplay.IsReplayable(content, ResponsesCodec.ReasoningStateFormat))
        {
            var text = ReasoningReplay.ReadableText(content);
            if (text.Length == 0)
            {
                return;
            }

            ResponsesCodec.WriteReadableReasoningMessage(writer, text);
            return;
        }

        using var document = JsonDocument.Parse(content.State!.Data);
        document.RootElement.WriteTo(writer);
    }

    private void WriteToolCall(Utf8JsonWriter writer, MultimodalToolCall call)
    {
        ToolInputJson.RequireJsonCall(call.InputKind, _vendorName);
        if (call.Contents.Count != 0)
        {
            throw new NotSupportedException(
                "Responses multimodal tool-call content is not supported.");
        }

        writer.WriteStartObject();
        writer.WriteString("type", "function_call");
        writer.WriteString("call_id", call.CallId);
        writer.WriteString("name", call.Name);
        writer.WriteString("arguments", call.Arguments);
        writer.WriteEndObject();
    }

    // A custom tool's output is plain text, so only text contents are written.
    // An image from a tool whose call went out as a custom call cannot be
    // carried, which is why the host never folds a tool that can return one.
    private static void WriteCustomResult(Utf8JsonWriter writer, MultimodalToolResult result)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "custom_tool_call_output");
        writer.WriteString("call_id", result.CallId);
        writer.WriteString(
            "output",
            string.Concat(result.Contents.OfType<TextContent>().Select(static text => text.Text)));
        writer.WriteEndObject();
    }

    private void WriteToolResult(
        Utf8JsonWriter writer,
        MultimodalToolResult result)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "function_call_output");
        writer.WriteString("call_id", result.CallId);
        writer.WritePropertyName("output");
        writer.WriteStartArray();
        foreach (var content in result.Contents)
        {
            writer.WriteStartObject();
            switch (content)
            {
                case TextContent text:
                    writer.WriteString("type", "input_text");
                    writer.WriteString("text", text.Text);
                    break;
                case ImageContent image:
                    WriteInputImage(writer, image.Image);
                    break;
                case AudioContent audio when _shape.AudioInput:
                    WriteInputAudio(writer, audio.Audio);
                    break;
                case FileContent file:
                    WriteInputFile(writer, file.File);
                    break;
                default:
                    throw new NotSupportedException(
                        $"Responses does not support {content.Modality.Value} tool output.");
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    // The caller has already opened the content object.
    private static void WriteInputFile(Utf8JsonWriter writer, FileMedia file)
    {
        writer.WriteString("type", "input_file");
        switch (file.Source)
        {
            case var source when ProviderFileSource.TryGetId(source, out var id):
                writer.WriteString("file_id", id);
                break;
            case InlineMediaSource inline:
                // OpenAI's own examples always send a filename with file_data, and
                // it uses the extension to pick a parser, so give an unnamed file one.
                writer.WriteString("filename", file.FileName ?? DefaultFileName(file.MimeType.Value));

                writer.WriteString(
                    "file_data",
                    $"data:{file.MimeType.Value};base64,{System.Convert.ToBase64String(inline.Data.Span)}");
                break;
            case UriMediaSource uri when uri.Uri.Scheme is "http" or "https":
                writer.WriteString("file_url", uri.Uri.AbsoluteUri);
                break;
            case UriMediaSource:
                throw new NotSupportedException("Responses file URIs must use HTTP or HTTPS.");
            default:
                throw new NotSupportedException(
                    $"Responses does not support file source {file.Source.Kind.Value}.");
        }
    }

    private static string DefaultFileName(string mimeType) =>
        mimeType.Split(';')[0].Trim().ToLowerInvariant() switch
        {
            "application/pdf" => "document.pdf",
            "text/plain" => "document.txt",
            "text/markdown" => "document.md",
            "text/csv" => "document.csv",
            "application/json" => "document.json",
            _ => "document"
        };

    private static void WriteInputAudio(Utf8JsonWriter writer, AudioMedia audio)
    {
        writer.WriteString("type", "input_audio");
        var mime = AudioType(audio.MimeType.Value);
        if (ProviderFileSource.TryGetId(audio.Source, out var id))
        {
            writer.WriteString("file_id", id);
        }
        else if (audio.Source is InlineMediaSource inline)
        {
            writer.WriteString("audio_url", $"data:{mime};base64,{System.Convert.ToBase64String(inline.Data.Span)}");
        }
        else
        {
            throw new NotSupportedException("Responses audio requires inline data or an uploaded file.");
        }
    }

    internal static string AudioType(string mime) => mime switch
    {
        "audio/mp3" => "audio/mpeg",
        "audio/m4a" => "audio/mp4",
        "audio/wav" or "audio/mpeg" or "audio/mp4" or "audio/webm" or "audio/ogg" => mime,
        _ => throw new NotSupportedException($"Responses does not support audio type '{mime}'.")
    };

    private void WriteInputImage(Utf8JsonWriter writer, ImageMedia image)
    {
        writer.WriteString("type", "input_image");
        var type = MediaTypes.RequireOnOfficialEndpoint(
            _officialEndpoint, _vendorName, "image", image.MimeType.Value, MediaTypes.OpenAIImages);
        if (ProviderFileSource.TryGetId(image.Source, out var id))
        {
            writer.WriteString("file_id", id);
            return;
        }

        writer.WriteString("image_url", image.Source switch
        {
            InlineMediaSource inline =>
                $"data:{type};base64,{System.Convert.ToBase64String(inline.Data.Span)}",
            UriMediaSource uri when uri.Uri.Scheme is "http" or "https" =>
                uri.Uri.AbsoluteUri,
            UriMediaSource => throw new NotSupportedException(
                "Responses image URIs must use HTTP or HTTPS."),
            _ => throw new NotSupportedException(
                $"Responses does not support image source {image.Source.Kind.Value}.")
        });
    }

    private void WriteTools(
        Utf8JsonWriter writer,
        IReadOnlyList<ToolDefinition> tools)
    {
        if (tools.Count == 0)
        {
            return;
        }

        writer.WritePropertyName("tools");
        writer.WriteStartArray();
        foreach (var tool in tools)
        {
            var custom = ResponsesCodec.IsFolded(tool, _textTools);
            writer.WriteStartObject();
            writer.WriteString("type", custom ? "custom" : "function");
            writer.WriteString("name", tool.Name);
            if (tool.Description is not null)
            {
                writer.WriteString("description", tool.Description);
            }

            if (!custom)
            {
                writer.WritePropertyName("parameters");
                ToolInputJson.RequireSchema(tool, _vendorName).WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteReasoning(
        Utf8JsonWriter writer,
        ReasoningOptions? reasoning)
    {
        if (reasoning is null)
        {
            return;
        }

        if (reasoning.TokenBudget is not null)
        {
            throw new NotSupportedException(
                "Responses does not support a reasoning token budget.");
        }

        ValidateReasoning(reasoning);
        var disabled = reasoning.Mode == ReasoningMode.Disabled
            || reasoning.Output == ReasoningOutput.None;
        writer.WritePropertyName("reasoning");
        writer.WriteStartObject();
        if (disabled)
        {
            writer.WriteString("effort", "none");
        }
        else if (reasoning.Effort is { } effort)
        {
            writer.WriteString("effort", effort.Value);
        }

        if (!disabled)
        {
            writer.WriteString("summary", "auto");
        }

        writer.WriteEndObject();
    }

    private static void ValidateReasoning(ReasoningOptions reasoning)
    {
        if (reasoning.Mode is { } mode
            && mode != ReasoningMode.Automatic
            && mode != ReasoningMode.Enabled
            && mode != ReasoningMode.Disabled)
        {
            throw new NotSupportedException(
                $"Responses does not support reasoning mode '{mode.Value}'.");
        }

        if (reasoning.Output is { } output
            && output != ReasoningOutput.None
            && output != ReasoningOutput.Summary)
        {
            throw new NotSupportedException(
                $"Responses does not support reasoning output '{output.Value}'.");
        }

        if (reasoning.Mode == ReasoningMode.Disabled
            && reasoning.Output == ReasoningOutput.Summary)
        {
            throw new NotSupportedException(
                "Responses cannot disable reasoning while requesting a reasoning summary.");
        }

        if (reasoning.Mode == ReasoningMode.Enabled
            && reasoning.Output == ReasoningOutput.None)
        {
            throw new NotSupportedException(
                "Responses cannot enable reasoning while requesting no reasoning output.");
        }

        if ((reasoning.Mode == ReasoningMode.Disabled
                || reasoning.Output == ReasoningOutput.None)
            && reasoning.Effort is not null)
        {
            throw new NotSupportedException(
                "Responses does not apply reasoning effort when reasoning is disabled.");
        }
    }

    private static MultimodalChatResponse Convert(ChatResponse response) =>
        new(
            response.Candidates.Select(static candidate =>
                new MultimodalChatCandidate(
                    candidate.Items.Select(ConvertItem),
                    candidate.FinishReason)),
            response.Usage);

    private static MultimodalChatItem ConvertItem(ChatItem item) => item switch
    {
        ChatMessage message => new MultimodalMessage(
            new MultimodalChatRole(message.Role.Value),
            [new TextContent(message.Text)]),
        ChatReasoningItem reasoning => new MultimodalReasoningItem(
            new MultimodalReasoningContent(
                reasoning.Content.TextSegments.Select(static text =>
                    new MultimodalReasoningPart(
                        new TextContent(text.Text),
                        text.Kind == ReasoningTextKind.Trace
                            ? MultimodalReasoningKind.Trace
                            : MultimodalReasoningKind.Summary)),
                reasoning.Content.State)),
        ToolCall call => new MultimodalToolCall(
            call.CallId,
            call.Name,
            call.Arguments,
            call.InputKind),
        ToolResult result => new MultimodalToolResult(
            result.CallId,
            [new TextContent(result.Text)],
            result.Status == ToolResultStatus.Success
                ? MultimodalToolResultStatus.Success
                : MultimodalToolResultStatus.Failure),
        _ => throw new NotSupportedException(
            $"Responses does not support chat item type {item.GetType().Name}.")
    };

    private sealed class StreamParser : IMultimodalProtocolStreamParser
    {
        private readonly IProtocolStreamParser _inner;
        private readonly HashSet<int> _startedMessages = [];

        public StreamParser(IProtocolStreamParser inner) => _inner = inner;

        public bool IsComplete => _inner.IsComplete;

        public IReadOnlyList<MultimodalChatStreamEvent> Parse(JsonElement root)
        {
            var result = new List<MultimodalChatStreamEvent>();
            foreach (var streamEvent in _inner.Parse(root))
            {
                if (streamEvent is ChatTextDelta text
                    && _startedMessages.Add(text.ItemIndex))
                {
                    result.Add(new MultimodalMessageStarted(
                        text.CandidateIndex,
                        text.ItemIndex,
                        MultimodalChatRole.Assistant));
                }

                result.Add(ConvertEvent(streamEvent));
            }

            return result;
        }

        private static MultimodalChatStreamEvent ConvertEvent(
            ChatStreamEvent streamEvent) => streamEvent switch
        {
            ChatTextDelta text => new MultimodalMessageTextDelta(
                text.CandidateIndex,
                text.ItemIndex,
                0,
                text.Text),
            ChatReasoningTextDelta reasoning => new MultimodalReasoningTextDelta(
                reasoning.CandidateIndex,
                reasoning.ItemIndex,
                reasoning.TextSegmentIndex,
                reasoning.Kind == ReasoningTextKind.Trace
                    ? MultimodalReasoningKind.Trace
                    : MultimodalReasoningKind.Summary,
                reasoning.Text),
            ChatReasoningStateReceived reasoning =>
                new MultimodalReasoningStateReceived(
                    reasoning.CandidateIndex,
                    reasoning.ItemIndex,
                    reasoning.State),
            ChatToolCallDelta tool => new MultimodalToolCallDelta(
                tool.CandidateIndex,
                tool.ItemIndex,
                tool.CallIdDelta,
                tool.NameDelta,
                tool.ArgumentsDelta,
                tool.InputKind),
            ChatCandidateCompleted completed => new MultimodalChatCandidateCompleted(
                completed.CandidateIndex,
                completed.FinishReason),
            ChatUsageReceived usage => new MultimodalChatUsageReceived(usage.Usage),
            _ => throw new NotSupportedException(
                $"Responses does not support stream event {streamEvent.GetType().Name}.")
        };
    }
}
