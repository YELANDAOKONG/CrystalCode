using CrystalCode.Storage.Sessions.Entities;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions.Models;

/// <summary>Prompt cache totals and the dated per-request samples.</summary>
internal static class CacheUsageModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<CacheTotalsEntity>(entity =>
        {
            entity.ToTable("CacheTotals");
            entity.HasKey(totals => totals.SessionId);
            entity.OwnedBySession();
        });

        builder.Entity<CacheWriteEntity>(entity =>
        {
            entity.ToTable("CacheWrites");
            entity.HasKey(write => new { write.SessionId, write.Position });
            entity.OwnedBySession();
        });

        builder.Entity<CacheSampleEntity>(entity =>
        {
            entity.ToTable("CacheSamples");
            entity.HasKey(sample => new { sample.SessionId, sample.Position });
            entity.OwnedBySession();
            entity.HasMany(sample => sample.Writes)
                .WithOne()
                .HasForeignKey(write => new { write.SessionId, write.SamplePosition })
                .HasPrincipalKey(sample => new { sample.SessionId, sample.Position })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(sample => sample.StartedUtc)
                .HasDatabaseName("IX_CacheSamples_StartedUtc");
        });

        builder.Entity<CacheSampleWriteEntity>(entity =>
        {
            entity.ToTable("CacheSampleWrites");
            entity.HasKey(write => new { write.SessionId, write.SamplePosition, write.Position });
        });
    }
}
