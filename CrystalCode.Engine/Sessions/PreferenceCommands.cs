using System.Globalization;
using System.Text;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Display preferences: <c>/tokens</c>, <c>/todos</c>, <c>/verbose</c>, and
/// <c>/statusline</c>.
/// </summary>
internal sealed class PreferenceCommands(IPreferencesHost host)
{
    public void ChangeEstimatedTokens(string argument)
    {
        bool enabled;
        if (string.IsNullOrWhiteSpace(argument))
        {
            enabled = !host.Settings.EstimatedTokens;
        }
        else if (!TryParseToggle(argument, out enabled))
        {
            host.Error("Estimated tokens is on or off.");
            return;
        }

        SetEstimatedTokens(enabled);
    }

    public void SetEstimatedTokens(bool enabled)
    {
        host.SaveSettings(current => current.WithEstimatedTokens(enabled));
        host.PublishPreferences();
        host.Note("Estimated tokens  " + (host.Settings.EstimatedTokens ? "On" : "Off"));
    }

    public void ChangeTodos(string argument)
    {
        var parts = argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            host.ShowTodoList();
            return;
        }

        var value = parts.Length > 1 ? parts[1] : string.Empty;
        if (parts[0].Equals("bar", StringComparison.OrdinalIgnoreCase))
        {
            bool enabled;
            if (value.Length == 0)
            {
                enabled = !host.Settings.TodoBar;
            }
            else if (!TryParseToggle(value, out enabled))
            {
                host.Error("Todo bar is on or off.");
                return;
            }

            host.SaveSettings(current => current.WithTodoBar(enabled));
            host.PublishPreferences();
            host.Note("Todo bar  " + (host.Settings.TodoBar ? "On" : "Off"));
            return;
        }

        if (parts[0].Equals("rows", StringComparison.OrdinalIgnoreCase))
        {
            if (value.Length == 0)
            {
                host.Note($"Todo bar rows  {host.Settings.TodoBarRows}");
                return;
            }

            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var rows)
                || rows is < HarnessSettings.MinimumTodoBarRows or > HarnessSettings.MaximumTodoBarRows)
            {
                host.Error(
                    $"Todo bar rows is a number from {HarnessSettings.MinimumTodoBarRows} "
                    + $"to {HarnessSettings.MaximumTodoBarRows}.");
                return;
            }

            host.SaveSettings(current => current.WithTodoBarRows(rows));
            host.PublishPreferences();
            host.Note($"Todo bar rows  {host.Settings.TodoBarRows}");
            return;
        }

        host.Error("Usage: /todos, /todos bar [on|off], or /todos rows [3-10].");
    }

    public void ChangeVerbose(string argument)
    {
        if (!VerboseChangeArguments.TryParse(argument, out var target, out var enabled, out var error))
        {
            host.Error(error);
            return;
        }

        if (target is null)
        {
            host.Note(DescribeVerbose());
            return;
        }

        if (target.Value is not (VerboseTarget.Tools or VerboseTarget.Commands or VerboseTarget.Results
            or VerboseTarget.Calls or VerboseTarget.Approvals or VerboseTarget.Review or VerboseTarget.Thinking))
        {
            return;
        }

        host.SetVerbose(target.Value, enabled ?? !IsVerbose(target.Value));
        host.Note(VerboseLabel(target.Value) + "  " + (IsVerbose(target.Value) ? "On" : "Off"));
    }

    public void ChangeStatusLine(string argument)
    {
        IReadOnlyList<string> tokens;
        try
        {
            tokens = string.IsNullOrWhiteSpace(argument) ? [] : CommandArguments.Split(argument);
        }
        catch (ArgumentException exception)
        {
            host.Error(exception.Message);
            return;
        }

        if (tokens.Count == 0)
        {
            host.Note(DescribeStatusLine());
            return;
        }

        var current = host.Settings.StatusLine;
        var pluginNames = host.PluginStatusFields.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        StatusLineSettings statusLine;
        try
        {
            statusLine = tokens[0].ToLowerInvariant() switch
            {
                "on" when tokens.Count == 1 => current.WithEnabled(true),
                "off" when tokens.Count == 1 => current.WithEnabled(false),
                "reset" when tokens.Count == 1 => current.Reset(),
                "on" or "off" or "reset" => throw new ArgumentException(
                    "Status line on, off, and reset do not accept additional fields."),
                _ => current.WithFields(tokens, pluginNames)
            };
        }
        catch (ArgumentException exception)
        {
            host.Error(exception.Message);
            return;
        }

        host.SaveSettings(settings => settings.WithStatusLine(statusLine));
        host.PublishPreferences();
        host.Note("Custom status line  " + (statusLine.Enabled ? "On" : "Off"));
    }

    private bool IsVerbose(VerboseTarget target) => target switch
    {
        VerboseTarget.Tools => host.Settings.VerboseTools,
        VerboseTarget.Commands => host.Settings.VerboseCommands,
        VerboseTarget.Results => host.Settings.VerboseResults,
        VerboseTarget.Calls => host.Settings.VerboseCalls,
        VerboseTarget.Approvals => host.Settings.VerboseApprovals,
        VerboseTarget.Review => host.Settings.VerboseReview,
        _ => host.Settings.VerboseThinking
    };

    private static string VerboseLabel(VerboseTarget target) => target switch
    {
        VerboseTarget.Tools => "Verbose tools",
        VerboseTarget.Commands => "Verbose commands",
        VerboseTarget.Results => "Verbose results",
        VerboseTarget.Calls => "Verbose calls",
        VerboseTarget.Approvals => "Verbose approvals",
        VerboseTarget.Review => "Verbose review",
        _ => "Verbose thinking"
    };

    private string DescribeVerbose() =>
        string.Join(
            "  ·  ",
            new[]
            {
                VerboseTarget.Tools,
                VerboseTarget.Commands,
                VerboseTarget.Results,
                VerboseTarget.Calls,
                VerboseTarget.Approvals,
                VerboseTarget.Review,
                VerboseTarget.Thinking
            }.Select(target => VerboseLabel(target) + "  " + (IsVerbose(target) ? "On" : "Off")));

    private string DescribeStatusLine()
    {
        var statusLine = host.Settings.StatusLine;
        var text = new StringBuilder();
        text.Append("Custom status line  ");
        text.Append(statusLine.Enabled ? "On" : "Off");
        text.Append("\nTitle case  ");
        text.Append(statusLine.TitleCase ? "On" : "Off");
        text.Append("\nFields  ");
        text.Append(string.Join(' ', statusLine.Fields));
        if (statusLine.Rules.Count > 0)
        {
            text.Append("\nRules  ");
            text.Append(string.Join(' ', statusLine.Rules.Select(rule =>
                rule.Keep ? rule.Field + " keep" : $"{rule.Field} hideBelow {rule.HideBelow}")));
        }

        if (statusLine.DropOrder.Count > 0)
        {
            text.Append("\nHide first  ");
            text.Append(string.Join(' ', statusLine.DropOrder));
        }

        text.Append("\nAvailable  ");
        text.Append(string.Join(' ', StatusLineSettings.AvailableFields));
        var plugins = host.PluginStatusFields;
        if (plugins.Count > 0)
        {
            text.Append("\nPlugins");
            foreach (var field in plugins)
            {
                text.Append('\n');
                text.Append(field.Name);
                text.Append("  ");
                text.Append(field.DirectoryName);
                if (!string.IsNullOrWhiteSpace(field.Description))
                {
                    text.Append("  ");
                    text.Append(field.Description);
                }
            }
        }

        var unavailable = statusLine.Fields
            .Where(field => !StatusLineSettings.AvailableFields.Contains(field, StringComparer.Ordinal)
                && !plugins.Any(plugin => plugin.Name == field))
            .ToList();
        if (unavailable.Count > 0)
        {
            text.Append("\nUnavailable  ");
            text.Append(string.Join(' ', unavailable));
        }

        return text.ToString();
    }

    private static bool TryParseToggle(string argument, out bool enabled)
    {
        enabled = false;
        var value = argument.Trim();
        if (value.Equals("on", StringComparison.OrdinalIgnoreCase)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            enabled = true;
            return true;
        }

        return value.Equals("off", StringComparison.OrdinalIgnoreCase)
            || value.Equals("false", StringComparison.OrdinalIgnoreCase);
    }
}
