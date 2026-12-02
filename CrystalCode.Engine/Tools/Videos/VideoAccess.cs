namespace CrystalCode.Engine.Tools.Videos;

/// <summary>Loads one video file with the same path fence as <see cref="ReadTool"/>.</summary>
internal static class VideoAccess
{
    public static bool TryLoad(
        Workspace workspace,
        string path,
        out VideoData? video,
        out string error)
    {
        video = null;
        if (!ReadablePath.TryResolve(workspace, path, out var fullPath, out error))
        {
            return false;
        }

        try
        {
            video = VideoFile.Load(fullPath);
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
