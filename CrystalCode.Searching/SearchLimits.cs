namespace CrystalCode.Searching;

/// <summary>
/// Transport limits shared by the search backends.
/// </summary>
internal static class SearchLimits
{
    public const int TimeoutSeconds = 25;
    public const int MaximumResponseBytes = 512 * 1024;
}
