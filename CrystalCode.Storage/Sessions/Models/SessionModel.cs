using CrystalCode.Storage.Sessions.Entities;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions.Models;

/// <summary>The session header and the small ordered lists saved with it.</summary>
internal static class SessionModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<SessionEntity>(entity =>
        {
            entity.ToTable("Sessions");
            entity.HasKey(session => session.Id);
            entity.HasIndex(session => new { session.Workspace, session.UpdatedUtc })
                .HasDatabaseName("IX_Sessions_Workspace_UpdatedUtc");
            entity.HasIndex(session => session.UpdatedUtc)
                .HasDatabaseName("IX_Sessions_UpdatedUtc");
        });

        builder.Entity<AccessRuleEntity>(entity =>
        {
            entity.ToTable("AccessRules");
            entity.HasKey(rule => new { rule.SessionId, rule.Position });
            entity.OwnedBySession();
        });

        builder.Entity<DisabledToolEntity>(entity =>
        {
            entity.ToTable("DisabledTools");
            entity.HasKey(tool => new { tool.SessionId, tool.Scope, tool.Position });
            entity.OwnedBySession();
        });

        builder.Entity<ImageEntity>(entity =>
        {
            entity.ToTable("Images");
            entity.HasKey(image => new { image.SessionId, image.ChildId, image.Position });
            entity.OwnedBySession();
        });

        builder.Entity<TodoEntity>(entity =>
        {
            entity.ToTable("Todos");
            entity.HasKey(todo => new { todo.SessionId, todo.ChildId, todo.Position });
            entity.OwnedBySession();
        });
    }
}
