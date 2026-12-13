using CrystalCode.Display.Shell;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Terminal;

/// <summary>Opens the same saved-session page inside a running session and at startup.</summary>
internal sealed class SessionPicker(SessionRenderer renderer) : ISessionChooser
{
    public Task<string?> ChooseAsync(
        IReadOnlyList<SessionSummary> sessions,
        string? currentId,
        bool listWorkspace,
        Func<string, bool> isLocked,
        Func<string, SessionCategory?, string?> move,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (sessions.Count == 0)
        {
            return Task.FromResult<string?>(null);
        }

        var options = sessions.Select(static session => new ResumeOption(
            session.Id,
            session.Title,
            session.Preview,
            session.Workspace,
            session.UpdatedUtc,
            session.UserTurns,
            Group(session.Category),
            Group(session.DefaultCategory))).ToArray();
        return renderer.ReadResumePickerAsync(new ResumePicker(options, currentId, listWorkspace), isLocked,
            (id, group) => move(id, group switch
            {
                ResumeGroup.Interactive => SessionCategory.Interactive,
                ResumeGroup.Automation => SessionCategory.Automation,
                ResumeGroup.Archived => SessionCategory.Archived,
                _ => null
            }), cancellationToken);

        static ResumeGroup Group(SessionCategory category) => category switch
        {
            SessionCategory.Automation => ResumeGroup.Automation,
            SessionCategory.Archived => ResumeGroup.Archived,
            _ => ResumeGroup.Interactive
        };
    }
}
