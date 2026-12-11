using CrystalCode.Storage.Sessions.Entities;

namespace CrystalCode.Storage.Sessions;

/// <summary>
/// One child session as it is stored. Row keys are filled by the database on
/// save and ignored on input.
/// </summary>
public sealed class StoredChild
{
    public required ChildSessionEntity Header { get; init; }

    public IReadOnlyList<ChildToolEntity> Tools { get; init; } = [];

    public IReadOnlyList<ChildNoteEntity> Notes { get; init; } = [];

    public IReadOnlyList<TranscriptItemEntity> Items { get; init; } = [];

    public IReadOnlyList<TranscriptItemEntity> Archive { get; init; } = [];

    public IReadOnlyList<TodoEntity> Todos { get; init; } = [];

    public IReadOnlyList<AttachmentEntity> Attachments { get; init; } = [];
}
