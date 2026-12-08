using Crystal.Chat;

using CrystalCode.Engine.Home;
using CrystalCode.Engine.Tools.Todos;

namespace CrystalCode.Engine.Sessions.Exports;

internal sealed record SessionExportData(
    SessionExportMetadata Metadata,
    IReadOnlyList<ChatItem> Archive,
    IReadOnlyList<TodoItem> Todos,
    string? SystemText,
    Func<SessionDocument> CreateDocument);
