using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CrystalCode.Storage.Files;

internal static class RemoteFileSchema
{
    public static async Task EnsureAsync(RemoteFileDbContext db, CancellationToken cancellationToken)
    {
        var createScript = db.Database.GenerateCreateScript();
        // Ask SQLite how it stores the current EF schema, including its normalization of DDL.
        await using var template = new SqliteConnection("Data Source=:memory:");
        await template.OpenAsync(cancellationToken).ConfigureAwait(false);
        using (var create = template.CreateCommand())
        {
            create.CommandText = createScript;
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var expected = await ReadAsync(template, null, cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        var actual = await ReadAsync(connection, (SqliteTransaction)transaction.GetDbTransaction(), cancellationToken)
            .ConfigureAwait(false);
        foreach (var (name, definition) in actual)
        {
            if (!expected.TryGetValue(name, out var desired) || definition.Type != desired.Type)
            {
                throw new InvalidDataException("The remote file cache contains an unrecognized database object.");
            }
        }

        if (actual.Count != expected.Count || actual.Any(item => item.Value != expected[item.Key]))
        {
            // Both tables belong solely to this disposable cache.
            await db.Database.ExecuteSqlRawAsync(
                """
                DROP TABLE IF EXISTS RemoteFileUploadLeases;
                DROP TABLE IF EXISTS RemoteFileReferences;
                """, cancellationToken).ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync(createScript, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Dictionary<string, (string Type, string Sql)>> ReadAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name, type, sql FROM sqlite_schema WHERE substr(name, 1, 7) <> 'sqlite_';";
        var definitions = new Dictionary<string, (string Type, string Sql)>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var type = reader.GetString(1);
            var sql = reader.GetString(2).ReplaceLineEndings("\n");
            if (!definitions.TryAdd(reader.GetString(0), (type, sql)))
            {
                throw new InvalidDataException("The remote file cache contains duplicate database object names.");
            }
        }

        return definitions;
    }
}
