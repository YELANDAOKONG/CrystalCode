namespace CrystalCode.Providers.Protocol.Interfaces;

/// <summary>Explicit preflight only. Counts never contribute to inference usage.</summary>
internal interface IInputTokenCounter<in TRequest>
{
    bool CanCountTokens { get; }

    Task<int> CountInputTokensAsync(TRequest request, CancellationToken cancellationToken = default);
}
