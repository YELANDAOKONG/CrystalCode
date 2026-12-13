using CrystalCode.Display.Paint;
using CrystalCode.Display.Transcript;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Terminal;

public sealed partial class SessionRenderer
{
    private static readonly SettingsPage VisibilityPage = new("Content visibility",
        "Up/Down select    Left off    Right on    Space/Click toggle    Esc close", 7,
        (0, "Tool activity"), (4, "Reasoning"), (5, "Approval and review"));

    private string? _visibilityError;
    private (VerboseTarget Target, bool Enabled)? _pendingVisibility;
    internal Action<VerboseTarget, bool>? SetVisibility { get; set; }

    private (VerboseTarget Target, bool Enabled, string Label, string Hint) VisibilityOption(int row) => row switch
    {
        0 => (VerboseTarget.Calls, _log.VerboseCalls, "Tool calls", "Show tool names and call arguments."),
        1 => (VerboseTarget.Results, _log.VerboseResults, "Successful results", "Show successful results. Errors always remain visible."),
        2 => (VerboseTarget.Tools, _log.VerboseTools, "Tool details", _log.VerboseResults
            ? "Show results from tools such as read and search." : "Saved preference. Enable successful results to use it."),
        3 => (VerboseTarget.Commands, _log.VerboseCommands, "Command output", _log.VerboseResults
            ? "Show full command output instead of a compact summary." : "Saved preference. Enable successful results to use it."),
        4 => (VerboseTarget.Thinking, _log.VerboseThinking, "Thinking", "Show live and saved thinking panels."),
        5 => (VerboseTarget.Approvals, _log.VerboseApprovals, "Auto-approvals", "Show calls allowed by policy or a grant."),
        6 => (VerboseTarget.Review, _log.VerboseReview, "Review decisions", "Show calls allowed by review or extended review."),
        _ => throw new ArgumentOutOfRangeException(nameof(row))
    };

    internal IReadOnlyList<PaintLine> PaintVisibility(int width, int height)
    {
        var items = Enumerable.Range(0, VisibilityPage.Count).Select(index =>
        {
            var option = VisibilityOption(index);
            return (option.Label, option.Enabled ? "On" : "Off", option.Hint);
        }).ToArray();
        return VisibilityPage.Paint(items, _menuRow, width, height, _visibilityError);
    }

    private void ChangeVisibility(ConsoleKey key)
    {
        var option = VisibilityOption(_menuRow);
        var enabled = key switch
        {
            ConsoleKey.LeftArrow => false,
            ConsoleKey.RightArrow => true,
            _ => !option.Enabled
        };
        if (enabled == option.Enabled)
        {
            return;
        }
        _pendingVisibility = (option.Target, enabled);
    }

    // SetVerbose publishes preferences back to the renderer under the engine event lock.
    private void PersistVisibility(VerboseTarget target, bool enabled)
    {
        string? error = null;
        try
        {
            SetVisibility?.Invoke(target, enabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "Cannot save visibility settings.";
        }
        lock (_gate)
        {
            _visibilityError = error;
            PaintUnlocked(force: true);
        }
    }
}
