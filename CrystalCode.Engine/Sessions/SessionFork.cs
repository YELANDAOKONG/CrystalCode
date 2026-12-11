using CrystalCode.Engine.Home;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Creates an independent persisted branch from a session document.
/// </summary>
internal static class SessionFork
{
    public static SessionDocument Create(
        SessionDocument source,
        string id,
        string workspaceRoot,
        DateTimeOffset createdUtc)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        return new SessionDocument
        {
            Id = id.Trim(),
            Workspace = Path.GetFullPath(workspaceRoot),
            PlanMode = source.PlanMode,
            Mode = source.Mode,
            CreatedUtc = createdUtc,
            Items = source.Items.Select(CloneItem).ToList(),
            Archive = source.Archive?.Select(CloneItem).ToList(),
            Images = source.Images.OfType<SessionImageDocument>().Select(CloneImage).ToList(),
            Todos = source.Todos.Select(CloneTodo).ToList(),
            UserTurns = Math.Max(0, source.UserTurns),
            ModelCalls = Math.Max(0, source.ModelCalls),
            ToolCalls = Math.Max(0, source.ToolCalls),
            Usage = CloneUsage(source.Usage),
            CumulativeUsage = CloneUsage(source.CumulativeUsage),
            // Historical cache totals belong to the session that sent the requests.
            Children = source.Children.Select(CloneChild).ToList()
        };
    }

    private static ChildSessionDocument CloneChild(ChildSessionDocument child) => child with
    {
        Items = child.Items.Select(CloneItem).ToArray(),
        Archive = child.Archive.Select(CloneItem).ToArray(),
        Images = child.Images.Select(CloneImage).ToArray(),
        Notes = child.Notes.ToArray(),
        Tools = child.Tools.ToArray(),
        Todos = child.Todos.Select(CloneTodo).ToArray(),
        Usage = CloneUsage(child.Usage),
        CumulativeUsage = CloneUsage(child.CumulativeUsage)
    };

    private static SessionItemDocument CloneItem(SessionItemDocument item) =>
        new()
        {
            Kind = item.Kind,
            Role = item.Role,
            Text = item.Text,
            CallId = item.CallId,
            Name = item.Name,
            Arguments = item.Arguments,
            InputKind = item.InputKind,
            Status = item.Status,
            Segments = CloneSegments(item.Segments),
            StateFormat = item.StateFormat,
            StateData = item.StateData
        };

    private static List<SessionReasoningSegment>? CloneSegments(
        List<SessionReasoningSegment>? segments) =>
        segments?.Select(CloneSegment).ToList();

    private static SessionReasoningSegment CloneSegment(SessionReasoningSegment segment) =>
        new()
        {
            Text = segment.Text,
            Kind = segment.Kind
        };

    private static SessionImageDocument CloneImage(SessionImageDocument image) =>
        new()
        {
            Number = image.Number,
            MimeType = image.MimeType,
            Data = image.Data?.ToArray(),
            ContentHash = image.ContentHash,
            FileName = image.FileName,
            Uri = image.Uri
        };

    private static SessionTodoDocument CloneTodo(SessionTodoDocument todo) =>
        new()
        {
            Id = todo.Id,
            Content = todo.Content,
            Status = todo.Status
        };

    private static SessionUsageDocument? CloneUsage(SessionUsageDocument? usage) =>
        usage is null
            ? null
            : new SessionUsageDocument
            {
                InputTokenCount = usage.InputTokenCount,
                OutputTokenCount = usage.OutputTokenCount,
                ReasoningTokenCount = usage.ReasoningTokenCount
            };
}
