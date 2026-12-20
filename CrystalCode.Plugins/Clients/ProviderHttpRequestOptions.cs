using Crystal.Reasoning;

namespace CrystalCode.Plugins.Clients;

public static class ProviderHttpRequestOptions
{
    public static HttpRequestOptionsKey<object> TurnIdentity { get; } =
        new("CrystalCode.Provider.TurnIdentity");

    /// <summary>Allows the adapter to prepare a resend by an authentication handler.</summary>
    public static HttpRequestOptionsKey<Action<HttpRequestMessage>> AdditionalAttempt { get; } =
        new("CrystalCode.Provider.AdditionalHttpAttempt");

    /// <summary>Records how many inference sends the authentication handler has started.</summary>
    public static HttpRequestOptionsKey<int> InferenceAttempts { get; } =
        new("CrystalCode.Provider.InferenceAttempts");

    public static HttpRequestOptionsKey<ReasoningOptions> Reasoning { get; } =
        new("CrystalCode.Provider.Reasoning");

    public static HttpRequestOptionsKey<bool> IsStreaming { get; } =
        new("CrystalCode.Provider.IsStreaming");

    public static HttpRequestOptionsKey<bool> IsMultimodal { get; } =
        new("CrystalCode.Provider.IsMultimodal");
}
