using System.Globalization;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Formatting;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Settings the operator keeps in <c>config.json</c> and reviews from the
/// terminal: <c>/notify</c>, <c>/formatters</c>, <c>/rules</c>, and <c>/trim</c>.
/// </summary>
internal sealed class OperatorSettingsCommands(IOperatorSettingsHost host)
{
    public async Task ChangeNotifyAsync(string argument, CancellationToken cancellationToken)
    {
        if (!OperatorNotifyArguments.TryParse(argument, out var action, out var error))
        {
            host.Error(error);
            return;
        }

        var current = host.Settings.OperatorNotify;
        switch (action)
        {
            case OperatorNotifyArguments.Action.Show:
                host.Note(OperatorNotifyArguments.Format(current));
                return;
            case OperatorNotifyArguments.Action.Test:
                host.Note(current.HasPlugin
                    ? "Running the operator notification plugin."
                    : "Running the operator notification command.");
                var failure = await host.TestNotificationAsync(cancellationToken);
                if (failure is null)
                {
                    host.Note(current.HasPlugin
                        ? "Operator notification plugin returned."
                        : "Operator notification command exited with code 0.");
                }
                else
                {
                    host.Error("Operator notification test failed: " + failure);
                }

                return;
            case OperatorNotifyArguments.Action.On or OperatorNotifyArguments.Action.Off:
                var enabled = action == OperatorNotifyArguments.Action.On;
                if (enabled && !current.HasTarget)
                {
                    host.Error("Set operatorNotify.command or operatorNotify.plugin in config.json before turning notification on.");
                    return;
                }

                host.SaveSettings(settings => settings.WithOperatorNotify(settings.OperatorNotify.WithEnabled(enabled)));
                host.Note("Operator notification  " + (enabled ? "on" : "off"));
                return;
            default:
                host.Error(OperatorNotifyArguments.Usage);
                return;
        }
    }

    public void ChangeFormatters(string argument)
    {
        if (!FormatterArguments.TryParse(argument, out var action, out var value, out var error))
        {
            host.Error(error);
            return;
        }

        var current = host.Settings.Formatter;
        FormatterSettings? next;
        switch (action)
        {
            case FormatterArguments.Action.Show:
                host.Note(FormatterArguments.Format(current, host.FormatterStatus()));
                return;
            case FormatterArguments.Action.On:
                if (current.Entries.Count == 0)
                {
                    host.Error("Set formatter.entries in config.json before turning formatters on.");
                    return;
                }

                next = current.WithEnabled(true);
                break;
            case FormatterArguments.Action.Off:
                next = current.WithEnabled(false);
                break;
            case FormatterArguments.Action.EnableEntry or FormatterArguments.Action.DisableEntry:
                next = current.WithEntryEnabled(value, action == FormatterArguments.Action.EnableEntry);
                if (next is null)
                {
                    host.Error($"No formatter entry is named '{value}'. Entries are written in config.json.");
                    return;
                }

                break;
            case FormatterArguments.Action.Scope:
                next = current.WithScope(Enum.Parse<FormatterScope>(value, ignoreCase: true));
                break;
            case FormatterArguments.Action.LineEndings:
                next = current.WithLineEndings(Enum.Parse<FormatterLineEndings>(value, ignoreCase: true));
                break;
            case FormatterArguments.Action.Failures:
                next = current.WithReportFailures(value.Equals("on", StringComparison.OrdinalIgnoreCase));
                break;
            default:
                host.Error(FormatterArguments.Usage);
                return;
        }

        host.SaveSettings(settings => settings.WithFormatter(MergeFormatter(settings.Formatter, current, next)));
        host.Note(FormatterArguments.Format(host.Settings.Formatter, host.FormatterStatus()));
    }

    public void ChangeRules(string argument)
    {
        if (!RuleFileArguments.TryParse(argument, out var change, out var error))
        {
            host.Error(error);
            return;
        }

        if (change is null)
        {
            host.Note(RuleFileArguments.Format(host.Settings.RuleFiles));
            return;
        }

        if (host.TurnActive || host.CompactionRunning)
        {
            host.Error("Finish the current turn before changing rule files.");
            return;
        }

        host.SaveSettings(current => current.WithRuleFiles(change.Apply(current.RuleFiles)));
        host.ReloadPrompts();
        host.Note(RuleFileArguments.Format(host.Settings.RuleFiles));
    }

    public void ChangeResourceTrim(string? argument)
    {
        if (!ResourceTrimArguments.TryParse(argument, out var request, out var error))
        {
            host.Error(error);
            return;
        }

        if (host.TurnActive || host.CompactionRunning)
        {
            host.Error("Finish the current turn before trimming resources.");
            return;
        }

        if (request.Enabled is bool enabled)
        {
            host.SaveSettings(current => current.WithResourceTrim(current.ResourceTrim.WithEnabled(enabled)));
            host.Note("Resource trim  " + (enabled ? "On" : "Off"));
            return;
        }

        var settings = host.Settings.EffectiveResourceTrim;
        var result = host.TrimResources(request.Keep ?? settings.KeepRecent, settings.IncludeUserResources);
        host.Note(result.Resources == 0
            ? "No resources to trim"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Left {result.Resources} resource(s), {result.Bytes / 1024.0 / 1024.0:0.0} MiB, out of model requests"));
    }

    /// <summary>
    /// Applies the one change the operator made to a stored copy of the
    /// settings, which may differ from the session copy in other fields.
    /// </summary>
    private static FormatterSettings MergeFormatter(
        FormatterSettings stored,
        FormatterSettings before,
        FormatterSettings after)
    {
        var merged = stored;
        if (before.Enabled != after.Enabled)
        {
            merged = merged.WithEnabled(after.Enabled);
        }

        if (before.Scope != after.Scope)
        {
            merged = merged.WithScope(after.Scope);
        }

        if (before.LineEndings != after.LineEndings)
        {
            merged = merged.WithLineEndings(after.LineEndings);
        }

        if (before.ReportFailures != after.ReportFailures)
        {
            merged = merged.WithReportFailures(after.ReportFailures);
        }

        foreach (var entry in after.Entries)
        {
            var old = before.Entries.FirstOrDefault(item => item.Name == entry.Name);
            if (old is not null && old.Enabled != entry.Enabled)
            {
                merged = merged.WithEntryEnabled(entry.Name, entry.Enabled) ?? merged;
            }
        }

        return merged;
    }
}
