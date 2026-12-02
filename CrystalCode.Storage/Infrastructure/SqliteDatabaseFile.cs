using Microsoft.Data.Sqlite;

namespace CrystalCode.Storage.Infrastructure;

/// <summary>
/// Creates a database file readable by its owner only and builds its
/// connection string. SQLite gives the write-ahead log and shared-memory
/// files the mode of the database file, so creating it first covers them.
/// </summary>
public static class SqliteDatabaseFile
{
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static void EnsureExists(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new ArgumentException("The path has no parent directory.", nameof(path));
        Directory.CreateDirectory(directory);
        var fullPath = Path.GetFullPath(path);
        if (new FileInfo(fullPath).LinkTarget is not null)
        {
            throw new IOException("The SQLite database path cannot be a symbolic link.");
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate,
            Access = FileAccess.ReadWrite,
            Share = FileShare.ReadWrite | FileShare.Delete
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerReadWrite;
        }

        using var stream = new FileStream(fullPath, options);

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(fullPath, OwnerReadWrite);
        }
    }

    /// <summary>
    /// Pooling is off so that no handle outlives the operation that opened it.
    /// A pooled handle would keep the file open after the last user is done.
    /// </summary>
    public static string ConnectionString(string path) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = SqlitePragmaInterceptor.BusyTimeoutMilliseconds / 1000
        }.ToString();
}
