using Microsoft.EntityFrameworkCore;

using CrystalCode.Storage.Files.Entities;

namespace CrystalCode.Storage.Files;

internal sealed class RemoteFileDbContext(DbContextOptions<RemoteFileDbContext> options) : DbContext(options)
{
    public const int MaximumHandleBytes = 64 * 1024;

    public DbSet<RemoteFileReferenceEntity> RemoteFileReferences => Set<RemoteFileReferenceEntity>();

    public DbSet<RemoteFileUploadLeaseEntity> RemoteFileUploadLeases => Set<RemoteFileUploadLeaseEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var references = modelBuilder.Entity<RemoteFileReferenceEntity>();
        references.HasKey(row => row.LookupKey);
        references.Property(row => row.LookupKey).ValueGeneratedNever();
        references.Property(row => row.ContentHashAlgorithm).HasConversion<int>();
        references.Property(row => row.EntryToken).HasConversion<byte[]>();
        references.HasIndex(row => row.ReuseUntilUtc);
        references.ToTable(nameof(RemoteFileReferences), table =>
        {
            table.HasCheckConstraint("CK_Reference_LookupKey", "length(LookupKey) = 32");
            table.HasCheckConstraint("CK_Reference_ContentHash", RemoteFileHashLengths.CheckConstraint);
            table.HasCheckConstraint("CK_Reference_ContentBytes", "ContentBytes > 0");
            table.HasCheckConstraint("CK_Reference_UploadProfile", "length(UploadProfile) = 32");
            table.HasCheckConstraint("CK_Reference_Handle", FormattableString.Invariant(
                $"length(Handle) BETWEEN 1 AND {MaximumHandleBytes}"));
            table.HasCheckConstraint("CK_Reference_EntryToken", "length(EntryToken) = 16");
            table.HasCheckConstraint("CK_Reference_ReuseUntil", "ReuseUntilUtc > RecordedUtc");
            table.HasCheckConstraint(
                "CK_Reference_RemoteExpiration", "RemoteExpiresUtc IS NULL OR ReuseUntilUtc <= RemoteExpiresUtc");
        });

        var leases = modelBuilder.Entity<RemoteFileUploadLeaseEntity>();
        leases.HasKey(row => row.LookupKey);
        leases.Property(row => row.LookupKey).ValueGeneratedNever();
        leases.Property(row => row.Token).HasConversion<byte[]>();
        leases.ToTable(nameof(RemoteFileUploadLeases), table =>
        {
            table.HasCheckConstraint("CK_Lease_LookupKey", "length(LookupKey) = 32");
            table.HasCheckConstraint("CK_Lease_Token", "length(Token) = 16");
        });
    }
}
