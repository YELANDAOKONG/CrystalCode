using CrystalCode.Engine.Sessions;

namespace CrystalCode.Engine.Tools.Images;

/// <summary>
/// Loads one image file with the same path fence as <see cref="ReadTool"/>.
/// </summary>
internal static class ImageAccess
{
    public static bool TryLoad(
        Workspace workspace,
        string path,
        out ImageAttachment? image,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        image = null;
        if (!ReadablePath.TryResolve(workspace, path, out var fullPath, out error))
        {
            return false;
        }

        try
        {
            image = ImageFile.Load(fullPath, number: 1);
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
