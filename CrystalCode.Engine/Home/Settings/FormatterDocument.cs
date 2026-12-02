namespace CrystalCode.Engine.Home.Settings;

internal sealed class FormatterDocument
{
    public bool? Enabled { get; set; }

    public string? Scope { get; set; }

    public string? LineEndings { get; set; }

    public bool? ReportFailures { get; set; }

    /// <summary>
    /// Kept as raw JSON because the property order is the order formatters
    /// are tried, and a dictionary does not promise to keep it.
    /// </summary>
    public System.Text.Json.JsonElement? Entries { get; set; }
}
