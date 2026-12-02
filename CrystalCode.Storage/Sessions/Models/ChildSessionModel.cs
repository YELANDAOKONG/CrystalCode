using CrystalCode.Storage.Sessions.Entities;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions.Models;

/// <summary>Child Agent sessions embedded in their parent.</summary>
internal static class ChildSessionModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<ChildSessionEntity>(entity =>
        {
            entity.ToTable("ChildSessions");
            entity.HasKey(child => new { child.SessionId, child.ChildId });
            entity.OwnedBySession();
        });

        builder.Entity<ChildToolEntity>(entity =>
        {
            entity.ToTable("ChildTools");
            entity.HasKey(tool => new { tool.SessionId, tool.ChildId, tool.Position });
            entity.OwnedBySession();
        });

        builder.Entity<ChildNoteEntity>(entity =>
        {
            entity.ToTable("ChildNotes");
            entity.HasKey(note => new { note.SessionId, note.ChildId, note.Position });
            entity.OwnedBySession();
        });
    }
}
