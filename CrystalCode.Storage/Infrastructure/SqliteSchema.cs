using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Infrastructure;

/// <summary>
/// Creates a database from the model, or confirms that an existing one was
/// created by a supported schema version. Additive upgrades run
/// under the same lock as first creation.
/// </summary>
public static class SqliteSchema
{
    /// <param name="context">A context whose connection is closed.</param>
    /// <param name="version">The schema version this build writes.</param>
    /// <param name="upgrades">Upgrade SQL keyed by its source schema version.</param>
    public static void Ensure(DbContext context, int version, IReadOnlyDictionary<long, string> upgrades)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        connection.Open();
        try
        {
            // The log mode is stored in the file and cannot change inside a transaction.
            Execute(connection, "PRAGMA journal_mode = WAL;");

            // The write lock makes two processes that start together agree: the
            // second waits, then finds the schema the first one created.
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadVersion(connection, transaction);
            if (current == 0)
            {
                Execute(connection, context.Database.GenerateCreateScript(), transaction);
                Execute(connection, $"PRAGMA user_version = {version};", transaction);
            }
            else if (current != version)
            {
                var upgraded = current;
                while (upgraded < version && upgrades.TryGetValue(upgraded, out var sql))
                {
                    Execute(connection, sql, transaction);
                    upgraded++;
                }

                if (upgraded != version)
                {
                    throw new InvalidDataException(
                        $"Database schema version {current} is not supported. This build uses version {version}.");
                }

                Execute(connection, $"PRAGMA user_version = {version};", transaction);
            }

            transaction.Commit();
        }
        finally
        {
            connection.Close();
        }
    }

    private static long ReadVersion(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        return (long)command.ExecuteScalar()!;
    }

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
