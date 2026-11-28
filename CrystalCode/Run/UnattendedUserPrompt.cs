using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Questions;
using CrystalCode.Engine.Tools.Questions.Interfaces;

namespace CrystalCode.Run;

/// <summary>
/// Dismisses the built-in question tool. There is no operator to answer it.
/// </summary>
internal sealed class UnattendedUserPrompt : IUserPrompt
{
    private int _dismissed;

    public int Dismissed => Volatile.Read(ref _dismissed);

    public ValueTask<QuestionResponse> AskAsync(
        IReadOnlyList<UserQuestion> questions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(questions);
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _dismissed);
        return ValueTask.FromResult(new QuestionResponse([], true, IsUnavailable: true));
    }
}
