using CrystalCode.Storage.Sessions.Entities;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions.Models;

/// <summary>Transcript rows of a session and of its child sessions.</summary>
internal static class TranscriptModel
{
    internal const string UpgradeContentParts = """
        CREATE TABLE "TranscriptContentParts" (
            "SessionId" TEXT NOT NULL,
            "ChildId" TEXT NOT NULL,
            "Stream" INTEGER NOT NULL,
            "ItemPosition" INTEGER NOT NULL,
            "Position" INTEGER NOT NULL,
            "Text" TEXT NULL,
            "AttachmentKind" TEXT NULL,
            "AttachmentNumber" INTEGER NULL,
            CONSTRAINT "PK_TranscriptContentParts" PRIMARY KEY
                ("SessionId", "ChildId", "Stream", "ItemPosition", "Position"),
            CONSTRAINT "FK_TranscriptContentParts_TranscriptItems"
                FOREIGN KEY ("SessionId", "ChildId", "Stream", "ItemPosition")
                REFERENCES "TranscriptItems" ("SessionId", "ChildId", "Stream", "Position") ON DELETE CASCADE
        );
        """;

    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<TranscriptItemEntity>(entity =>
        {
            entity.ToTable("TranscriptItems");
            entity.HasKey(item => new { item.SessionId, item.ChildId, item.Stream, item.Position });
            entity.OwnedBySession();
            entity.HasMany(item => item.Content)
                .WithOne()
                .HasForeignKey(part => new { part.SessionId, part.ChildId, part.Stream, part.ItemPosition })
                .HasPrincipalKey(item => new { item.SessionId, item.ChildId, item.Stream, item.Position })
                .OnDelete(DeleteBehavior.Cascade);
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

        builder.Entity<TranscriptContentPartEntity>(entity =>
        {
            entity.ToTable("TranscriptContentParts");
            entity.HasKey(part => new { part.SessionId, part.ChildId, part.Stream, part.ItemPosition, part.Position });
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
