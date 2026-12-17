using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Children;
using CrystalCode.Engine.Tests.Sessions;
using CrystalCode.Engine.Tools.Todos;

using Xunit;

namespace CrystalCode.Engine.Tests.Approvals;

public sealed class ChildApprovalPromptTests
{
    [Fact]
    public async Task Notifications_PublishLabeledEventsAndPreserveApprovalDecisions()
    {
        var inner = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var recorded = new RecordingSessionObserver();
        var events = new SessionEvents(recorded, new SessionRecall());
        var child = new ChildSessionDocument { Id = "child-one", Agent = "explore", Label = "research" };
        var invocation = Guid.NewGuid();
        events.EnterChild(new ChildTurnObserver(child, invocation, true, new TodoList(),
            new ChildSessionStore(), events, new SessionUsage(events)));
        using var gate = new SemaphoreSlim(1, 1);
        var prompt = new ChildApprovalPrompt(inner, events, gate);
        var call = new ToolCall("read-one", "read", "{}", ToolInputKind.Json);
        var classification = new ToolClassification(Risk.Read, Authority.Workspace, "Read notes");

        prompt.NotifyReviewing(call, ApprovalReviewStage.Extended);
        prompt.NotifyPassed(call, classification, ApprovalPassReason.Review);
        var result = await prompt.AskAsync(call, classification);

        var received = recorded.Events.Cast<ChildEventReceived>().ToArray();
        Assert.All(received, value => Assert.Equal(invocation, value.InvocationId));
        var reviewing = Assert.IsType<ApprovalReviewing>(received[0].Event);
        Assert.Same(call, reviewing.Call);
        Assert.Same(ApprovalReviewStage.Extended, reviewing.Stage);
        var passed = Assert.IsType<ApprovalPassed>(received[1].Event);
        Assert.Equal("Child explore / research / child-one: Read notes", passed.Classification.Summary);
        Assert.Same(ApprovalPassReason.Review, passed.Reason);
        Assert.Same(ApprovalChoice.Deny, result);
        Assert.Equal(1, inner.Count);
        Assert.Equal(1, inner.PassCount);
        Assert.Equal(1, inner.ReviewCount);
        Assert.Equal(passed.Classification, inner.LastClassification);
        Assert.Equal("Read notes", classification.Summary);
    }
}
