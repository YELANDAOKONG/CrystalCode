using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Sessions;

internal sealed record SideQuestionTurn(
    long Generation,
    string Question,
    IReadOnlyList<SideExchange> Prior,
    CancellationToken CancellationToken);
