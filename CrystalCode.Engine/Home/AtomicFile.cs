using System.Text;

namespace CrystalCode.Engine.Home;

/// <summary>
/// Replaces a file so a crash or power loss leaves either the previous
/// contents or the new contents, never a truncated file. The bytes go to a
/// uniquely named sibling, are flushed to the device, and then replace the
/// target in one rename. A leftover temporary file starts with a dot and
/// ends in <c>.tmp</c>, so readers that enumerate <c>*.json</c> skip it.
/// </summary>
internal static class AtomicFile
{
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <param name="path">File to replace.</param>
    /// <param name="text">UTF-8 contents without a byte order mark.</param>
    /// <param name="ownerOnly">Create the file readable and writable by the owner only.</param>
    /// <param name="followLink">
    /// Write at the final target when <paramref name="path"/> is a symbolic
    /// link, as an operator-managed dotfile expects. Otherwise the link itself
    /// is replaced, so a link planted in a host-owned directory cannot
    /// redirect the write.
    /// </param>
    public static bool WriteText(string path, string text, bool ownerOnly, bool followLink = false, bool overwrite = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Write(path, Utf8.GetBytes(text), ownerOnly, followLink, overwrite);
    }

    public static string ReadText(string path, bool followLink = false, bool strictUtf8 = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var target = ResolveTarget(path, followLink);
        using var stream = new FileStream(
            target,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(
            stream,
            strictUtf8 ? StrictUtf8 : Utf8,
            detectEncodingFromByteOrderMarks: !strictUtf8);
        var text = reader.ReadToEnd();
        return strictUtf8 && text.StartsWith('\uFEFF') ? text[1..] : text;
    }

    public static void UpdateText(
        string path,
        Func<string?, string?> update,
        bool ownerOnly,
        bool followLink = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        var target = ResolveTarget(path, followLink);
        using var held = ConfigurationFileLock.Acquire(target, cancellationToken);
        var current = File.Exists(target) ? ReadText(target) : null;
        var next = update(current);
        if (string.Equals(next, current, StringComparison.Ordinal))
        {
            return;
        }

        if (next is null)
        {
            File.Delete(target);
            return;
        }

        WriteText(target, next, ownerOnly);
    }

    public static async Task UpdateTextAsync(
        string path,
        Func<string?, string?> update,
        bool ownerOnly,
        bool followLink = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        var fullPath = Path.GetFullPath(path);
        var target = followLink ? FinalTarget(fullPath) : fullPath;
        using var held = await ConfigurationFileLock.AcquireAsync(target, cancellationToken);
        var current = File.Exists(target) ? ReadText(target) : null;
        cancellationToken.ThrowIfCancellationRequested();
        var next = update(current);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.Equals(next, current, StringComparison.Ordinal))
        {
            return;
        }

        if (next is null)
        {
            File.Delete(target);
            return;
        }

        WriteText(target, next, ownerOnly);
    }

    public static bool Write(string path, ReadOnlySpan<byte> data, bool ownerOnly, bool followLink = false, bool overwrite = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var target = ResolveTarget(path, followLink);
        var directory = Path.GetDirectoryName(target)
            ?? throw new ArgumentException("The path has no parent directory.", nameof(path));
        var temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None
        };
        if (!OperatingSystem.IsWindows())
        {
            // Set at creation so owner-only contents are never readable by
            // others between write and rename, and a replaced file keeps the
            // mode the operator gave it.
            if (ownerOnly)
            {
                options.UnixCreateMode = OwnerReadWrite;
            }
            else if (IsRegularFile(target))
            {
                options.UnixCreateMode = File.GetUnixFileMode(target);
            }
        }

        try
        {
            using (var stream = new FileStream(temporaryPath, options))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                MoveIntoPlace(temporaryPath, target, overwrite);
                return true;
            }
            catch (IOException) when (!overwrite && (File.Exists(target) || new FileInfo(target).LinkTarget is not null))
            {
                return false;
            }
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static void MoveIntoPlace(string temporaryPath, string target, bool overwrite)
    {
        const int maximumAttempts = 20;
        const int retryDelayMilliseconds = 10;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temporaryPath, target, overwrite);
                return;
            }
            catch (IOException) when (overwrite && attempt < maximumAttempts)
            {
                Thread.Sleep(retryDelayMilliseconds);
            }
        }
    }

    private static string FinalTarget(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is null)
        {
            return path;
        }

        return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
    }

    internal static string ResolveTarget(string path, bool followLink = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        return followLink ? FinalTarget(fullPath) : fullPath;
    }

    private static bool IsRegularFile(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && info.LinkTarget is null;
    }
}
