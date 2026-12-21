using Microsoft.Data.Sqlite;
using Xunit;

using CrystalCode.Storage.Sessions;

namespace CrystalCode.Engine.Tests.Home;

public sealed class SessionSchemaTests
{
    [Fact]
    public void Open_RejectsUnversionedDatabaseWithExistingObjects()
    {
        using var home = new TemporaryHome();
        var database = CreateDatabase(home);
        Execute(database, "CREATE TABLE Other (Id INTEGER); INSERT INTO Other VALUES (42);");

        Assert.Throws<InvalidDataException>(() => database.ListIds());

        Assert.Equal(0L, Execute(database, "PRAGMA user_version;"));
        Assert.Equal("delete", Execute(database, "PRAGMA journal_mode;"));
        Assert.Equal(42L, Execute(database, "SELECT Id FROM Other;"));
        Assert.Equal(1L, Execute(database, "SELECT COUNT(*) FROM sqlite_schema;"));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(SessionDatabase.SchemaVersion + 1)]
    public void Open_RejectsUnsupportedVersionBeforeChangingJournalMode(int version)
    {
        using var home = new TemporaryHome();
        var database = CreateDatabase(home);
        Execute(database, $"PRAGMA user_version = {version};");

        Assert.Throws<InvalidDataException>(() => database.ListIds());

        Assert.Equal((long)version, Execute(database, "PRAGMA user_version;"));
        Assert.Equal("delete", Execute(database, "PRAGMA journal_mode;"));
    }

    [Fact]
    public void Open_RechecksTheFileAfterDeletionAndReplacement()
    {
        using var home = new TemporaryHome();
        var database = CreateDatabase(home);
        Assert.Empty(database.ListIds());

        File.Delete(database.FilePath);
        Assert.Empty(database.ListIds());
        Assert.Equal((long)SessionDatabase.SchemaVersion, Execute(database, "PRAGMA user_version;"));
        Assert.Equal("wal", Execute(database, "PRAGMA journal_mode;"));

        File.Delete(database.FilePath);
        Execute(database, $"PRAGMA user_version = {SessionDatabase.SchemaVersion + 1};");
        Assert.Throws<InvalidDataException>(() => database.ListIds());
    }

    [Fact]
    public async Task Open_ConcurrentFirstUsersShareOneSchema()
    {
        using var home = new TemporaryHome();
        var database = CreateDatabase(home);
        var readers = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => new SessionDatabase(database.FilePath).ListIds()));

        var results = await Task.WhenAll(readers);

        Assert.All(results, ids => Assert.Empty(ids));
        Assert.Equal((long)SessionDatabase.SchemaVersion, Execute(database, "PRAGMA user_version;"));
    }

    [Fact]
    public void Open_RollsBackEarlierStepsWhenTheLastUpgradeFails()
    {
        using var home = new TemporaryHome();
        var database = CreateDatabase(home);
        Assert.Empty(database.ListIds());
        // Leave Activities in place to force the final CREATE TABLE to fail.
        Execute(database, """
            DROP TABLE SessionMetrics;
            ALTER TABLE Sessions DROP COLUMN Source;
            ALTER TABLE Sessions DROP COLUMN Category;
            PRAGMA user_version = 5;
            """);

        Assert.Throws<SqliteException>(() => database.ListIds());

        Assert.Equal(5L, Execute(database, "PRAGMA user_version;"));
        Assert.Equal(0L, Execute(database,
            "SELECT COUNT(*) FROM pragma_table_info('Sessions') WHERE name IN ('Source', 'Category');"));
    }

    private static SessionDatabase CreateDatabase(TemporaryHome home)
    {
        home.Home.EnsureCreated();
        return new SessionDatabase(Path.Combine(home.Root, "sessions.db"));
    }

    private static object? Execute(SessionDatabase database, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={database.FilePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
