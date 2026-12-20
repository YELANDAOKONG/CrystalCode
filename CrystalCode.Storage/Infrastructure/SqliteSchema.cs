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
    /// <param name="context">A context without an active transaction.</param>
    /// <param name="version">The schema version this build writes.</param>
    /// <param name="upgrades">Upgrade SQL keyed by its source schema version.</param>
    public static void Ensure(DbContext context, int version, IReadOnlyDictionary<long, string> upgrades)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        context.Database.OpenConnection();
        try
        {
            if (ReadVersion(connection, null) == version &&
                Scalar(connection, "PRAGMA journal_mode;") is "wal")
            {
                return;
            }

            // Check one consistent snapshot before changing the persistent journal mode.
            using (var snapshot = connection.BeginTransaction(deferred: true))
            {
                Validate(connection, snapshot, version, upgrades);
                snapshot.Commit();
            }

            Execute(connection, "PRAGMA journal_mode = WAL;");

            // Another opener may have finished the upgrade while we waited for the write lock.
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = Validate(connection, transaction, version, upgrades);
            if (current == 0)
            {
                Execute(connection, context.Database.GenerateCreateScript(), transaction);
            }
            else
            {
                for (var source = current; source < version; source++)
                {
                    Execute(connection, upgrades[source], transaction);
                }
            }

            if (current != version)
            {
                Execute(connection, $"PRAGMA user_version = {version};", transaction);
            }

            transaction.Commit();
        }
        finally
        {
            context.Database.CloseConnection();
        }
    }

    private static long Validate(
        SqliteConnection connection, SqliteTransaction transaction, int version, IReadOnlyDictionary<long, string> upgrades)
    {
        var current = ReadVersion(connection, transaction);
        if (current == 0)
        {
            if (Scalar(connection, "SELECT 1 FROM sqlite_schema LIMIT 1;", transaction) is not null)
            {
                throw new InvalidDataException("Cannot initialize a nonempty database without a schema version.");
            }

            return current;
        }

        var target = current;
        while (target < version && upgrades.ContainsKey(target))
        {
            target++;
        }

        if (target != version)
        {
            throw new InvalidDataException(
                $"Database schema version {current} is not supported. This build uses version {version}.");
        }

        return current;
    }

    private static long ReadVersion(SqliteConnection connection, SqliteTransaction? transaction) =>
        (long)Scalar(connection, "PRAGMA user_version;", transaction)!;

    private static object? Scalar(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
