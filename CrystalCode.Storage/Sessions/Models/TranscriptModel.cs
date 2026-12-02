using CrystalCode.Storage.Sessions.Entities;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions.Models;

/// <summary>Transcript rows of a session and of its child sessions.</summary>
internal static class TranscriptModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<TranscriptItemEntity>(entity =>
        {
            entity.ToTable("TranscriptItems");
            entity.HasKey(item => new { item.SessionId, item.ChildId, item.Stream, item.Position });
            entity.OwnedBySession();
            entity.HasMany(item => item.Segments)
                .WithOne()
                .HasForeignKey(segment => new { segment.SessionId, segment.ChildId, segment.Stream, segment.ItemPosition })
                .HasPrincipalKey(item => new { item.SessionId, item.ChildId, item.Stream, item.Position })
                .OnDelete(DeleteBehavior.Cascade);

            // Serves the tool statistics: tool names are counted from the archive only.
            entity.HasIndex(item => new { item.SessionId, item.Name })
                .HasDatabaseName("IX_TranscriptItems_ArchiveToolCalls")
                .HasFilter("\"Kind\" = 'tool_call' AND \"Stream\" = 1");
        });

        builder.Entity<ReasoningSegmentEntity>(entity =>
        {
            entity.ToTable("ReasoningSegments");
            entity.HasKey(segment => new
            {
                segment.SessionId, segment.ChildId, segment.Stream, segment.ItemPosition, segment.Position
            });
        });
    }
}
