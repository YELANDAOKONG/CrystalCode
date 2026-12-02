using CrystalCode.Storage.Sessions.Entities;
using CrystalCode.Storage.Sessions.Interfaces;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CrystalCode.Storage.Sessions.Models;

internal static class SessionOwnedExtensions
{
    /// <summary>Ties the rows to their session so that deleting the session deletes them.</summary>
    public static EntityTypeBuilder<T> OwnedBySession<T>(this EntityTypeBuilder<T> builder)
        where T : class, ISessionOwned
    {
        builder
            .HasOne<SessionEntity>()
            .WithMany()
            .HasForeignKey(nameof(ISessionOwned.SessionId))
            .OnDelete(DeleteBehavior.Cascade);
        return builder;
    }
}
