namespace CrystalCode.Engine.Tools.Questions.Interfaces;

/// <summary>Retains the originating tool call identity when the tool knows it.</summary>
internal interface ICallQuestionPrompt : IUserPrompt
{
    ValueTask<QuestionResponse> AskAsync(
        string callId,
        IReadOnlyList<UserQuestion> questions,
        CancellationToken cancellationToken);
}
