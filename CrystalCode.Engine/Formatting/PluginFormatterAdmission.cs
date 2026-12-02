using CrystalCode.Plugins.Formatting.Interfaces;

namespace CrystalCode.Engine.Formatting;

internal static class PluginFormatterAdmission
{
    internal static void Add(
        string directoryName,
        IEnumerable<IPluginFormatter> formatters,
        List<PluginFormatterRegistration> registrations,
        IList<string> notes)
    {
        foreach (var formatter in formatters)
        {
            try
            {
                var name = formatter?.Name;
                var extensions = formatter?.Extensions?.ToArray();
                if (!FormatterEntry.IsName(name)
                    || extensions is not { Length: > 0 }
                    || extensions.Any(static value => !FormatterEntry.IsExtension(value)))
                {
                    notes.Add($"Plugin '{directoryName}' omitted a formatter with an invalid name or extensions.");
                    continue;
                }

                if (registrations.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    notes.Add($"Plugin '{directoryName}' omitted duplicate formatter '{name}'.");
                    continue;
                }

                registrations.Add(new PluginFormatterRegistration(
                    directoryName,
                    name!,
                    formatter!,
                    Array.AsReadOnly(extensions.Select(static value => value.ToLowerInvariant()).Distinct().ToArray())));
            }
            catch (Exception)
            {
                notes.Add($"Plugin '{directoryName}' omitted a formatter because registration failed.");
            }
        }
    }
}
