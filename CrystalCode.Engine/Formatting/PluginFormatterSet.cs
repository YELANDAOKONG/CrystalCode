namespace CrystalCode.Engine.Formatting;

/// <summary>
/// The plugin formatters of one plugin load, and which of them failed. A
/// reload builds a new set, so a disabled formatter returns with its plugin.
/// </summary>
internal sealed class PluginFormatterSet
{
    private readonly Dictionary<string, PluginFormatterRegistration> _byName =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public PluginFormatterSet(IEnumerable<PluginFormatterRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        foreach (var registration in registrations)
        {
            _byName.TryAdd(registration.Name, registration);
        }
    }

    public static PluginFormatterSet Empty { get; } = new([]);

    /// <summary>The usable formatter with this name, or null when it is missing or was disabled.</summary>
    public PluginFormatterRegistration? Find(string name)
    {
        lock (_gate)
        {
            return _byName.TryGetValue(name, out var registration) && !_disabled.Contains(registration.Name)
                ? registration
                : null;
        }
    }

    /// <summary>Returns true the first time a formatter is disabled.</summary>
    public bool Disable(PluginFormatterRegistration registration)
    {
        lock (_gate)
        {
            return _disabled.Add(registration.Name);
        }
    }
}
