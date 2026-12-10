namespace CrystalCode.Searching;

/// <summary>A search failure with a model-visible message that contains no secrets.</summary>
public sealed class SearchException(string message, bool canFallBack = false) : Exception(message)
{
    /// <summary>Gets whether the caller may try another backend.</summary>
    public bool CanFallBack { get; } = canFallBack;
}
