namespace CrystalCode.Engine.Tools;

/// <summary>
/// Resolves a media file path with the same fence as <see cref="ReadTool"/>.
/// </summary>
internal static class ReadablePath
{
    public static bool TryResolve(Workspace workspace, string path, out string fullPath, out string error)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        fullPath = string.Empty;
        if (Workspace.IsCredentialPath(path))
        {
            error = "Reading credential paths is not allowed.";
            return false;
        }

        if (!workspace.TryResolveReadableFile(path, out fullPath, out error))
        {
            return false;
        }

        if (Workspace.IsCredentialPath(fullPath))
        {
            error = "Reading credential paths is not allowed.";
            return false;
        }

        return true;
    }
}
