using System.Runtime.CompilerServices;

using Crystal.Chat;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Server.Tests.Support;

/// <summary>
/// A model that replays scripted rounds and then holds the stream open until
/// cancelled, registered for the Ollama protocol so no key is needed.
/// </summary>
internal sealed class ScriptedModel : IStreamingChatClient, IPlugin, IChatClientFactory
{
    private readonly Queue<IReadOnlyList<ChatStreamEvent>> _rounds;
    private readonly Queue<string> _completions = new();
    private readonly bool _holdWhenEmpty;

    public ScriptedModel(bool holdWhenEmpty, params IReadOnlyList<ChatStreamEvent>[] rounds)
    {
        _holdWhenEmpty = holdWhenEmpty;
        _rounds = new Queue<IReadOnlyList<ChatStreamEvent>>(rounds);
    }

    public string Name => "scripted";

    /// <summary>Hold without streaming any text first, so the turn shows no output.</summary>
    public bool Silent { get; init; }

    public IReadOnlyList<string> CompletionTexts
    {
        init => _completions = new Queue<string>(value);
    }

    public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PluginContribution Contribute() => new(clients: [this]);

    public bool CanCreate(ProviderProtocol protocol) => protocol == ProviderProtocol.Ollama;

    public IStreamingChatClient Create(HarnessSettings settings, string apiKey) => this;

    /// <summary>The client for models that declare multimodal input.</summary>
    public VisionModel? Vision { get; init; }

    public Crystal.Multimodal.Chat.IStreamingMultimodalChatClient? CreateMultimodal(HarnessSettings settings, string apiKey) =>
        ResourceKinds.All.Any(kind => ResourceKinds.Accepts(settings.ActiveModel, kind)) ? Vision : null;

    public Crystal.Multimodal.Chat.IStreamingMultimodalChatClient? CreateMultimodal(
        HarnessSettings settings, ProviderCredential credential, Func<ProviderRequestContext> requestContext,
        MultimodalFileRequests fileRequests)
    {
        var client = CreateMultimodal(settings, credential.ApiKey);
        if (client is VisionModel vision)
        {
            vision.UploadActivity = () => requestContext().ReportAttachmentUpload;
        }

        return client;
    }

    public IAsyncEnumerable<ChatStreamEvent> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        lock (_rounds)
        {
            if (_rounds.Count > 0)
            {
                return EnumerateAsync(_rounds.Dequeue(), cancellationToken);
            }
        }

        return _holdWhenEmpty
            ? HoldAsync(cancellationToken)
            : EnumerateAsync([new ChatTextDelta(0, 0, ChatRole.Assistant, "ok"), new ChatCandidateCompleted(0, Crystal.FinishReason.Stop)], cancellationToken);
    }

    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? text;
        lock (_completions)
        {
            if (!_completions.TryDequeue(out text))
            {
                throw new NotSupportedException("No completion is scripted.");
            }
        }

        return Task.FromResult(new ChatResponse([
            new ChatCandidate([new ChatMessage(ChatRole.Assistant, text)], Crystal.FinishReason.Stop)
        ]));
    }

    private async IAsyncEnumerable<ChatStreamEvent> HoldAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!Silent)
        {
            yield return new ChatTextDelta(0, 0, ChatRole.Assistant, "working");
        }

        Held.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private static async IAsyncEnumerable<ChatStreamEvent> EnumerateAsync(
        IReadOnlyList<ChatStreamEvent> events,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var value in events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return value;
            await Task.Yield();
        }
    }
}
