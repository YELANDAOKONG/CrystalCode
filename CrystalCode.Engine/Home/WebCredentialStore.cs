using System.Text.Json;

namespace CrystalCode.Engine.Home;

/// <summary>
/// Reads search backend API keys from <c>web-credentials.json</c>, a flat
/// object of backend name to key. The operator edits the file by hand; no
/// command takes a key, so a key never appears on a command line or in the
/// prompt history. On Linux and macOS a file that group or other users can
/// read is not used: <see cref="Problem"/> says so, and no key is returned,
/// so a key is never taken from a file that others can see.
/// </summary>
public sealed class WebCredentialStore(CrystalHome home)
{
    private const UnixFileMode OthersAccess =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly CrystalHome _home = home ?? throw new ArgumentNullException(nameof(home));

    /// <summary>
    /// Gets why the file was not used on the last call to <see cref="Find"/>,
    /// or null. The text names the file and never a key.
    /// </summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// Returns the saved key for <paramref name="backend"/>, or null when the
    /// file is absent, unusable, or has no key for it.
    /// </summary>
    public string? Find(string backend)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backend);
        Problem = null;
        var path = _home.WebCredentialsPath;
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & OthersAccess) != 0)
            {
                Problem = $"{path} is readable by other users, so its keys were not used. Run chmod 600 on it.";
                return null;
            }

            var keys = JsonSerializer.Deserialize<Dictionary<string, string?>>(
                File.ReadAllText(path),
                HomeJson.Options);
            if (keys is null)
            {
                return null;
            }

            foreach (var (name, key) in keys)
            {
                if (string.Equals(name, backend, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(key))
                {
                    return key.Trim();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Problem = $"{path} could not be read, so its keys were not used.";
        }

        return null;
    }
}
