using CrystalCode.Engine.Events.Interfaces;

namespace CrystalCode.Run.Interfaces;

/// <summary>Projects a task run onto stdout.</summary>
internal interface IRunLog : ISessionObserver
{
    void BindSession(string sessionId);

    void Finish(RunResult result);
}
