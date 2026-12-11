using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Tools;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Chooses which session resources a model request carries. An omitted
/// resource is never deleted: the transcript and the
/// session keep it, and the request shows only its marker text. Omission is
/// one-way for the life of the trimmer, so a trimmed resource does not come
/// back when new ones arrive and the request prefix changes only when a trim
/// triggers.
/// </summary>
public sealed class ResourceTrimmer
{
    private readonly HashSet<(ResourceKind Kind, int Number)> _omitted = [];

    /// <summary>
    /// Trims by the automatic limits when they are enabled, then returns the
    /// images the request may carry. Earlier omissions always apply.
    /// </summary>
    public IDictionary<int, ImageAttachment> Apply(
        IReadOnlyList<ChatItem> transcript,
        IDictionary<int, ImageAttachment> images,
        ResourceTrimSettings settings)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        ArgumentNullException.ThrowIfNull(images);
        ArgumentNullException.ThrowIfNull(settings);
        return Apply(transcript, images, new Dictionary<(ResourceKind, int), MultimodalContent>(), settings).Images;
    }

    internal RequestAttachments Apply(
        IReadOnlyList<ChatItem> transcript,
        IDictionary<int, ImageAttachment> images,
        IReadOnlyDictionary<(ResourceKind Kind, int Number), MultimodalContent> resources,
        ResourceTrimSettings settings)
    {
        if (settings.Enabled)
        {
            TrimAutomatically(Referenced(transcript, ByteCounts(images, resources), settings.IncludeUserResources), settings);
        }

        return new RequestAttachments(
            images.Where(pair => !_omitted.Contains((ResourceKind.Image, pair.Key))).ToDictionary(),
            resources.Where(pair => !_omitted.Contains(pair.Key)).ToDictionary()
        );
    }

    /// <summary>
    /// Leaves all but the newest <paramref name="keep"/> trimmable attachments out
    /// of later requests, whether or not automatic trimming is enabled.
    /// </summary>
    public ResourceTrimResult Trim(
        IReadOnlyList<ChatItem> transcript,
        IDictionary<int, ImageAttachment> images,
        int keep,
        bool includeUserResources)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        ArgumentNullException.ThrowIfNull(images);
        return Trim(transcript, images, new Dictionary<(ResourceKind, int), MultimodalContent>(), keep, includeUserResources);
    }

    internal ResourceTrimResult Trim(
        IReadOnlyList<ChatItem> transcript,
        IDictionary<int, ImageAttachment> images,
        IReadOnlyDictionary<(ResourceKind Kind, int Number), MultimodalContent> resources,
        int keep,
        bool includeUserResources)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(keep);
        var trimmable = Referenced(transcript, ByteCounts(images, resources), includeUserResources)
            .Where(static entry => entry.Trimmable)
            .ToList();
        return Omit(trimmable.Take(Math.Max(0, trimmable.Count - keep)));
    }

    public void Reset() => _omitted.Clear();

    private void TrimAutomatically(List<Reference> referenced, ResourceTrimSettings settings)
    {
        var trimmable = referenced.Where(static entry => entry.Trimmable).ToList();
        if (trimmable.Count > settings.KeepRecent + settings.Slack)
        {
            Omit(trimmable.Take(trimmable.Count - settings.KeepRecent));
            trimmable = [.. trimmable.Where(entry => !_omitted.Contains(entry.Key))];
        }

        if (settings.MaxBytes == 0)
        {
            return;
        }

        var total = referenced
            .Where(entry => !_omitted.Contains(entry.Key))
            .Sum(static entry => entry.ByteCount);
        // The newest trimmable attachment always stays, even when it alone exceeds the budget.
        foreach (var entry in trimmable.Take(Math.Max(0, trimmable.Count - 1)))
        {
            if (total <= settings.MaxBytes)
            {
                return;
            }

            _omitted.Add(entry.Key);
            total -= entry.ByteCount;
        }
    }

    private ResourceTrimResult Omit(IEnumerable<Reference> entries)
    {
        var count = 0;
        long bytes = 0;
        foreach (var entry in entries)
        {
            if (_omitted.Add(entry.Key))
            {
                count++;
                bytes += entry.ByteCount;
            }
        }

        return new ResourceTrimResult(count, bytes);
    }

    /// <summary>
    /// Attachments in the transcript, ordered by first mention. Previously
    /// omitted attachments are excluded.
    /// </summary>
    private List<Reference> Referenced(
        IReadOnlyList<ChatItem> transcript,
        IReadOnlyDictionary<(ResourceKind Kind, int Number), long> bytes,
        bool includeUserResources)
    {
        var references = new List<Reference>();
        var seen = new HashSet<(ResourceKind Kind, int Number)>();
        foreach (var item in transcript)
        {
            var (content, trimmable) = item switch
            {
                ToolResult result => (SessionContent.FromToolResult(result), true),
                ChatMessage { Role: var role } message when role == ChatRole.User =>
                    (SessionContent.FromMessage(message), includeUserResources),
                _ => (null, false)
            };
            if (content is null)
            {
                continue;
            }

            foreach (var attachment in content.Attachments)
            {
                var key = (attachment.Kind, attachment.Number);
                if (bytes.TryGetValue(key, out var byteCount) && seen.Add(key) && !_omitted.Contains(key))
                {
                    references.Add(new Reference(key, byteCount, trimmable));
                }
            }
        }

        return references;
    }

    private static Dictionary<(ResourceKind Kind, int Number), long> ByteCounts(
        IDictionary<int, ImageAttachment> images,
        IReadOnlyDictionary<(ResourceKind Kind, int Number), MultimodalContent> resources)
    {
        var bytes = images.ToDictionary(pair => (ResourceKind.Image, pair.Key), pair => (long)pair.Value.ByteCount);
        foreach (var (key, content) in resources)
        {
            var (_, _, source) = ResourceFile.InlineDetails(content);
            bytes.Add(key, source.Length!.Value);
        }

        return bytes;
    }

    private readonly record struct Reference((ResourceKind Kind, int Number) Key, long ByteCount, bool Trimmable);
}
