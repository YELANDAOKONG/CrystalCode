using System.Collections.Immutable;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Launch;

/// <summary>Credential readiness and provider labels. Contains no credential values.</summary>
public sealed record LaunchAuthenticationStatus(
    LaunchAuthenticationState State,
    ProviderName? ActiveProvider,
    ImmutableArray<ProviderName> CredentialedProviders);
