namespace CrystalCode.Engine.Home;

internal sealed class ConfigurationFileLock : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);
    private readonly FileStream _stream;

    private ConfigurationFileLock(FileStream stream)
    {
        _stream = stream;
    }

    public static ConfigurationFileLock Acquire(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var lockPath = fullPath + ".lock";
        var options = CreateOptions();
        var started = Environment.TickCount64;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new ConfigurationFileLock(new FileStream(lockPath, options));
            }
            catch (IOException) when (Environment.TickCount64 - started < Timeout.TotalMilliseconds)
            {
                cancellationToken.WaitHandle.WaitOne(RetryDelay);
            }
            catch (IOException exception)
            {
                throw new IOException("Timed out waiting for a configuration file update.", exception);
            }
        }
    }

    public static async Task<ConfigurationFileLock> AcquireAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var lockPath = fullPath + ".lock";
        var options = CreateOptions();
        var started = Environment.TickCount64;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new ConfigurationFileLock(new FileStream(lockPath, options));
            }
            catch (IOException) when (Environment.TickCount64 - started < Timeout.TotalMilliseconds)
            {
                await Task.Delay(RetryDelay, cancellationToken);
            }
            catch (IOException exception)
            {
                throw new IOException("Timed out waiting for a configuration file update.", exception);
            }
        }
    }

    public void Dispose() => _stream.Dispose();

    private static FileStreamOptions CreateOptions()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 1
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return options;
    }
}
