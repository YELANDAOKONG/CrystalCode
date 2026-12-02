namespace CrystalCode.Engine.Formatting;

/// <summary>
/// Operator-authored formatters that run on a file after a file tool writes
/// it. There are no built-in formatters, and only the home <c>config.json</c>
/// can define them. Omitted means off.
/// </summary>
public sealed record FormatterSettings
{
    public static FormatterSettings Off { get; } = new(
        false, FormatterScope.All, FormatterLineEndings.Preserve, false, []);

    public FormatterSettings(
        bool enabled,
        FormatterScope scope,
        FormatterLineEndings lineEndings,
        bool reportFailures,
        IReadOnlyList<FormatterEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (!Enum.IsDefined(scope))
        {
            throw new ArgumentOutOfRangeException(nameof(scope), scope, "Formatter scope is not defined.");
        }

        if (!Enum.IsDefined(lineEndings))
        {
            throw new ArgumentOutOfRangeException(nameof(lineEndings), lineEndings, "Formatter line endings are not defined.");
        }

        var duplicate = DuplicateName(entries.Select(static entry => entry.Name));
        if (duplicate is not null)
        {
            throw new ArgumentException($"Formatter '{duplicate}' is listed more than once.");
        }

        Enabled = enabled;
        Scope = scope;
        LineEndings = lineEndings;
        ReportFailures = reportFailures;
        Entries = Array.AsReadOnly(entries.ToArray());
    }

    /// <summary>The first name that repeats an earlier one, compared without case, or null.</summary>
    public static string? DuplicateName(IEnumerable<string> names)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return names.FirstOrDefault(name => !seen.Add(name));
    }

    /// <summary>Master switch. Entries stay stored and unused while it is off.</summary>
    public bool Enabled { get; }

    public FormatterScope Scope { get; }

    public FormatterLineEndings LineEndings { get; }

    /// <summary>Adds one line to a file tool result when a formatter fails.</summary>
    public bool ReportFailures { get; }

    /// <summary>In configuration order, which is also the order they are tried.</summary>
    public IReadOnlyList<FormatterEntry> Entries { get; }

    public bool IsDefault =>
        !Enabled
        && Scope == FormatterScope.All
        && LineEndings == FormatterLineEndings.Preserve
        && !ReportFailures
        && Entries.Count == 0;

    public FormatterSettings WithEnabled(bool enabled) =>
        new(enabled, Scope, LineEndings, ReportFailures, Entries);

    public FormatterSettings WithScope(FormatterScope scope) =>
        new(Enabled, scope, LineEndings, ReportFailures, Entries);

    public FormatterSettings WithLineEndings(FormatterLineEndings lineEndings) =>
        new(Enabled, Scope, lineEndings, ReportFailures, Entries);

    public FormatterSettings WithReportFailures(bool reportFailures) =>
        new(Enabled, Scope, LineEndings, reportFailures, Entries);

    /// <summary>Returns the settings with one entry switched, or null when no entry has that name.</summary>
    public FormatterSettings? WithEntryEnabled(string name, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(name);
        var index = -1;
        for (var position = 0; position < Entries.Count; position++)
        {
            if (string.Equals(Entries[position].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                index = position;
                break;
            }
        }

        if (index < 0)
        {
            return null;
        }

        var entries = Entries.ToArray();
        entries[index] = entries[index].WithEnabled(enabled);
        return new FormatterSettings(Enabled, Scope, LineEndings, ReportFailures, entries);
    }
}
