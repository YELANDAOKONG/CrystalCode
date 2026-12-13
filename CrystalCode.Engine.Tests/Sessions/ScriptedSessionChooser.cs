using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Tests.Sessions;

internal sealed class ScriptedSessionChooser : ISessionChooser
{
    private readonly string? _choice;

    public ScriptedSessionChooser(string? choice)
    {
        _choice = choice;
    }

    public SessionCategory? MoveCurrentTo { get; init; }

    public int Calls { get; private set; }

    public bool ListWorkspace { get; private set; }

    public IReadOnlyList<SessionSummary> LastSessions { get; private set; } = [];

    public Task<string?> ChooseAsync(
        IReadOnlyList<SessionSummary> sessions,
        string? currentId,
        bool listWorkspace,
        Func<string, bool> isLocked,
        Func<string, SessionCategory?, string?> move,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        cancellationToken.ThrowIfCancellationRequested();
        if (MoveCurrentTo is { } category && currentId is not null && move(currentId, category) is { } error)
        {
            throw new InvalidOperationException(error);
        }

        Calls++;
        ListWorkspace = listWorkspace;
        LastSessions = sessions;
        return Task.FromResult(_choice);
    }
}
