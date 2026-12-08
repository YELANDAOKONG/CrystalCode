namespace CrystalCode.Engine.Formatting;

/// <summary>
/// One operator-configured formatter. It is either an external command or a
/// formatter a plugin provides, never both.
/// </summary>
public sealed record FormatterEntry
{
    public const string FilePlaceholder = "$FILE";

    public const int DefaultCommandTimeoutSeconds = 30;

    public const int MaximumCommandTimeoutSeconds = 600;

    public const int DefaultPluginTimeoutSeconds = 10;

    public const int MaximumPluginTimeoutSeconds = 120;

    public const int MaximumNameLength = 64;

    public FormatterEntry(
        string name,
        IReadOnlyList<string>? command,
        string? plugin,
        IReadOnlyList<string>? extensions,
        IReadOnlyDictionary<string, string>? environment,
        int? timeoutSeconds,
        bool enabled)
    {
        var error = Validate(name, command, plugin, extensions, environment, timeoutSeconds);
        if (error is not null)
        {
            throw new ArgumentException(error);
        }

        var isCommand = command is { Count: > 0 };
        Name = name;
        Command = isCommand ? Array.AsReadOnly(command!.ToArray()) : [];
        Plugin = isCommand ? null : plugin!.Trim();
        Extensions = isCommand
            ? Array.AsReadOnly(extensions!.Select(static value => value.ToLowerInvariant()).Distinct().ToArray())
            : [];
        Environment = new Dictionary<string, string>(environment ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        TimeoutSeconds = timeoutSeconds ?? (isCommand ? DefaultCommandTimeoutSeconds : DefaultPluginTimeoutSeconds);
        Enabled = enabled;
    }

    /// <summary>
    /// Returns why these values are not a formatter entry, in text fit for a
    /// configuration error, or null when they are valid.
    /// </summary>
    public static string? Validate(
        string? name,
        IReadOnlyList<string>? command,
        string? plugin,
        IReadOnlyList<string>? extensions,
        IReadOnlyDictionary<string, string>? environment,
        int? timeoutSeconds)
    {
        if (!IsName(name))
        {
            return NameText;
        }

        var isCommand = command is { Count: > 0 };
        if (isCommand == !string.IsNullOrWhiteSpace(plugin))
        {
            return $"Formatter '{name}' must set exactly one of command and plugin.";
        }

        if (command is { Count: > 0 })
        {
            if (command.Any(string.IsNullOrWhiteSpace))
            {
                return $"Formatter '{name}' command entries cannot be empty.";
            }

            if (!command.Any(static argument => argument.Contains(FilePlaceholder, StringComparison.Ordinal)))
            {
                return $"Formatter '{name}' command must contain {FilePlaceholder} in at least one argument.";
            }

            if (extensions is not { Count: > 0 } || extensions.Any(static value => !IsExtension(value)))
            {
                return $"Formatter '{name}' needs extensions that start with a dot, such as \".ts\".";
            }
        }
        else
        {
            if (!IsName(plugin!.Trim()))
            {
                return $"Formatter '{name}' plugin name must be 1 to {MaximumNameLength} letters, digits, hyphens, underscores, or dots.";
            }

            if (extensions is { Count: > 0 })
            {
                return $"Formatter '{name}' takes its extensions from the plugin.";
            }

            if (environment is { Count: > 0 })
            {
                return $"Formatter '{name}' environment applies to command formatters only.";
            }
        }

        var maximum = isCommand ? MaximumCommandTimeoutSeconds : MaximumPluginTimeoutSeconds;
        if (timeoutSeconds is < 1 || timeoutSeconds > maximum)
        {
            return $"Formatter '{name}' timeout must be between 1 and {maximum} seconds.";
        }

        foreach (var key in (environment ?? new Dictionary<string, string>()).Keys)
        {
            if (string.IsNullOrWhiteSpace(key) || key.Contains('=', StringComparison.Ordinal))
            {
                return $"Formatter '{name}' environment names cannot be empty or contain '='.";
            }
        }

        return null;
    }

    public string Name { get; }

    /// <summary>Executable followed by its arguments. Empty for a plugin entry. No shell is involved.</summary>
    public IReadOnlyList<string> Command { get; }

    /// <summary>The plugin formatter name, or null for a command entry.</summary>
    public string? Plugin { get; }

    /// <summary>Lowercase extensions of a command entry. A plugin entry takes them from the plugin.</summary>
    public IReadOnlyList<string> Extensions { get; }

    public IReadOnlyDictionary<string, string> Environment { get; }

    public int TimeoutSeconds { get; }

    public bool Enabled { get; }

    public bool IsCommand => Command.Count > 0;

    public bool HasDefaultTimeout =>
        TimeoutSeconds == (IsCommand ? DefaultCommandTimeoutSeconds : DefaultPluginTimeoutSeconds);

    public static string NameText =>
        $"Formatter names must be 1 to {MaximumNameLength} letters, digits, hyphens, underscores, or dots.";

    public static bool IsName(string? value) =>
        value is { Length: > 0 and <= MaximumNameLength }
        && value.All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    public static bool IsExtension(string? value) =>
        value is { Length: > 1 and <= 32 }
        && value[0] == '.'
        && value.All(static character => !char.IsWhiteSpace(character) && character is not ('/' or '\\'));

    public FormatterEntry WithEnabled(bool enabled) =>
        new(Name, IsCommand ? Command : null, Plugin, IsCommand ? Extensions : null, Environment, TimeoutSeconds, enabled);

    public override string ToString() => nameof(FormatterEntry) + ": " + Name;
}
