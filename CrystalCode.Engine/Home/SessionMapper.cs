using Crystal;
using Crystal.Multimodal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.External;
using CrystalCode.Engine.Tools.Resources;
using CrystalCode.Engine.Tools.Todos;

namespace CrystalCode.Engine.Home;

internal static class SessionMapper
{
    public static IEnumerable<SessionAttachmentDocument> WriteAttachments(
        IEnumerable<ImageAttachment> images,
        IEnumerable<KeyValuePair<(ResourceKind Kind, int Number), MultimodalContent>>? resources = null)
    {
        ArgumentNullException.ThrowIfNull(images);
        foreach (var image in images.OrderBy(static image => image.Number))
        {
            yield return new SessionAttachmentDocument
            {
                Kind = ResourceKind.Image,
                Number = image.Number,
                MimeType = image.MimeType,
                Data = image.Data?.ToArray(),
                Uri = image.Uri?.AbsoluteUri
            };
        }

        foreach (var (key, content) in resources ?? [])
        {
            var (mimeType, fileName, source) = ResourceFile.InlineDetails(content);
            yield return new SessionAttachmentDocument
            {
                Kind = key.Kind,
                Number = key.Number,
                MimeType = mimeType,
                FileName = fileName,
                Data = source.Data.ToArray()
            };
        }
    }

    public static (Dictionary<int, ImageAttachment> Images,
        Dictionary<(ResourceKind Kind, int Number), MultimodalContent> Resources) ReadAttachments(
        IEnumerable<SessionAttachmentDocument>? documents,
        AttachmentBlobStore? store = null)
    {
        var images = new Dictionary<int, ImageAttachment>();
        var resources = new Dictionary<(ResourceKind, int), MultimodalContent>();
        foreach (var document in documents ?? [])
        {
            if (document is null || document.Number <= 0 || string.IsNullOrWhiteSpace(document.MimeType)
                || !ResourceKinds.All.Contains(document.Kind))
            {
                continue;
            }

            var kind = document.Kind;
            var data = ReadData(document, store);
            if (kind == ResourceKind.Image)
            {
                if (ReadImage(document, document.MimeType, data) is { } image)
                {
                    images.TryAdd(document.Number, image);
                }
            }
            else if (data is not null)
            {
                var fileName = string.IsNullOrWhiteSpace(document.FileName) ? null : document.FileName;
                resources.TryAdd((kind, document.Number), ResourceFile.FromBytes(kind, data, fileName));
            }
        }

        return (images, resources);
    }

    internal static ImageAttachment? ReadImage(SessionAttachmentDocument document, string mimeType, byte[]? data)
    {
        if (data is not null)
        {
            return new ImageAttachment(document.Number, mimeType, data);
        }

        // Invalid inline data takes precedence over a legacy remote locator.
        if (document.Data is not { Length: > 0 }
            && mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(document.Uri, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            && uri.AbsoluteUri.Length <= 8192)
        {
            return new ImageAttachment(document.Number, mimeType, uri);
        }

        return null;
    }

    public static byte[]? ReadData(SessionAttachmentDocument document, AttachmentBlobStore? store)
    {
        if (document.MimeType is not { } mimeType)
        {
            return null;
        }

        if (document.Data is { Length: > 0 } data)
        {
            return ResourceFile.MatchesMimeType(document.Kind, mimeType, data) ? data : null;
        }

        return store is not null && store.TryLoad(document.Kind, document.ContentHash, mimeType, out var stored) ? stored : null;
    }

    public static BuiltInToolDisablementDocument? WriteDisabledBuiltInTools(
        BuiltInToolDisablement disabled)
    {
        ArgumentNullException.ThrowIfNull(disabled);
        return disabled.Plan.Count == 0 && disabled.Work.Count == 0
            ? null
            : new BuiltInToolDisablementDocument
            {
                Plan = [.. disabled.Plan],
                Work = [.. disabled.Work]
            };
    }

    /// <summary>
    /// Reads saved session disablement. A name this build no longer knows is
    /// dropped, so a session saved by another version still opens.
    /// </summary>
    public static BuiltInToolDisablement ReadDisabledBuiltInTools(
        BuiltInToolDisablementDocument? document) =>
        document is null
            ? new BuiltInToolDisablement()
            : new BuiltInToolDisablement(
                KnownNames(document.Plan),
                KnownNames(document.Work));

    private static List<string> KnownNames(List<string>? names) =>
        names is null
            ? []
            : [.. names.Where(static name => name is not null
                && ExternalToolNames.IsReserved(name.Trim()))];

    public static List<SessionTodoDocument> WriteTodos(IEnumerable<TodoItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var documents = new List<SessionTodoDocument>();
        foreach (var item in items)
        {
            documents.Add(
                new SessionTodoDocument
                {
                    Id = item.Id,
                    Content = item.Content,
                    Status = TodoList.StatusName(item.Status)
                });
        }

        return documents;
    }

    public static List<TodoItem> ReadTodos(IEnumerable<SessionTodoDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var items = new List<TodoItem>();
        foreach (var document in documents)
        {
            if (string.IsNullOrWhiteSpace(document.Id)
                || string.IsNullOrWhiteSpace(document.Content)
                || !TodoList.TryParseStatus(document.Status, out var status))
            {
                continue;
            }

            items.Add(new TodoItem(document.Id, document.Content, status));
        }

        return items;
    }

    public static SessionUsageDocument? WriteUsage(TokenUsage? usage)
    {
        if (usage is null)
        {
            return null;
        }

        return new SessionUsageDocument
        {
            InputTokenCount = usage.InputTokenCount,
            OutputTokenCount = usage.OutputTokenCount,
            ReasoningTokenCount = usage.ReasoningTokenCount
        };
    }

    internal static TokenUsage? ReadStatsUsage(SessionDocument document) =>
        ReadUsage(document.CumulativeUsage ?? (document.ModelCalls == 1 ? document.Usage : null));

    internal static long? ReadReasoningStats(SessionDocument document)
    {
        if (document.ReasoningStats is { } stats)
        {
            return stats.ReportedTokens is >= 0 ? stats.ReportedTokens : null;
        }

        return ReadStatsUsage(document)?.ReasoningTokenCount;
    }

    public static TokenUsage? ReadUsage(SessionUsageDocument? document)
    {
        if (document is null)
        {
            return null;
        }

        if (document.InputTokenCount < 0 || document.OutputTokenCount < 0)
        {
            return null;
        }

        if (document.ReasoningTokenCount is < 0)
        {
            return null;
        }

        return new TokenUsage(
            document.InputTokenCount,
            document.OutputTokenCount,
            document.ReasoningTokenCount);
    }
}
