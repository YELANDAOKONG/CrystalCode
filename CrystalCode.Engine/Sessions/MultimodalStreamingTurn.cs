using Crystal;
using Crystal.Chat;
using Crystal.Multimodal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Tools;
using Crystal.Reasoning;
using Crystal.Tools;
using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Sessions.Interfaces;
using CrystalCode.Engine.Sessions.Transcripts;

namespace CrystalCode.Engine.Sessions;

/// <summary>Runs a multimodal user turn while preserving the text transcript.</summary>
public sealed class MultimodalStreamingTurn
{
    private SharedTurnBudget? _budget;
    private readonly IStreamingMultimodalChatClient _client;
    private readonly IMultimodalToolExecutor _executor;
    private readonly TurnLimits _limits;
    private readonly ITurnObserver? _observer;
    private readonly ReasoningOptions? _reasoning;
    private readonly Func<IReadOnlyList<ChatItem>, CancellationToken, Task<CompactionOutcome>>?
        _compactBeforeRound;
    private readonly SessionRetryOptions _retry;
    private readonly Func<int> _reserveImageNumber;
    private readonly Action<ImageAttachment> _addImage;
    private readonly Func<IDictionary<int, ImageAttachment>> _imageSnapshot;
    private readonly Action<IReadOnlyList<ChatItem>>? _commit;
    private readonly Func<IReadOnlyList<ChatItem>, CancellationToken, Task<IReadOnlyList<ChatItem>>>?
        _prepareModel;
    private readonly Func<ChatResponse, CancellationToken, Task>? _onModelResponse;
    private readonly Func<IReadOnlyList<ChatItem>, IDictionary<int, ImageAttachment>, IDictionary<int, ImageAttachment>>?
        _selectImages;
    private readonly Action<MultimodalChatRequest, IReadOnlyList<ChatItem>>? _onRequestFailed;

    private readonly IReadOnlyList<MultimodalContent>? _userResources;
    private readonly string? _resourceUserText;

    public MultimodalStreamingTurn(
        IStreamingMultimodalChatClient client,
        IMultimodalToolExecutor executor,
        TurnLimits limits,
        IDictionary<int, ImageAttachment> images,
        ITurnObserver? observer = null,
        ReasoningOptions? reasoning = null,
        Func<IReadOnlyList<ChatItem>, CancellationToken, Task<CompactionOutcome>>?
            compactBeforeRound = null,
        SessionRetryOptions? retry = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(images);
        _client = client;
        _executor = executor;
        _limits = limits;
        var imageGate = new object();
        var nextImageNumber = images.Keys.DefaultIfEmpty(0).Max() + 1;
        _reserveImageNumber = () =>
        {
            lock (imageGate)
            {
                return nextImageNumber++;
            }
        };
        _addImage = image =>
        {
            lock (imageGate)
            {
                images.Add(image.Number, image);
            }
        };
        _imageSnapshot = () =>
        {
            lock (imageGate)
            {
                return new Dictionary<int, ImageAttachment>(images);
            }
        };
        _observer = observer;
        _reasoning = reasoning;
        _compactBeforeRound = compactBeforeRound;
        _retry = retry ?? SessionRetryOptions.Default;
    }

    internal MultimodalStreamingTurn(
        IStreamingMultimodalChatClient client,
        IMultimodalToolExecutor executor,
        TurnLimits limits,
        IDictionary<int, ImageAttachment> images,
        ITurnObserver? observer,
        ReasoningOptions? reasoning,
        Func<IReadOnlyList<ChatItem>, CancellationToken, Task<CompactionOutcome>>?
            compactBeforeRound,
        SessionRetryOptions? retry,
        Func<int> reserveImageNumber,
        Action<ImageAttachment> addImage,
        Func<IDictionary<int, ImageAttachment>> imageSnapshot,
        Action<IReadOnlyList<ChatItem>>? commit = null,
        Func<IReadOnlyList<ChatItem>, CancellationToken, Task<IReadOnlyList<ChatItem>>>? prepareModel = null,
        Func<ChatResponse, CancellationToken, Task>? onModelResponse = null,
        SharedTurnBudget? budget = null,
        Func<IReadOnlyList<ChatItem>, IDictionary<int, ImageAttachment>, IDictionary<int, ImageAttachment>>?
            selectImages = null,
        Action<MultimodalChatRequest, IReadOnlyList<ChatItem>>? onRequestFailed = null,
        IReadOnlyList<MultimodalContent>? userResources = null,
        string? resourceUserText = null)
        : this(client, executor, limits, images, observer, reasoning, compactBeforeRound, retry)
    {
        _reserveImageNumber = reserveImageNumber;
        _addImage = addImage;
        _imageSnapshot = imageSnapshot;
        _commit = commit;
        _prepareModel = prepareModel;
        _budget = budget;
        _onModelResponse = onModelResponse;
        _selectImages = selectImages;
        _onRequestFailed = onRequestFailed;
        _userResources = userResources;
        _resourceUserText = resourceUserText;
    }

    public async Task<TurnResult> RunAsync(
        IReadOnlyList<ChatItem> items,
        CancellationToken cancellationToken = default,
        MultimodalChatRequest? initialRequest = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        var transcript = new List<ChatItem>(items);
        var pendingResources = new Dictionary<string, List<MultimodalContent>>(StringComparer.Ordinal);
        var modelCallCount = 0;
        var toolCallCount = 0;
        var consecutivePauses = 0;
        var usage = new UsageAccumulator();
        ContextAnchor? anchor = null;
        bool roundActive = false;
        TokenUsage? roundUsage = null;

        void FinishRound(string reason)
        {
            if (roundActive)
            {
                roundActive = false;
                _observer?.OnModelRoundFinished(reason, roundUsage);
            }
        }

        using var durationSource = _limits.MaximumDuration is TimeSpan duration
            ? new CancellationTokenSource(duration)
            : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            durationSource.Token);

        try
        {
            while (true)
            {
                if (initialRequest is null && _compactBeforeRound is not null)
                {
                    var compacted = await _compactBeforeRound(transcript, linked.Token);
                    if (compacted.Kind == CompactionKind.Exhausted)
                    {
                        _observer?.OnModelRoundClosed();
                        return Create(
                            TurnStopReason.ContextOverflow,
                            modelCallCount,
                            toolCallCount,
                            usage,
                            transcript);
                    }

                    if (compacted.Kind == CompactionKind.Applied)
                    {
                        transcript.Clear();
                        transcript.AddRange(compacted.Transcript);
                        // The report counted text that compaction just removed.
                        anchor = null;
                    }
                }

                if ((_limits.MaximumModelCalls is int maximumModelCalls
                    && modelCallCount >= maximumModelCalls) || _budget?.TryModelCall() == false)
                {
                    _observer?.OnModelRoundClosed();
                    return Create(
                        TurnStopReason.ModelCallLimitReached,
                        modelCallCount,
                        toolCallCount,
                        usage,
                        transcript);
                }

                modelCallCount++;
                _observer?.OnCallCountsUpdated(modelCallCount, toolCallCount);
                var request = initialRequest;
                if (request is null)
                {
                    var outbound = await PrepareOutboundAsync(transcript, linked.Token);
                    var held = _imageSnapshot();
                    var converted = MultimodalTranscript.Convert(
                        outbound,
                        _selectImages is null ? held : _selectImages(outbound, held),
                        pendingResources);
                    request = new MultimodalChatRequest(
                        AttachUserResources(outbound, converted),
                        _executor.Definitions,
                        _reasoning);
                }
                pendingResources.Clear();
                initialRequest = null;
                linked.Token.ThrowIfCancellationRequested();
                roundUsage = null;
                roundActive = true;
                _observer?.OnModelRoundStarted();
                ChatResponse response;
                try
                {
                    response = await StreamModelAsync(request, usage, linked.Token);
                }
                catch (Exception) when (!linked.Token.IsCancellationRequested)
                {
                    _onRequestFailed?.Invoke(request, transcript.ToArray());
                    throw;
                }
                roundUsage = response.Usage;
                usage.Add(response.Usage);
                _observer?.OnUsageUpdated(response.Usage ?? usage.Last, usage.Build());
                await ReportResponseAsync(response, linked.Token);

                var candidate = response.Candidates[0];
                var marked = transcript.Count;
                if (CandidateRound.IsPaused(candidate))
                {
                    CandidateRound.AppendWithoutToolCalls(transcript, candidate.Items);
                    Commit(transcript, marked);
                    anchor = PublishAnchor(response.Usage, transcript) ?? anchor;
                    _observer?.OnModelRoundClosed();
                    if (++consecutivePauses > CandidateRound.MaximumConsecutivePauses)
                    {
                        _observer?.OnFault(CandidateRound.PauseLimitFault);
                        FinishRound(TurnStopReason.Failed.Value);
                        return Create(
                            TurnStopReason.Failed,
                            modelCallCount,
                            toolCallCount,
                            usage,
                            transcript);
                    }

                    FinishRound("paused");
                    continue;
                }

                consecutivePauses = 0;
                if (CandidateRound.TryStop(candidate, transcript, out var stopReason, out var fault))
                {
                    Commit(transcript, marked);
                    if (fault is not null)
                    {
                        _observer?.OnFault(fault);
                    }

                    _observer?.OnModelRoundClosed();
                    FinishRound(stopReason.Value);
                    return Create(
                        stopReason,
                        modelCallCount,
                        toolCallCount,
                        usage,
                        transcript);
                }

                var toolCalls = candidate.Items.OfType<ToolCall>().ToArray();
                if (toolCalls.Length == 0)
                {
                    transcript.AddRange(candidate.Items);
                    Commit(transcript, marked);
                    PublishAnchor(response.Usage, transcript);
                    _observer?.OnModelRoundClosed();
                    FinishRound(TurnStopReason.Completed.Value);
                    return Create(
                        TurnStopReason.Completed,
                        modelCallCount,
                        toolCallCount,
                        usage,
                        transcript);
                }

                if ((_limits.MaximumToolCalls is int maximumToolCalls
                    && toolCalls.Length > maximumToolCalls - toolCallCount) || _budget?.TryToolBatch(toolCalls.Length) == false)
                {
                    CandidateRound.AppendWithoutToolCalls(transcript, candidate.Items);
                    Commit(transcript, marked);
                    _observer?.OnModelRoundClosed();
                    FinishRound(TurnStopReason.ToolCallLimitReached.Value);
                    return Create(
                        TurnStopReason.ToolCallLimitReached,
                        modelCallCount,
                        toolCallCount,
                        usage,
                        transcript);
                }

                transcript.AddRange(candidate.Items);
                Commit(transcript, marked);
                anchor = PublishAnchor(response.Usage, transcript) ?? anchor;

                toolCallCount += toolCalls.Length;
                _observer?.OnCallCountsUpdated(modelCallCount, toolCallCount);
                _observer?.OnModelRoundClosed();
                _observer?.OnToolCalls(toolCalls);
                var multimodalCalls = toolCalls.Select(static call =>
                    new MultimodalToolCall(
                        call.CallId,
                        call.Name,
                        call.Arguments,
                        call.InputKind));
                var multimodalResults = await _executor.ExecuteAsync(
                    multimodalCalls,
                    linked.Token);
                var toolResults = ConvertToolResults(multimodalResults, pendingResources);
                marked = transcript.Count;
                transcript.AddRange(toolResults);
                Commit(transcript, marked);
                _observer?.OnToolResults(toolResults);
                FinishRound(TurnStopReason.Completed.Value);
                _observer?.OnContextEstimated(TokenEstimator.Context(transcript, anchor));
            }
        }
        catch (OperationCanceledException) when (durationSource.IsCancellationRequested)
        {
            _observer?.OnModelRoundClosed();
            FinishRound(TurnStopReason.DurationLimitReached.Value);
            return Create(
                TurnStopReason.DurationLimitReached,
                modelCallCount,
                toolCallCount,
                usage,
                transcript);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _observer?.OnModelRoundClosed();
            FinishRound(TurnStopReason.Interrupted.Value);
            return Create(
                TurnStopReason.Interrupted,
                modelCallCount,
                toolCallCount,
                usage,
                transcript);
        }
        catch (Exception exception)
        {
            // The filters above own every cancellation this turn requested.
            // Any other cancellation, such as an HTTP client timeout, is a
            // failed request rather than an interrupt.
            _observer?.OnModelRoundClosed();
            _observer?.OnFault(exception);
            FinishRound(TurnStopReason.Failed.Value);
            return Create(
                TurnStopReason.Failed,
                modelCallCount,
                toolCallCount,
                usage,
                transcript);
        }
    }

    private ContextAnchor? PublishAnchor(TokenUsage? usage, List<ChatItem> transcript)
    {
        var anchor = ContextAnchor.From(usage, transcript);
        if (anchor is not null)
        {
            _observer?.OnContextAnchored(anchor);
        }

        return anchor;
    }

    private async Task<IReadOnlyList<ChatItem>> PrepareOutboundAsync(
        IReadOnlyList<ChatItem> transcript,
        CancellationToken cancellationToken)
    {
        if (_prepareModel is null)
        {
            return transcript;
        }

        var prepared = await _prepareModel(transcript, cancellationToken);
        ArgumentNullException.ThrowIfNull(prepared);
        return prepared;
    }

    private async Task ReportResponseAsync(ChatResponse response, CancellationToken cancellationToken)
    {
        if (_onModelResponse is null || response.Candidates.Count == 0)
        {
            return;
        }

        await _onModelResponse(response, cancellationToken);
    }

    private Task<ChatResponse> StreamModelAsync(
        MultimodalChatRequest request,
        UsageAccumulator usage,
        CancellationToken cancellationToken) =>
        SessionRetry.RunAsync(
            token => StreamOnceAsync(request, usage, token),
            _retry,
            attempt => _observer?.OnRetry(attempt),
            cancellationToken);

    private async Task<ChatResponse> StreamOnceAsync(
        MultimodalChatRequest request,
        UsageAccumulator usage,
        CancellationToken cancellationToken)
    {
        var assembler = new ChatStreamAssembler();
        TokenUsage? attemptUsage = null;
        try
        {
            await foreach (var streamEvent in _client.StreamAsync(request, cancellationToken))
            {
                var converted = MultimodalStreamAdapter.Convert(streamEvent);
                if (converted is null)
                {
                    continue;
                }
                _observer?.OnStreamEvent(converted);
                if (converted is ChatUsageReceived { Usage: not null } usageReceived)
                {
                    attemptUsage = usageReceived.Usage;
                    // A mid-stream snapshot can carry a partial input side, so only
                    // the finished response may move the context figure.
                    _observer?.OnUsageUpdated(null, usage.Preview(attemptUsage));
                }
                assembler.Apply(converted);
            }
            return assembler.ToResponse();
        }
        catch
        {
            if (attemptUsage is not null)
            {
                usage.Add(attemptUsage);
                _observer?.OnUsageUpdated(attemptUsage, usage.Build());
            }
            throw;
        }
    }

    private TurnResult Create(
        TurnStopReason stopReason,
        int modelCallCount,
        int toolCallCount,
        UsageAccumulator usage,
        List<ChatItem> transcript)
    {
        var marked = transcript.Count;
        ReconcilePendingToolCalls(transcript);
        Commit(transcript, marked);
        return new TurnResult(
            stopReason,
            modelCallCount,
            toolCallCount,
            usage.Last,
            transcript,
            usage.Build());
    }

    private IReadOnlyList<MultimodalChatItem> AttachUserResources(
        IReadOnlyList<ChatItem> outbound, IReadOnlyList<MultimodalChatItem> items)
    {
        if (_userResources is not { Count: > 0 })
        {
            return items;
        }

        for (var index = outbound.Count - 1; index >= 0; index--)
        {
            if (outbound[index] is not ChatMessage message || message.Role != ChatRole.User)
            {
                continue;
            }

            if (message.Text == _resourceUserText && items[index] is MultimodalMessage user)
            {
                var attached = items.ToArray();
                attached[index] = new MultimodalMessage(user.Role, user.Contents.Concat(_userResources));
                return attached;
            }

            break;
        }

        return items;
    }

    private IReadOnlyList<ToolResult> ConvertToolResults(
        IReadOnlyList<MultimodalToolResult> results,
        Dictionary<string, List<MultimodalContent>> pendingResources)
    {
        var converted = new List<ToolResult>(results.Count);
        foreach (var result in results)
        {
            var blocks = new List<string>();
            List<MultimodalContent> resources = [];
            var unsupported = false;
            foreach (var content in result.Contents)
            {
                switch (content)
                {
                    case TextContent text:
                        blocks.Add(text.Text);
                        break;
                    case ImageContent image:
                        try
                        {
                            var attachment = CreateAttachment(image.Image);
                            _addImage(attachment);
                            blocks.Add(attachment.TrustedMarker);
                        }
                        catch (Exception exception) when (exception is ArgumentException
                            or NotSupportedException)
                        {
                            blocks.Add("Tool returned an unsupported image source.");
                            unsupported = true;
                        }

                        break;
                    case AudioContent { Audio.Source: InlineMediaSource }
                        or VideoContent { Video.Source: InlineMediaSource }
                        or FileContent { File.Source: InlineMediaSource }
                        when _client.Capabilities.Inputs.Any(input => input.Modality == content.Modality
                            && input.SourceKinds.Contains(MediaSourceKind.Inline)):
                        resources.Add(content);
                        break;
                    default:
                        blocks.Add(
                            $"Tool returned unsupported {content.Modality.Value} content.");
                        unsupported = true;
                        break;
                }
            }

            var succeeded = !unsupported && result.Status == MultimodalToolResultStatus.Success;
            if (succeeded && resources.Count > 0)
            {
                pendingResources[result.CallId] = resources;
            }

            converted.Add(new ToolResult(result.CallId, string.Join("\n\n", blocks),
                succeeded ? ToolResultStatus.Success : ToolResultStatus.Failure));
        }

        return converted;
    }

    private ImageAttachment CreateAttachment(ImageMedia image)
    {
        var number = _reserveImageNumber();
        return image.Source switch
        {
            InlineMediaSource inline => new ImageAttachment(
                number,
                image.MimeType.Value,
                inline.Data),
            UriMediaSource uri => new ImageAttachment(
                number,
                image.MimeType.Value,
                uri.Uri),
            _ => throw new NotSupportedException(
                $"Tool image source {image.Source.Kind.Value} is not supported yet.")
        };
    }

    private static void ReconcilePendingToolCalls(List<ChatItem> transcript)
    {
        var completed = new HashSet<string>(
            transcript.OfType<ToolResult>().Select(static result => result.CallId),
            StringComparer.Ordinal);
        foreach (var call in transcript.OfType<ToolCall>().ToArray())
        {
            if (completed.Add(call.CallId))
            {
                transcript.Add(new ToolResult(
                    call.CallId,
                    "Tool execution was interrupted by user.",
                    ToolResultStatus.Failure));
            }
        }
    }

    private void Commit(List<ChatItem> transcript, int marked)
    {
        if (_commit is null || transcript.Count <= marked)
        {
            return;
        }

        _commit(transcript.GetRange(marked, transcript.Count - marked));
    }
}
