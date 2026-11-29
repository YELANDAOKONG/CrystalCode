using System.Text.Json;
using System.Text.Json.Serialization;

using CrystalCode.Display.Transcript;

namespace CrystalCode.Terminal;

internal sealed class TranscriptDisplaySettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly string _path;

    public TranscriptDisplaySettingsStore(string home)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        _path = Path.Combine(Path.GetFullPath(home), "terminal.json");
    }

    public TranscriptDisplaySettings Load()
    {
        if (!File.Exists(_path))
        {
            return TranscriptDisplaySettings.Default;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(_path));
        var settings = JsonSerializer.Deserialize<TranscriptDisplaySettings>(document.RootElement, JsonOptions)
            ?? TranscriptDisplaySettings.Default;
        return Enum.IsDefined(settings.ToolCalls)
            && Enum.IsDefined(settings.Thinking)
            && Enum.IsDefined(settings.Process)
                ? settings
                : TranscriptDisplaySettings.Default;
    }

    public void Save(TranscriptDisplaySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporary, _path, overwrite: true);
    }
}
