using Crystal.Chat;
using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions;

/// <summary>Owns the session's model clients. A provider may return one instance for several roles.</summary>
internal sealed class SessionModelClients(IStreamingChatClient work, IStreamingMultimodalChatClient? multimodal) : IDisposable
{
    private readonly Dictionary<ResourceKind, IStreamingMultimodalChatClient> _descriptions = [];
    private (IStreamingChatClient? Client, string? Key) _approval;
    private (IStreamingChatClient? Client, string? Key) _extended;
    private (IStreamingChatClient? Client, string? Key) _compaction;
    private bool _disposed;

    public IStreamingChatClient Work { get; private set; } = work;
    public IStreamingMultimodalChatClient? Multimodal { get; private set; } = multimodal;
    public IStreamingChatClient? Approval => _approval.Client;
    public IStreamingChatClient? Extended => _extended.Client;
    public IStreamingChatClient? Compaction => _compaction.Client;

    public bool HasApproval(string key) => Approval is not null && _approval.Key == key;

    public bool HasExtended(string key) => Extended is not null && _extended.Key == key;

    public bool HasCompaction(string key) => Compaction is not null && _compaction.Key == key;

    public void ReplaceWork(IStreamingChatClient next, IStreamingMultimodalChatClient? multimodal)
    {
        var previous = Work;
        var previousMultimodal = Multimodal;
        Work = next;
        Multimodal = multimodal;
        ReleaseUnused(previous);
        if (!ReferenceEquals(previous, previousMultimodal))
        {
            ReleaseUnused(previousMultimodal);
        }
    }

    public void SetApproval(IStreamingChatClient? client, string? key)
    {
        var previous = Approval;
        _approval = (client, key);
        ReleaseUnused(previous);
    }

    public void SetExtended(IStreamingChatClient? client, string? key)
    {
        var previous = Extended;
        _extended = (client, key);
        ReleaseUnused(previous);
    }

    public void SetCompaction(IStreamingChatClient? client, string? key)
    {
        var previous = Compaction;
        _compaction = (client, key);
        ReleaseUnused(previous);
    }

    public IStreamingMultimodalChatClient? Description(ResourceKind kind) => _descriptions.GetValueOrDefault(kind);

    public void AddDescription(ResourceKind kind, IStreamingMultimodalChatClient client) => _descriptions.Add(kind, client);

    public void ReleaseDescription(ResourceKind kind)
    {
        if (_descriptions.Remove(kind, out var client))
        {
            ReleaseUnused(client);
        }
    }

    public void ReleaseDescriptions()
    {
        foreach (var kind in _descriptions.Keys.ToArray())
        {
            ReleaseDescription(kind);
        }
    }

    public void ClearSideClients()
    {
        SetExtended(null, null);
        SetApproval(null, null);
        SetCompaction(null, null);
        ReleaseDescriptions();
    }

    public void ReleaseUnused(object? client)
    {
        if (client is IDisposable disposable && !ReferenceEquals(client, Work)
            && !ReferenceEquals(client, Multimodal) && !ReferenceEquals(client, Approval)
            && !ReferenceEquals(client, Extended) && !ReferenceEquals(client, Compaction)
            && !_descriptions.Values.Any(value => ReferenceEquals(value, client)))
        {
            disposable.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ClearSideClients();
        (Work as IDisposable)?.Dispose();
        if (!ReferenceEquals(Work, Multimodal))
        {
            (Multimodal as IDisposable)?.Dispose();
        }
    }
}
