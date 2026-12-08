namespace CrystalCode.Engine.Home.Settings;

internal sealed class WebToolsDocument
{
    public bool? Enabled { get; set; }

    public string? Provider { get; set; }

    public bool? Fallback { get; set; }

    public List<string>? FallbackOrder { get; set; }
}
