using System.Globalization;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Questions;
using CrystalCode.Engine.Tools.Questions.Interfaces;

namespace CrystalCode.Engine.Notifications;

/// <summary>
/// Sends the question notification while the operator is asked, for the
/// question tool and MCP elicitation alike.
/// </summary>
internal sealed class NotifyingUserPrompt(
    IUserPrompt inner, OperatorNotifier notifier, Action<string?> onUnavailable) : ICallQuestionPrompt
{
    public ValueTask<QuestionResponse> AskAsync(
        IReadOnlyList<UserQuestion> questions,
        CancellationToken cancellationToken = default) =>
        AskCoreAsync(null, questions, cancellationToken);

    public ValueTask<QuestionResponse> AskAsync(
        string callId,
        IReadOnlyList<UserQuestion> questions,
        CancellationToken cancellationToken) =>
        AskCoreAsync(callId, questions, cancellationToken);

    private async ValueTask<QuestionResponse> AskCoreAsync(
        string? callId,
        IReadOnlyList<UserQuestion> questions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(questions);
        var first = questions.Count > 0 ? questions[0] : null;
        var header = first?.Header ?? string.Empty;
        var question = first?.Text ?? string.Empty;
        var lead = string.IsNullOrWhiteSpace(question) ? header : question;
        using var pending = notifier.Begin(new OperatorNotice(
            OperatorNotifyEvent.Question,
            string.IsNullOrWhiteSpace(lead) ? "Question waiting." : "Question: " + lead,
            [
                new("HEADER", header),
                new("QUESTION", question),
                new("COUNT", questions.Count.ToString(CultureInfo.InvariantCulture))
            ]));
        var response = await inner.AskAsync(questions, cancellationToken);
        if (response.IsUnavailable)
        {
            onUnavailable(callId);
        }

        return response;
    }
}
