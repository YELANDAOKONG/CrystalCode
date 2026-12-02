using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Tools.Resources;

/// <summary>Loads one resource file with the same path fence as <see cref="ReadTool"/>.</summary>
internal static class ResourceAccess
{
    public static bool TryLoad(
        Workspace workspace,
        ResourceKind kind,
        string path,
        out ResourceData? resource,
        out string error)
    {
        resource = null;
        if (!ReadablePath.TryResolve(workspace, path, out var fullPath, out error))
        {
            return false;
        }

        try
        {
            resource = ResourceFile.Load(kind, fullPath);
            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or InvalidDataException
            or UnauthorizedAccessException)
        {
            error = exception.Message;
            return false;
        }
    }
}
