using System.Text.Json;

namespace CrystalCode.Engine.Home;

/// <summary>
/// Reads search backend API keys from <c>web-credentials.json</c>, a flat
/// object of backend name to key. Like <c>credentials.json</c>, the operator
/// edits the file by hand and the product never writes it, so it does not
/// create the file or judge its permissions. No command takes a key, so a key
/// never appears on a command line or in the prompt history.
/// </summary>
public sealed class WebCredentialStore(CrystalHome home)
{
    private readonly CrystalHome _home = home ?? throw new ArgumentNullException(nameof(home));

    /// <summary>
    /// Returns the saved key for <paramref name="backend"/>, or null when the
    /// file is absent, unreadable, or has no key for it.
    /// </summary>
    public string? Find(string backend)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backend);
        if (!File.Exists(_home.WebCredentialsPath))
        {
            return null;
        }

        try
        {
            var keys = JsonSerializer.Deserialize<Dictionary<string, string?>>(
                File.ReadAllText(_home.WebCredentialsPath),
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
            // An unreadable file behaves as if no key were saved; the search
            // then fails with the usual missing-key message, which names no path.
        }

        return null;
    }
}
