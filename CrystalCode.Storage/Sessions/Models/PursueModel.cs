using CrystalCode.Storage.Sessions.Entities;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions.Models;

/// <summary>The pursued objective and its checker history.</summary>
internal static class PursueModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<PursuitEntity>(entity =>
        {
            entity.ToTable("Pursuits");
            entity.HasKey(pursuit => pursuit.SessionId);
            entity.OwnedBySession();
        });

        builder.Entity<PursueCheckEntity>(entity =>
        {
            entity.ToTable("PursueChecks");
            entity.HasKey(check => new { check.SessionId, check.Position });
            entity.OwnedBySession();
            entity.HasMany(check => check.Evidence)
                .WithOne()
                .HasForeignKey(evidence => new { evidence.SessionId, evidence.CheckPosition })
                .HasPrincipalKey(check => new { check.SessionId, check.Position })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(check => check.Waits)
                .WithOne()
                .HasForeignKey(wait => new { wait.SessionId, wait.CheckPosition })
                .HasPrincipalKey(check => new { check.SessionId, check.Position })
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PursueEvidenceEntity>(entity =>
        {
            entity.ToTable("PursueEvidence");
            entity.HasKey(evidence => new { evidence.SessionId, evidence.CheckPosition, evidence.Position });
        });

        builder.Entity<PursueWaitEntity>(entity =>
        {
            entity.ToTable("PursueWaits");
            entity.HasKey(wait => new { wait.SessionId, wait.CheckPosition, wait.Position });
        });
    }
}
