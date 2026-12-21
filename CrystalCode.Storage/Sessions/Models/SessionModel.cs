using CrystalCode.Storage.Sessions.Entities;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions.Models;

/// <summary>The session header and the small ordered lists saved with it.</summary>
internal static class SessionModel
{
    internal const string UpgradeActivities = """
        CREATE TABLE "Activities" (
            "SessionId" TEXT NOT NULL, "Position" INTEGER NOT NULL,
            "Hash" INTEGER NOT NULL, "Kind" TEXT NOT NULL, "StartedUtc" INTEGER NOT NULL,
            "Thinking" TEXT NULL, "Tier" TEXT NULL, "Speed" TEXT NULL,
            "TurnId" TEXT NULL, "ChildId" TEXT NULL, "Scope" TEXT NULL,
            "Provider" TEXT NULL, "Model" TEXT NULL, "Purpose" TEXT NULL,
            "Name" TEXT NULL, "Outcome" TEXT NULL, "DurationTicks" INTEGER NULL,
            "FirstTokenTicks" INTEGER NULL, "InputTokens" INTEGER NULL,
            "OutputTokens" INTEGER NULL, "ReasoningTokens" INTEGER NULL,
            "HttpAttempts" INTEGER NULL, "Retries" INTEGER NULL,
            "BeforeTokens" INTEGER NULL, "AfterTokens" INTEGER NULL,
            PRIMARY KEY ("SessionId", "Position"),
            FOREIGN KEY ("SessionId") REFERENCES "Sessions" ("Id") ON DELETE CASCADE
        );
        CREATE INDEX "IX_Activities_StartedUtc" ON "Activities" ("StartedUtc");
        """;

    internal const string UpgradeMetrics = """
        CREATE TABLE "SessionMetrics" (
            "SessionId" TEXT NOT NULL CONSTRAINT "PK_SessionMetrics" PRIMARY KEY,
            "FirstTokenTicks" INTEGER NULL,
            "RequestTicks" INTEGER NULL,
            "OutputTokens" INTEGER NULL,
            "TimedOutputTokens" INTEGER NOT NULL,
            "TimedRequestTicks" INTEGER NOT NULL,
            "Retries" INTEGER NOT NULL,
            "Compactions" INTEGER NOT NULL,
            "LastCompactionUtc" INTEGER NULL,
            "LastCompactionTicks" INTEGER NULL,
            "Succeeded" INTEGER NOT NULL,
            "Failed" INTEGER NOT NULL,
            "Rejected" INTEGER NOT NULL,
            CONSTRAINT "FK_SessionMetrics_Sessions_SessionId"
                FOREIGN KEY ("SessionId") REFERENCES "Sessions" ("Id") ON DELETE CASCADE
        );
        """;

    internal const string UpgradeClassification = """
        ALTER TABLE "Sessions" ADD COLUMN "Source" TEXT NULL;
        ALTER TABLE "Sessions" ADD COLUMN "Category" TEXT NULL;
        """;

    internal const string UpgradeReasoningTotals = """
        CREATE TABLE "ReasoningTotals" (
            "SessionId" TEXT NOT NULL CONSTRAINT "PK_ReasoningTotals" PRIMARY KEY,
            "ReportedTokens" INTEGER NULL,
            CONSTRAINT "FK_ReasoningTotals_Sessions_SessionId"
                FOREIGN KEY ("SessionId") REFERENCES "Sessions" ("Id") ON DELETE CASCADE
        );
        """;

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

        builder.Entity<ActivitySample>(entity =>
        {
            entity.ToTable("Activities");
            entity.HasKey(row => new { row.SessionId, row.Position });
            entity.OwnedBySession();
            entity.HasIndex(row => row.StartedUtc);
        });

        builder.Entity<SessionMetricsEntity>(entity =>
        {
            entity.ToTable("SessionMetrics");
            entity.HasKey(row => row.SessionId);
            entity.OwnedBySession();
        });

        builder.Entity<ReasoningTotalsEntity>(entity =>
        {
            entity.ToTable("ReasoningTotals");
            entity.HasKey(total => total.SessionId);
            entity.OwnedBySession();
        });

        builder.Entity<DisabledToolEntity>(entity =>
        {
            entity.ToTable("DisabledTools");
            entity.HasKey(tool => new { tool.SessionId, tool.Scope, tool.Position });
            entity.OwnedBySession();
        });

        builder.Entity<AttachmentEntity>(entity =>
        {
            entity.ToTable("Attachments");
            entity.HasKey(attachment => new { attachment.SessionId, attachment.ChildId, attachment.Position });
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
