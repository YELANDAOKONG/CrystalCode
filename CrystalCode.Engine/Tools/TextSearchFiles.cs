using System.Buffers;

namespace CrystalCode.Engine.Tools;

/// <summary>
/// File collection and content-searchability rules shared by the workspace
/// text search tools.
/// </summary>
internal static class TextSearchFiles
{
    /// <summary>
    /// Resolves the requested root before lazily enumerating candidate files.
    /// A blank path searches the whole workspace.
    /// </summary>
    public static bool TryEnumerate(
        Workspace workspace,
        string? relativePath,
        out IEnumerable<string> files,
        out string error,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        files = [];
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            files = EnumerateCandidates(workspace, workspace.Root, cancellationToken);
            return true;
        }

        if (Workspace.IsCredentialPath(relativePath))
        {
            error = "Searching credential paths is not allowed.";
            return false;
        }

        if (!workspace.TryResolveReadableLocation(relativePath, out var location, out error))
        {
            return false;
        }

        if (Workspace.IsCredentialPath(location))
        {
            error = "Searching credential paths is not allowed.";
            return false;
        }

        if (File.Exists(location))
        {
            files = [location];
            return true;
        }

        files = EnumerateCandidates(workspace, location, cancellationToken);
        return true;
    }

    /// <summary>
    /// Opens searchable text using the same stream for probing and reading.
    /// Name matching does not require opening the file.
    /// </summary>
    public static async ValueTask<StreamReader?> OpenTextAsync(
        string fullPath,
        CancellationToken cancellationToken)
    {
        var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: WorkspaceLimits.BinaryProbeBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (stream.Length > WorkspaceLimits.MaximumGrepFileBytes
                || await LooksBinaryAsync(stream, cancellationToken))
            {
                stream.Dispose();
                return null;
            }

            stream.Position = 0;
            return new StreamReader(stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static async ValueTask<bool> LooksBinaryAsync(FileStream stream, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(WorkspaceLimits.BinaryProbeBytes);
        try
        {
            var read = await stream.ReadAtLeastAsync(
                buffer.AsMemory(0, WorkspaceLimits.BinaryProbeBytes),
                WorkspaceLimits.BinaryProbeBytes,
                throwOnEndOfStream: false,
                cancellationToken);
            return buffer.AsSpan(0, read).Contains((byte)0);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static IEnumerable<string> EnumerateCandidates(
        Workspace workspace,
        string location,
        CancellationToken cancellationToken)
    {
        foreach (var path in workspace.EnumerateFiles(location, cancellationToken))
        {
            if (!Workspace.IsCredentialPath(path))
            {
                yield return path;
            }
        }
    }
}
