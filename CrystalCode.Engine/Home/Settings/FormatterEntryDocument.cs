namespace CrystalCode.Engine.Home.Settings;

internal sealed class FormatterEntryDocument
{
    public bool? Enabled { get; set; }

    public List<string>? Command { get; set; }

    public string? Plugin { get; set; }

    public List<string>? Extensions { get; set; }

    public Dictionary<string, string>? Environment { get; set; }

    public int? TimeoutSeconds { get; set; }
}
