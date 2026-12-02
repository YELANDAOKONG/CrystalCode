namespace CrystalCode.Tests;

/// <summary>
/// A scratch directory under the system temp path. Cleanup is best effort:
/// Windows refuses to delete a directory that still has an open handle, and a
/// failed cleanup must not hide the assertion that was running.
/// </summary>
internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory(string prefix = "crystal-test-")
    {
        Root = Directory.CreateTempSubdirectory(prefix).FullName;
    }

    public string Root { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
