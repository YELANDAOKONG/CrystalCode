namespace CrystalCode.Engine.Launch;

/// <summary>Local credential readiness for the provider selected at launch.</summary>
public enum LaunchAuthenticationState
{
    Unknown,
    Authenticated,
    Unauthenticated,
    NotRequired
}
