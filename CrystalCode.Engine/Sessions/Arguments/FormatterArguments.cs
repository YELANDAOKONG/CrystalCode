using System.Text;

using CrystalCode.Engine.Formatting;

namespace CrystalCode.Engine.Sessions.Arguments;

/// <summary>
/// Validates <c>/formatters</c> arguments. An empty argument only displays
/// the setting. Entries are written in <c>config.json</c>; the command only
/// switches them.
/// </summary>
public static class FormatterArguments
{
    public const string Usage =
        "Formatters command must be /formatters, /formatters on|off, /formatters enable|disable <name>, "
        + "/formatters scope workspace|all, /formatters endings preserve|formatter, or /formatters failures on|off.";

    public enum Action
    {
        Show,
        On,
        Off,
        EnableEntry,
        DisableEntry,
        Scope,
        LineEndings,
        Failures
    }

    public static bool TryParse(
        string? argument,
        out Action action,
        out string value,
        out string error)
    {
        action = Action.Show;
        value = string.Empty;
        error = string.Empty;
        var words = (argument ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return true;
        }

        var verb = words[0].ToLowerInvariant();
        if (words.Length == 1 && verb is "on" or "off")
        {
            action = verb == "on" ? Action.On : Action.Off;
            return true;
        }

        if (words.Length == 2)
        {
            value = words[1];
            switch (verb)
            {
                case "enable" when FormatterEntry.IsName(value):
                    action = Action.EnableEntry;
                    return true;
                case "disable" when FormatterEntry.IsName(value):
                    action = Action.DisableEntry;
                    return true;
                case "scope" when Enum.TryParse<FormatterScope>(value, ignoreCase: true, out _):
                    action = Action.Scope;
                    return true;
                case "endings" when Enum.TryParse<FormatterLineEndings>(value, ignoreCase: true, out _):
                    action = Action.LineEndings;
                    return true;
                case "failures" when value.Equals("on", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("off", StringComparison.OrdinalIgnoreCase):
                    action = Action.Failures;
                    return true;
            }
        }

        error = Usage;
        return false;
    }

    /// <summary>
    /// One line per field and one per entry. A command is shown by kind
    /// only, because its arguments are operator text.
    /// </summary>
    internal static string Format(FormatterSettings settings, IReadOnlyList<FormatterEntryStatus> status)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(status);
        var builder = new StringBuilder();
        builder.Append("Formatters  ").Append(settings.Enabled ? "on" : "off");
        builder.Append("\nScope  ").Append(settings.Scope == FormatterScope.All ? "all" : "workspace");
        builder.Append("\nLine endings  ").Append(settings.LineEndings == FormatterLineEndings.Preserve ? "preserve" : "formatter");
        builder.Append("\nReport failures  ").Append(settings.ReportFailures ? "on" : "off");
        if (status.Count == 0)
        {
            return builder.Append("\nEntries  none, set formatter.entries in config.json").ToString();
        }

        foreach (var entry in status)
        {
            builder.Append("\n  ").Append(entry.Name).Append("  ").Append(entry.Kind);
            builder.Append("  ").Append(entry.Extensions.Count == 0 ? "no extensions" : string.Join(' ', entry.Extensions));
            builder.Append("  ").Append(entry.State);
        }

        return builder.ToString();
    }
}
