using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SessionCommandTests
{
    [Theory]
    [InlineData("/help", SessionVerb.Help)]
    [InlineData("/plan", SessionVerb.Plan)]
    [InlineData("/mode audit", SessionVerb.Mode)]
    [InlineData("/approval review", SessionVerb.Approval)]
    [InlineData("/thinking high", SessionVerb.Thinking)]
    [InlineData("/context 272k", SessionVerb.Context)]
    [InlineData("/think off", SessionVerb.Thinking)]
    [InlineData("/effort low", SessionVerb.Thinking)]
    [InlineData("/resume", SessionVerb.Resume)]
    [InlineData("/retry", SessionVerb.Retry)]
    [InlineData("/quit", SessionVerb.Quit)]
    [InlineData("/new", SessionVerb.Clear)]
    [InlineData("/continue", SessionVerb.Resume)]
    [InlineData("/fork", SessionVerb.Fork)]
    [InlineData("/fork abc123", SessionVerb.Fork)]
    [InlineData("/sessions", SessionVerb.Sessions)]
    [InlineData("/sessions all", SessionVerb.Sessions)]
    [InlineData("/compact", SessionVerb.Compact)]
    [InlineData("/model", SessionVerb.Model)]
    [InlineData("/promptset concise", SessionVerb.PromptSet)]
    [InlineData("/promptattach enable alpha", SessionVerb.PromptAttachment)]
    [InlineData("/prompts", SessionVerb.PromptSet)]
    [InlineData("/tokens", SessionVerb.Tokens)]
    [InlineData("/verbose", SessionVerb.Verbose)]
    [InlineData("/verbose tools off", SessionVerb.Verbose)]
    [InlineData("/export", SessionVerb.Export)]
    [InlineData("/export markdown", SessionVerb.Export)]
    [InlineData("/export json --system", SessionVerb.Export)]
    [InlineData("/statusline", SessionVerb.StatusLine)]
    [InlineData("/statusline on", SessionVerb.StatusLine)]
    [InlineData("/stats", SessionVerb.Stats)]
    [InlineData("/stats all 30d tools 5", SessionVerb.Stats)]
    [InlineData("/btw", SessionVerb.Btw)]
    [InlineData("/side why", SessionVerb.Btw)]
    [InlineData("/space", SessionVerb.Space)]
    [InlineData("/todos", SessionVerb.Todos)]
    [InlineData("/todo", SessionVerb.Todos)]
    [InlineData("/rules project off", SessionVerb.Rules)]
    [InlineData("/theme", SessionVerb.Theme)]
    [InlineData("/theme night", SessionVerb.Theme)]
    [InlineData("/notify", SessionVerb.Notify)]
    [InlineData("/notify test", SessionVerb.Notify)]
    [InlineData("/formatters", SessionVerb.Formatters)]
    [InlineData("/formatters disable prettier", SessionVerb.Formatters)]
    public void TryParse_RecognizesSlashVerbs(string input, SessionVerb verb)
    {
        var parsed = SessionCommand.TryParse(input, out var command);

        Assert.True(parsed);
        Assert.Equal(verb, command.Verb);
    }

    [Fact]
    public void TryParse_ReadsExportArgument()
    {
        SessionCommand.TryParse("/export markdown ./out.md --system", out var command);

        Assert.Equal(SessionVerb.Export, command.Verb);
        Assert.Equal("markdown ./out.md --system", command.Argument);
    }

    [Fact]
    public void TryParse_ReadsApprovalArgument()
    {
        SessionCommand.TryParse("/approval full", out var command);

        Assert.Equal(SessionVerb.Approval, command.Verb);
        Assert.Equal("full", command.Argument);
    }

    [Fact]
    public void TryParse_ReadsModelProviderAndSlashedId()
    {
        SessionCommand.TryParse(
            "/model openrouter anthropic/claude-sonnet-4",
            out var command);

        Assert.Equal(SessionVerb.Model, command.Verb);
        Assert.Equal("openrouter anthropic/claude-sonnet-4", command.Argument);
    }

    [Fact]
    public void TryParse_ReadsForkId()
    {
        SessionCommand.TryParse("/fork abc123", out var command);

        Assert.Equal(SessionVerb.Fork, command.Verb);
        Assert.Equal("abc123", command.Argument);
    }

    [Fact]
    public void TryParse_IgnoresPlainText()
    {
        Assert.False(SessionCommand.TryParse("fix the test", out _));
    }
}
