using CrystalCode.Storage.Infrastructure;
using CrystalCode.Storage.Sessions.Entities;
using CrystalCode.Storage.Sessions.Models;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions;

/// <summary>
/// The saved-session model. Tables and columns are named in PascalCase after
/// the entity types and their properties.
/// </summary>
internal sealed class SessionDbContext : DbContext
{
    public SessionDbContext(DbContextOptions<SessionDbContext> options)
        : base(options)
    {
    }

    public DbSet<SessionEntity> Sessions => Set<SessionEntity>();

    public DbSet<ActivitySample> Activities => Set<ActivitySample>();

    public DbSet<SessionMetricsEntity> SessionMetrics => Set<SessionMetricsEntity>();

    public DbSet<ReasoningTotalsEntity> ReasoningTotals => Set<ReasoningTotalsEntity>();

    public DbSet<AccessRuleEntity> AccessRules => Set<AccessRuleEntity>();

    public DbSet<DisabledToolEntity> DisabledTools => Set<DisabledToolEntity>();

    public DbSet<TranscriptItemEntity> TranscriptItems => Set<TranscriptItemEntity>();

    public DbSet<ReasoningSegmentEntity> ReasoningSegments => Set<ReasoningSegmentEntity>();

    public DbSet<AttachmentEntity> Attachments => Set<AttachmentEntity>();

    public DbSet<TodoEntity> Todos => Set<TodoEntity>();

    public DbSet<ChildSessionEntity> ChildSessions => Set<ChildSessionEntity>();

    public DbSet<ChildToolEntity> ChildTools => Set<ChildToolEntity>();

    public DbSet<ChildNoteEntity> ChildNotes => Set<ChildNoteEntity>();

    public DbSet<CacheTotalsEntity> CacheTotals => Set<CacheTotalsEntity>();

    public DbSet<CacheWriteEntity> CacheWrites => Set<CacheWriteEntity>();

    public DbSet<CacheSampleEntity> CacheSamples => Set<CacheSampleEntity>();

    public DbSet<CacheSampleWriteEntity> CacheSampleWrites => Set<CacheSampleWriteEntity>();

    public DbSet<PursuitEntity> Pursuits => Set<PursuitEntity>();

    public DbSet<PursueCheckEntity> PursueChecks => Set<PursueCheckEntity>();

    public DbSet<PursueEvidenceEntity> PursueEvidence => Set<PursueEvidenceEntity>();

    public DbSet<PursueWaitEntity> PursueWaits => Set<PursueWaitEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        SessionModel.Configure(modelBuilder);
        TranscriptModel.Configure(modelBuilder);
        ChildSessionModel.Configure(modelBuilder);
        CacheUsageModel.Configure(modelBuilder);
        PursueModel.Configure(modelBuilder);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
}
