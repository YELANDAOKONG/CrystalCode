using CrystalCode.Plugins.Formatting.Interfaces;

namespace CrystalCode.Engine.Formatting;

internal sealed record PluginFormatterRegistration(
    string DirectoryName,
    string Name,
    IPluginFormatter Formatter,
    IReadOnlyList<string> Extensions);
