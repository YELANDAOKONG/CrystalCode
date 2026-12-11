using System.Text.RegularExpressions;

using Crystal.Multimodal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Sessions;

/// <summary>Owns short-lived, origin-bound media pending a user turn.</summary>
internal sealed partial class ResourceDrafts
{
    private const int MaximumDrafts = 16;
    private const long MaximumDraftBytes = 4L * ResourceFile.MaximumBytes;
    private readonly Dictionary<string, (ResourceKind Kind, MultimodalContent Content, string? Owner, int Bytes, bool Queued)> _drafts = new(StringComparer.Ordinal);

    public bool TryAdd(ResourceKind kind, MultimodalContent content, string? owner, int bytes, out string marker)
    {
        marker = string.Empty;
        if (_drafts.Count >= MaximumDrafts || _drafts.Values.Sum(entry => (long)entry.Bytes) + bytes > MaximumDraftBytes)
        {
            return false;
        }

        marker = $"\u2063[{ResourceKinds.Title(kind)} attachment {Guid.NewGuid():N}]";
        _drafts.Add(marker, (kind, content, owner, bytes, false));
        return true;
    }

    public bool Validate(string text, string? owner, bool fromQueue, Func<ResourceKind, bool> accepts, out string error)
    {
        long bytes = 0;
        foreach (var marker in Markers(text))
        {
            if (!_drafts.TryGetValue(marker, out var draft) || (fromQueue ? !draft.Queued : draft.Owner != owner))
            {
                error = "The prompt contains an unavailable resource attachment.";
                return false;
            }

            if (!accepts(draft.Kind))
            {
                error = $"The selected model and provider do not support {ResourceKinds.Word(draft.Kind)} input.";
                return false;
            }

            bytes += draft.Bytes;
        }

        error = bytes > ResourceFile.MaximumBytes ? "Prompt attachments exceed the 20 MiB combined limit." : string.Empty;
        return error.Length == 0;
    }

    public void MarkQueued(string text, string? owner)
    {
        foreach (var marker in Markers(text))
        {
            if (_drafts.TryGetValue(marker, out var draft) && draft.Owner == owner)
            {
                _drafts[marker] = (draft.Kind, draft.Content, draft.Owner, draft.Bytes, true);
            }
        }
    }

    public IReadOnlyList<MultimodalContent> Take(string text)
    {
        var contents = new List<MultimodalContent>();
        foreach (var marker in Markers(text))
        {
            if (_drafts.Remove(marker, out var draft))
            {
                contents.Add(draft.Content);
            }
        }

        return contents;
    }

    public void Prune(string text, string? owner, IReadOnlyList<string> queued)
    {
        foreach (var (marker, draft) in _drafts.ToArray())
        {
            if (draft.Owner == owner && !text.Contains(marker, StringComparison.Ordinal)
                && !queued.Any(value => value.Contains(marker, StringComparison.Ordinal)))
            {
                _drafts.Remove(marker);
            }
        }
    }

    public void DiscardQueued()
    {
        foreach (var (marker, draft) in _drafts.ToArray())
        {
            if (draft.Queued)
            {
                _drafts.Remove(marker);
            }
        }
    }

    public void Unqueue(string text)
    {
        foreach (var marker in Markers(text))
        {
            if (_drafts.TryGetValue(marker, out var draft))
            {
                _drafts[marker] = (draft.Kind, draft.Content, draft.Owner, draft.Bytes, false);
            }
        }
    }

    public void Clear() => _drafts.Clear();

    public static string Display(string text) =>
        MarkerPattern().Replace(text, static match => $"[{match.Groups[1].Value} attachment]");

    private static IEnumerable<string> Markers(string text) =>
        MarkerPattern().Matches(text).Select(match => match.Value).Distinct(StringComparer.Ordinal);

    [GeneratedRegex(@"\u2063\[(Audio|Video|Document) attachment [0-9a-f]{32}\]", RegexOptions.CultureInvariant)]
    private static partial Regex MarkerPattern();
}
