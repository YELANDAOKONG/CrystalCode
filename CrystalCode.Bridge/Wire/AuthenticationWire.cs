using System.Text.Json;

using CrystalCode.Engine.Launch;

namespace CrystalCode.Bridge.Wire;

internal static class AuthenticationWire
{
    public static void Write(Utf8JsonWriter writer, LaunchAuthenticationStatus status)
    {
        writer.WriteStartObject();
        writer.WriteString("state", status.State switch
        {
            LaunchAuthenticationState.Authenticated => "authenticated",
            LaunchAuthenticationState.Unauthenticated => "unauthenticated",
            LaunchAuthenticationState.NotRequired => "not_required",
            _ => "unknown"
        });
        writer.WriteStartArray("accounts");
        foreach (var provider in status.CredentialedProviders)
        {
            writer.WriteStartObject();
            writer.WriteString("label", provider.Value);
            writer.WriteBoolean("active", status.State == LaunchAuthenticationState.Authenticated && provider == status.ActiveProvider);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
