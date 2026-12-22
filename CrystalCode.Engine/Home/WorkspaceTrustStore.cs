using System.Text.Json;

using CrystalCode.Engine.Tools;

namespace CrystalCode.Engine.Home;

/// <summary>
/// Remembers directories the operator trusted. The file lives under Home,
/// never in the workspace, so a project cannot grant trust to itself.
/// </summary>
public sealed class WorkspaceTrustStore
{
    private readonly CrystalHome _home;

    public WorkspaceTrustStore(CrystalHome home)
    {
        ArgumentNullException.ThrowIfNull(home);
        _home = home;
    }

    /// <summary>
    /// Directory a trust decision applies to. The operator space is its own
    /// root even when a parent directory is a git repository. Otherwise this
    /// is <see cref="GitRoot.TrustRoot"/>.
    /// </summary>
    public string TrustRoot(string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        var canonical = Workspace.Canonicalize(Path.GetFullPath(workspaceRoot));
        if (OperatorSpace.Is(_home, canonical))
        {
            return OperatorSpace.Resolve(_home);
        }

        return GitRoot.TrustRoot(canonical);
    }

    public bool Contains(string workspaceRoot)
    {
        var trustRoot = TrustRoot(workspaceRoot);
        if (OperatorSpace.Is(_home, trustRoot))
        {
            return true;
        }

        return Read().Directories.Any(path => Same(path, trustRoot));
    }

    public void Remember(string workspaceRoot)
    {
        var trustRoot = TrustRoot(workspaceRoot);
        if (OperatorSpace.Is(_home, trustRoot))
        {
            return;
        }

        _home.EnsureCreated();
        AtomicFile.UpdateText(
            _home.TrustedPath,
            current =>
            {
                var document = Read(current);
                if (document.Directories.Any(path => Same(path, trustRoot)))
                {
                    return current ?? JsonSerializer.Serialize(document, HomeJson.Options);
                }

                document.Directories.Add(trustRoot);
                return JsonSerializer.Serialize(document, HomeJson.Options);
            },
            ownerOnly: true,
            followLink: true);
    }

    public void Forget(string workspaceRoot)
    {
        var trustRoot = TrustRoot(workspaceRoot);
        if (OperatorSpace.Is(_home, trustRoot))
        {
            return;
        }

        _home.EnsureCreated();
        AtomicFile.UpdateText(
            _home.TrustedPath,
            current =>
            {
                var document = Read(current);
                if (document.Directories.RemoveAll(path => Same(path, trustRoot)) == 0)
                {
                    return current ?? JsonSerializer.Serialize(document, HomeJson.Options);
                }

                return JsonSerializer.Serialize(document, HomeJson.Options);
            },
            ownerOnly: true,
            followLink: true);
    }

    private TrustedDirectoryDocument Read(string? json = null)
    {
        if (json is null && !File.Exists(_home.TrustedPath))
        {
            return new TrustedDirectoryDocument();
        }

        try
        {
            var document = JsonSerializer.Deserialize<TrustedDirectoryDocument>(
                    json ?? AtomicFile.ReadText(_home.TrustedPath),
                    HomeJson.Options)
                ?? new TrustedDirectoryDocument();
            document.Directories ??= [];
            return document;
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                "trusted.json could not be read.",
                exception);
        }
    }

    private static bool Same(string left, string right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(left),
            Path.TrimEndingDirectorySeparator(right),
            StringComparison.Ordinal);
}
