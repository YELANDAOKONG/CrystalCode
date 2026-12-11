using Crystal;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.External;
using CrystalCode.Engine.Tools.Todos;

namespace CrystalCode.Engine.Home;

internal static class SessionMapper
{
    public static List<SessionImageDocument> WriteImages(
        IEnumerable<ImageAttachment> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        return
        [
            .. images.OrderBy(static image => image.Number).Select(static image =>
                new SessionImageDocument
                {
                    Number = image.Number,
                    MimeType = image.MimeType,
                    Data = image.Data?.ToArray(),
                    Uri = image.Uri?.AbsoluteUri
                })
        ];
    }

    public static IReadOnlyDictionary<int, ImageAttachment> ReadImages(
        IEnumerable<SessionImageDocument>? documents,
        ImageBlobStore? store = null)
    {
        var images = new Dictionary<int, ImageAttachment>();
        foreach (var document in documents ?? [])
        {
            if (document is null
                || document.Number <= 0
                || string.IsNullOrWhiteSpace(document.MimeType)
                || (document.Data is not { Length: > 0 }
                    && string.IsNullOrWhiteSpace(document.ContentHash)
                    && string.IsNullOrWhiteSpace(document.Uri))
                || document.Data?.Length > ImageAttachment.MaximumBytes)
            {
                continue;
            }

            ImageAttachment image;
            try
            {
                if (document.Data is { Length: > 0 } data)
                {
                    image = new ImageAttachment(
                        document.Number,
                        document.MimeType,
                        data);
                }
                else if (store is not null
                    && store.TryLoad(document.ContentHash, document.MimeType, out var stored))
                {
                    image = new ImageAttachment(
                        document.Number,
                        document.MimeType,
                        stored);
                }
                else if (System.Uri.TryCreate(
                             document.Uri,
                             UriKind.Absolute,
                             out var uri)
                         && uri.Scheme is "http" or "https"
                         && uri.AbsoluteUri.Length <= 8192)
                {
                    image = new ImageAttachment(
                        document.Number,
                        document.MimeType,
                        uri);
                }
                else
                {
                    continue;
                }
            }
            catch (ArgumentException)
            {
                continue;
            }

            images.TryAdd(document.Number, image);
        }

        return images;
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
