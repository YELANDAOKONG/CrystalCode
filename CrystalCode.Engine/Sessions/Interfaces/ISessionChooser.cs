using CrystalCode.Engine.Home;

namespace CrystalCode.Engine.Sessions.Interfaces;
/// <summary>
/// Lets the operator choose one saved session. A front end supplies the surface.
/// </summary>
public interface ISessionChooser
{
    /// <summary>
    /// Returns the chosen session id, or null when the operator declines.
    /// When <paramref name="listWorkspace"/> is true, the surface shows each
    /// session's workspace. The move callback returns an error or null on success.
    /// Probe only other sessions with <paramref name="isLocked"/>. A result is
    /// advisory and never replaces the lock acquired on resume or move.
    /// </summary>
    Task<string?> ChooseAsync(
        IReadOnlyList<SessionSummary> sessions,
        string? currentId,
        bool listWorkspace,
        Func<string, bool> isLocked,
        Func<string, SessionCategory?, string?> move,
        CancellationToken cancellationToken);
}
