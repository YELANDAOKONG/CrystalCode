using CrystalCode.Engine.Events;
using CrystalCode.Engine.Events.Interfaces;
using CrystalCode.Engine.Sessions;
using CrystalCode.Run.Interfaces;

namespace CrystalCode.Run;

internal sealed class RunObserver(IRunLog log) : ISessionObserver
{
    public TurnStopReason? StopReason { get; private set; }

    public void OnEvent(SessionEvent sessionEvent)
    {
        switch (sessionEvent)
        {
            case TurnStarted:
                StopReason = null;
                break;
            case TurnFinished finished:
                StopReason = finished.Result.StopReason;
                break;
        }

        log.OnEvent(sessionEvent);
    }
}
