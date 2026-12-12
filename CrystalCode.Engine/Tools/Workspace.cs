namespace CrystalCode.Engine.Tools;

/// <summary>
/// Resolves tool paths from a workspace root. Reads and writes may leave the
/// root after approval. Credential paths stay forbidden. Path resolution and
/// fence checks follow symbolic links to their final target; enumeration
/// reports the directory entry path.
/// </summary>
public sealed class Workspace
{
    private const int MaximumSymlinkHops = 40;

    private static readonly HashSet<string> IgnoredDirectoryNames = new(
        StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".vs",
        "bin",
        "obj",
        "node_modules",
        "dist"
    };

    public Workspace(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Canonicalize(Path.GetFullPath(root));
        if (!Directory.Exists(Root))
        {
            throw new DirectoryNotFoundException(
                $"Workspace directory not found: {Root}");
        }
    }

    public string Root { get; private set; }

    internal DirectoryAccessPolicy Access { get; } = new();

    internal bool BypassAccessRestrictions { get; set; }

    /// <summary>
    /// Set by the session. Null in a bare workspace, so a tool built without a
    /// session never formats.
    /// </summary>
    internal Formatting.FileFormatter? Formatter { get; set; }

    /// <summary>Formats a file a tool just wrote. Does nothing without a formatter.</summary>
    internal ValueTask<Formatting.FormatOutcome> FormatAsync(string fullPath, CancellationToken cancellationToken) =>
        Formatter is null
            ? ValueTask.FromResult(Formatting.FormatOutcome.None)
            : Formatter.FormatAsync(fullPath, cancellationToken);

    internal bool IsAccessible(string fullPath) => Access.ModeFor(fullPath, Root) is not null;

    internal bool IsReadOnly(string fullPath) =>
        !BypassAccessRestrictions && Access.ModeFor(fullPath, Root) == "read";

    public bool TryResolve(string path, out string candidate, out string error)
    {
        candidate = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Directory cannot be empty.";
            return false;
        }

        var expanded = Expand(path.Trim());
        var combined = Path.IsPathRooted(expanded)
            ? expanded
            : Path.Combine(Root, expanded);
        try
        {
            candidate = Canonicalize(Path.GetFullPath(combined));
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException)
        {
            error = "Directory is not a valid path.";
            return false;
        }

        if (!Directory.Exists(candidate))
        {
            error = "Directory not found.";
            candidate = string.Empty;
            return false;
        }

        return true;
    }

    public void SetRoot(string canonicalRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalRoot);
        Root = canonicalRoot;
    }

    public bool TrySetRoot(string path, out string error)
    {
        if (!TryResolve(path, out var candidate, out error))
        {
            return false;
        }

        Root = candidate;
        return true;
    }

    public static string Expand(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path == "~")
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (path.StartsWith("~/", StringComparison.Ordinal)
            || path.StartsWith("~" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                path[2..]);
        }

        return path;
    }

    public bool IsIgnoredDirectoryName(string name) =>
        IgnoredDirectoryNames.Contains(name);

    public string ToRelative(string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        var relative = Path.GetRelativePath(Root, fullPath).Replace('\\', '/');
        return relative.Length == 0 ? "." : relative;
    }

    public bool TryResolveExistingFile(string path, out string fullPath, out string error) =>
        TryResolve(path, mustExistAsFile: true, allowOutside: false, out fullPath, out error);

    public bool TryResolveReadableFile(string path, out string fullPath, out string error) =>
        TryResolve(path, mustExistAsFile: true, allowOutside: true, out fullPath, out error);

    public bool TryResolveWritablePath(string path, out string fullPath, out string error) =>
        TryResolve(path, mustExistAsFile: false, allowOutside: false, out fullPath, out error);

    public bool TryResolveOutputPath(string path, out string fullPath, out string error) =>
        TryResolveWrite(path, mustExistAsFile: false, out fullPath, out error);

    public bool TryResolveEditableFile(string path, out string fullPath, out string error) =>
        TryResolveWrite(path, mustExistAsFile: true, out fullPath, out error);

    private bool TryResolveWrite(string path, bool mustExistAsFile, out string fullPath, out string error)
    {
        if (!TryResolve(path, mustExistAsFile, allowOutside: true, out fullPath, out error))
        {
            return false;
        }

        if (IsReadOnly(fullPath))
        {
            error = "Writing to a read-only session directory is not allowed. Change its access with /access.";
            fullPath = string.Empty;
            return false;
        }

        return true;
    }

    public bool TryResolveExistingLocation(
        string path,
        out string fullPath,
        out string error) =>
        TryResolveLocation(path, allowOutside: false, out fullPath, out error);

    public bool TryResolveReadableLocation(
        string path,
        out string fullPath,
        out string error) =>
        TryResolveLocation(path, allowOutside: true, out fullPath, out error);

    public bool TryGetFullPath(string path, out string fullPath, out string error) =>
        TryNormalize(path, allowOutside: true, out fullPath, out error);

    internal bool TryGetEntryPath(string path, out string fullPath, out string error) =>
        TryNormalize(path, allowOutside: true, out fullPath, out error, resolveLinks: false);

    public bool Contains(string fullPath) => IsInsideRoot(fullPath);

    public static bool IsCredentialPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var expanded = Expand(path).Replace('\\', '/').TrimEnd('/');
        var segments = expanded.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < segments.Length; index++)
        {
            if (segments[index].Equals(".ssh", StringComparison.OrdinalIgnoreCase)
                || segments[index].Equals(".gnupg", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (index + 1 < segments.Length
                && segments[index].Equals(".crystal", StringComparison.OrdinalIgnoreCase)
                && IsCredentialFileName(segments[index + 1]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCredentialFileName(string name) =>
        name.Equals("credentials.json", StringComparison.OrdinalIgnoreCase)
        || name.Equals("web-credentials.json", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("authentication-credentials.", StringComparison.OrdinalIgnoreCase);

    public IEnumerable<string> EnumerateFiles(string directoryFullPath) =>
        EnumerateFiles(directoryFullPath, CancellationToken.None);

    internal IEnumerable<string> EnumerateFiles(string directoryFullPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryFullPath);

        var start = Canonicalize(Path.GetFullPath(directoryFullPath));
        var fence = IsInsideRoot(start) ? Root : start;
        var pending = new Stack<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        pending.Push(start);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            if (!visited.Add(current) || !IsInside(current, fence))
            {
                continue;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch (Exception exception) when (IsSkippableIo(exception))
            {
                continue;
            }

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryAcceptEnumerated(file, fence, out var resolved))
                {
                    continue;
                }

                // Yield the directory entry, not the resolved target: two
                // entries that alias one file must stay distinct, and a search
                // rooted below the target still reports the path it found.
                if (IsCredentialPath(resolved))
                {
                    continue;
                }

                yield return file;
            }

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(current);
            }
            catch (Exception exception) when (IsSkippableIo(exception))
            {
                continue;
            }

            foreach (var child in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsIgnoredDirectoryName(Path.GetFileName(child)))
                {
                    continue;
                }

                if (!TryAcceptEnumerated(child, fence, out var resolved))
                {
                    continue;
                }

                pending.Push(resolved);
            }
        }
    }

    /// <summary>
    /// Enumerates entries for the tree tool: within each walked directory,
    /// subdirectories come before files, each group sorted by entry name.
    /// Fencing and symbolic-link handling match <see cref="EnumerateFiles"/>;
    /// on top of its rules, a directory is skipped when its entry name or
    /// its resolved name is an ignored directory name, when it resolves to a
    /// credential path, and when its resolved target was already walked. A
    /// directory link target is therefore reported once, under its resolved
    /// path.
    /// </summary>
    internal IEnumerable<TreeEntry> EnumerateTree(
        string directoryFullPath,
        int maximumDepth,
        bool includeFiles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryFullPath);
        if (maximumDepth < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumDepth),
                maximumDepth,
                "Depth must be positive.");
        }

        var start = Canonicalize(Path.GetFullPath(directoryFullPath));
        var fence = IsInsideRoot(start) ? Root : start;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        visited.Add(start);
        return WalkTree(start, fence, maximumDepth, includeFiles, visited, depth: 1);
    }

    private IEnumerable<TreeEntry> WalkTree(
        string directory,
        string fence,
        int maximumDepth,
        bool includeFiles,
        HashSet<string> visited,
        int depth)
    {
        List<string> children;
        try
        {
            children = [.. Directory.EnumerateDirectories(directory)];
        }
        catch (Exception exception) when (IsSkippableIo(exception))
        {
            children = [];
        }

        // Sorted, and directories before files, so the shape of the tree
        // stays visible when the caller stops early at its entry cap.
        children.Sort(StringComparer.Ordinal);
        foreach (var child in children)
        {
            if (IsIgnoredDirectoryName(Path.GetFileName(child)))
            {
                continue;
            }

            if (!TryAcceptEnumerated(child, fence, out var resolved))
            {
                continue;
            }

            if (IsIgnoredDirectoryName(Path.GetFileName(resolved))
                || IsCredentialPath(resolved)
                || !visited.Add(resolved))
            {
                continue;
            }

            yield return new TreeEntry(resolved, IsDirectory: true);
            if (depth < maximumDepth)
            {
                foreach (var entry in WalkTree(
                    resolved, fence, maximumDepth, includeFiles, visited, depth + 1))
                {
                    yield return entry;
                }
            }
        }

        if (!includeFiles)
        {
            yield break;
        }

        List<string> files;
        try
        {
            files = [.. Directory.EnumerateFiles(directory)];
        }
        catch (Exception exception) when (IsSkippableIo(exception))
        {
            files = [];
        }

        files.Sort(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (!TryAcceptEnumerated(file, fence, out var resolved))
            {
                continue;
            }

            if (IsCredentialPath(resolved))
            {
                continue;
            }

            yield return new TreeEntry(file, IsDirectory: false);
        }
    }

    public static bool LooksBinary(string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        using var stream = File.OpenRead(fullPath);
        var buffer = new byte[Math.Min(WorkspaceLimits.BinaryProbeBytes, stream.Length)];
        var read = stream.Read(buffer, 0, buffer.Length);
        for (var index = 0; index < read; index++)
        {
            if (buffer[index] == 0)
            {
                return true;
            }
        }

        return false;
    }

    public static string TruncatePreview(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= WorkspaceLimits.ConfirmPreviewCharacters)
        {
            return text;
        }

        return text[..WorkspaceLimits.ConfirmPreviewCharacters]
            + $"\n[truncated to {WorkspaceLimits.ConfirmPreviewCharacters} characters]";
    }

    private bool TryResolveLocation(string path, bool allowOutside, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;
        if (!TryNormalize(path, allowOutside, out var candidate, out error))
        {
            return false;
        }

        if (!File.Exists(candidate) && !Directory.Exists(candidate))
        {
            error = $"Path not found: {ToRelative(candidate)}";
            return false;
        }

        fullPath = candidate;
        return true;
    }

    private bool TryResolve(
        string path,
        bool mustExistAsFile,
        bool allowOutside,
        out string fullPath,
        out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;
        if (!TryNormalize(path, allowOutside, out var candidate, out error))
        {
            return false;
        }

        if (mustExistAsFile)
        {
            if (!TryRequireExistingFile(candidate, out error))
            {
                return false;
            }
        }
        else if (Directory.Exists(candidate))
        {
            error = $"Path is a directory: {ToRelative(candidate)}";
            return false;
        }

        fullPath = candidate;
        return true;
    }

    internal bool TryRequireExistingFile(string fullPath, out string error)
    {
        if (File.Exists(fullPath))
        {
            error = string.Empty;
            return true;
        }

        error = Directory.Exists(fullPath)
            ? $"Path is a directory: {ToRelative(fullPath)}"
            : $"File not found: {ToRelative(fullPath)}";
        return false;
    }

    private bool TryNormalize(string path, bool allowOutside, out string fullPath, out string error, bool resolveLinks = true)
    {
        fullPath = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Path cannot be empty.";
            return false;
        }

        var expanded = Expand(path.Trim());
        var combined = Path.IsPathRooted(expanded)
            ? expanded
            : Path.Combine(Root, expanded);
        string candidate;
        try
        {
            candidate = resolveLinks ? Canonicalize(Path.GetFullPath(combined)) : Path.GetFullPath(combined);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException)
        {
            error = "Path is not valid.";
            return false;
        }

        if (!BypassAccessRestrictions && !allowOutside && !IsInsideRoot(candidate))
        {
            error = "Path is outside the workspace.";
            return false;
        }

        fullPath = candidate;
        return true;
    }

    private bool IsInsideRoot(string fullPath) => IsInside(fullPath, Root);

    private static bool IsInside(string fullPath, string root)
    {
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var candidate = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.Ordinal)
            || string.Equals(fullPath, root, StringComparison.Ordinal);
    }

    private bool TryAcceptEnumerated(string path, string fence, out string resolved)
    {
        resolved = path;
        if (!IsReparsePoint(path))
        {
            return IsInside(path, fence);
        }

        try
        {
            resolved = Canonicalize(path);
        }
        catch (Exception exception) when (IsSkippableIo(exception))
        {
            return false;
        }

        return IsInside(resolved, fence);
    }

    internal static string Canonicalize(string fullPath) => Canonicalize(fullPath, hops: 0);

    private static string Canonicalize(string fullPath, int hops)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        var rooted = Path.GetFullPath(fullPath);
        var root = Path.GetPathRoot(rooted);
        if (string.IsNullOrEmpty(root))
        {
            return rooted;
        }

        var current = root;
        var relative = rooted[root.Length..];
        foreach (var segment in relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                var parent = Path.GetDirectoryName(TrimTrailingSeparator(current));
                current = string.IsNullOrEmpty(parent) ? root : parent;
                continue;
            }

            current = Path.Combine(TrimTrailingSeparator(current), segment);
            if (!IsReparsePoint(current))
            {
                continue;
            }

            if (hops >= MaximumSymlinkHops || !TryImmediateTarget(current, out var target))
            {
                throw new IOException($"Symbolic link could not be resolved: {current}");
            }

            // The link text can still name an ancestor link, such as /var
            // pointing at /private/var. Walk that target before later segments.
            current = Canonicalize(target, hops + 1);
        }

        return Path.GetFullPath(current);
    }

    private static string TrimTrailingSeparator(string path)
    {
        var root = Path.GetPathRoot(path);
        if (root is not null && string.Equals(path, root, StringComparison.Ordinal))
        {
            return path;
        }

        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return false;
        }
    }

    private static bool TryImmediateTarget(string path, out string target)
    {
        target = string.Empty;
        try
        {
            var attributes = File.GetAttributes(path);
            var link = (attributes & FileAttributes.Directory) != 0
                ? Directory.ResolveLinkTarget(path, returnFinalTarget: false)
                : File.ResolveLinkTarget(path, returnFinalTarget: false);
            if (link is null)
            {
                return false;
            }

            target = link.FullName;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsSkippableIo(Exception exception) =>
        exception is IOException
            or UnauthorizedAccessException
            or ArgumentException;
}
