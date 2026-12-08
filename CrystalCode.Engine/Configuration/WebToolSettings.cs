namespace CrystalCode.Engine.Configuration;

/// <summary>
/// The operator's web tool choices: whether <c>websearch</c> and
/// <c>webfetch</c> are offered, which search backend answers, and whether a
/// failing backend hands the call to the next one. Backend names are open
/// strings the registered backends define; the engine holds none of them.
/// </summary>
public sealed record WebToolSettings
{
    public static WebToolSettings Default { get; } = new();

    public WebToolSettings(
        bool enabled = true,
        string? provider = null,
        bool fallback = false,
        IReadOnlyList<string>? fallbackOrder = null)
    {
        Enabled = enabled;
        Provider = provider is null ? null : Normalize(provider, nameof(provider));
        Fallback = fallback;
        FallbackOrder = Array.AsReadOnly([.. (fallbackOrder ?? []).Select(static name => Normalize(name, nameof(fallbackOrder))).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>Gets whether the web tools are offered to the model.</summary>
    public bool Enabled { get; }

    /// <summary>Gets the selected backend, or null for the first one registered.</summary>
    public string? Provider { get; }

    /// <summary>Gets whether a failing backend hands the call to the next one.</summary>
    public bool Fallback { get; }

    /// <summary>Gets the backends tried after the selected one. Empty means every other backend in registration order.</summary>
    public IReadOnlyList<string> FallbackOrder { get; }

    public bool IsDefault => this == Default;

    public WebToolSettings WithEnabled(bool enabled) => new(enabled, Provider, Fallback, FallbackOrder);

    public WebToolSettings WithProvider(string provider) => new(Enabled, provider, Fallback, FallbackOrder);

    public WebToolSettings WithFallback(bool fallback) => new(Enabled, Provider, fallback, FallbackOrder);

    public WebToolSettings WithFallbackOrder(IReadOnlyList<string> order) => new(Enabled, Provider, Fallback, order);

    public bool Equals(WebToolSettings? other) =>
        other is not null
        && Enabled == other.Enabled
        && Provider == other.Provider
        && Fallback == other.Fallback
        && FallbackOrder.SequenceEqual(other.FallbackOrder);

    public override int GetHashCode() =>
        HashCode.Combine(Enabled, Provider, Fallback, string.Join(',', FallbackOrder));

    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Trim().All(static c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_');

    private static string Normalize(string name, string parameter)
    {
        if (!IsValidName(name))
        {
            throw new ArgumentException(
                "A web search provider name is letters, digits, hyphen, or underscore.",
                parameter);
        }

        return name.Trim().ToLowerInvariant();
    }
}
