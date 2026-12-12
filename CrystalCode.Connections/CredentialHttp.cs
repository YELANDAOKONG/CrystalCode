using CrystalCode.Engine.Authentication;

namespace CrystalCode.Connections;

/// <summary>
/// Lets the adapter create and own its inference client after validating its
/// options. The credential composes account authentication and session hooks.
/// </summary>
internal static class CredentialHttp
{
    public static Func<TimeSpan, HttpClient> Factory(ProviderCredential credential) =>
        timeout => credential.CreateInferenceHttpClient(timeout);
}
