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

    private static readonly Lock CreationGate = new();

    public static void EnsureExists(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("The path has no parent directory.", nameof(path));
        Directory.CreateDirectory(directory);

        // On Unix, closing a descriptor can release SQLite's locks on the same
        // inode in this process. Wait for the creator to close it even if it exists.
        lock (CreationGate)
        {
            PrepareFile(fullPath);
        }
    }

    internal static bool IsAvailableForRead(string fullPath)
    {
        lock (CreationGate)
        {
            return File.Exists(fullPath) && new FileInfo(fullPath).LinkTarget is null;
        }
    }

    private static void PrepareFile(string fullPath)
    {
        RejectLink(fullPath);
        if (!File.Exists(fullPath))
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.ReadWrite | FileShare.Delete
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = OwnerReadWrite;
            }

            try
            {
                using var stream = new FileStream(fullPath, options);
            }
            catch (IOException) when (File.Exists(fullPath))
            {
                // Another opener created it. SQLite owns all regular opens of the database.
                RejectLink(fullPath);
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(fullPath, OwnerReadWrite);
        }
    }

    private static void RejectLink(string path)
    {
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new IOException("The SQLite database path cannot be a symbolic link.");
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
