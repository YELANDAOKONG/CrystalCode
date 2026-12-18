namespace CrystalCode.Display.Shell;

internal sealed record CacheDetails(
    string Input = "",
    decimal? MissRate = null,
    string Write5m = "",
    string Write1h = "",
    string Requests = "",
    string Coverage = "");
