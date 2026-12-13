using Crystal;
using Crystal.Chat;
using Crystal.Tools;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Terminal;
using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class MessageCopyTests
{
    private const string Markdown = "# Title\r\n\r\n**你好** [site](https://example.com)  \r\n\r\n```cs\r\n\tvar n = 1;\r\n```\r\n";
    private readonly List<string> _copies = [];

    [Fact]
    public async Task Copy_LatestAssistant_SkipsToolsAndKeepsOriginalMarkdown()
    {
        using var renderer = Create();
        renderer.WriteHistory([
            new ChatMessage(ChatRole.Assistant, "older"),
            new ChatMessage(ChatRole.Assistant, Markdown),
            JsonToolCall("a", "read", "{}"),
            new ToolResult("a", "tool body", ToolResultStatus.Success),
            new ChatMessage(ChatRole.User, "more")
        ]);
        renderer.SeedComposer("/copy ");
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal(Markdown, Assert.Single(_copies));
        Assert.DoesNotContain("/copy", renderer.ProjectComposer(80, 8).Lines[0].Plain);
    }

    [Fact]
    public async Task Copy_StreamedReply_PreservesSplitLineEndings()
    {
        using var renderer = Create();
        renderer.BeginTurn();
        var split = Markdown.IndexOf('\r') + 1;
        renderer.OnStreamEvent(new ChatTextDelta(0, 0, ChatRole.Assistant, Markdown[..split]));
        renderer.OnStreamEvent(new ChatTextDelta(0, 0, ChatRole.Assistant, Markdown[split..]));
        renderer.OnModelRoundClosed();
        renderer.SeedComposer("/copy");
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal(Markdown, Assert.Single(_copies));
    }

    [Fact]
    public async Task Select_FoldedUserMessage_CopiesAllLinesAndPreservesPreview()
    {
        using var renderer = Create();
        var prompt = string.Join("\n", Enumerable.Range(1, 40).Select(i => $"**line {i}**"));
        renderer.WriteHistory([new ChatMessage(ChatRole.User, prompt), new ChatMessage(ChatRole.Assistant, Markdown)]);
        renderer.TranscriptRows(80, 26);
        renderer.SeedComposer("/copy select");
        await Press(renderer, ConsoleKey.Enter);
        await Press(renderer, ConsoleKey.UpArrow);
        var selected = renderer.TranscriptRows(80, 26);
        Assert.Contains(selected, line => line.Plain.StartsWith("▌") && line.Plain.Contains("16 of 40"));
        Assert.DoesNotContain(selected, line => line.Plain.Contains("line 40"));
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal(prompt, Assert.Single(_copies));
    }

    [Fact]
    public async Task Click_ConfirmAndCancel_LeaveDraftUntouched()
    {
        using var renderer = Create();
        renderer.WriteHistory([new ChatMessage(ChatRole.User, "prompt"), new ChatMessage(ChatRole.Assistant, Markdown)]);
        renderer.SeedComposer("draft");
        var rows = renderer.TranscriptRows(80, 20).ToArray();
        var row = Array.FindIndex(rows, line => line.Plain.Contains("Title"));
        Assert.True(row >= 0);
        await Click(renderer, row);
        Assert.Empty(_copies);
        await Press(renderer, ConsoleKey.Escape);
        await Click(renderer, row);
        await Click(renderer, row);
        Assert.Equal(Markdown, Assert.Single(_copies));
        Assert.Contains("draft", renderer.ProjectComposer(80, 8).Lines[0].Plain);
    }

    [Fact]
    public async Task Browse_KeyboardOnly_CopiesUserTextWithoutAttachmentLabels()
    {
        using var renderer = Create();
        var content = new SessionContent([new SessionTextPart("before "), new SessionAttachmentPart(ResourceKind.Image, 1),
            new SessionTextPart("after")]);
        new SessionProjection(renderer).OnEvent(new UserMessageSent("legacy") { Content = content });
        renderer.TranscriptRows(80, 16);
        await Press(renderer, ConsoleKey.F5);
        await Press(renderer, ConsoleKey.C);
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal("before after", Assert.Single(_copies));
    }

    [Fact]
    public async Task Copy_NoReplyOrNewHistory_DoesNotWriteOrSubmit()
    {
        using var renderer = Create();
        renderer.WriteUser("prompt");
        renderer.SeedComposer("/copy");
        await Press(renderer, ConsoleKey.Enter);
        renderer.SeedComposer("/copy select");
        await Press(renderer, ConsoleKey.Enter);
        renderer.ClearConversation();
        renderer.SeedComposer("/copy");
        await Press(renderer, ConsoleKey.Enter);
        Assert.Empty(_copies);
    }

    private SessionRenderer Create()
    {
        var renderer = new SessionRenderer();
        renderer.LoadLayout(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        renderer.SetSlashCommands(SlashOptionMap.From(Array.Empty<SlashCompletion>()));
        renderer.CopyTextAsync = (text, _) =>
        {
            _copies.Add(text);
            return Task.FromResult(true);
        };
        return renderer;
    }

    private static async Task Press(SessionRenderer renderer, ConsoleKey key) =>
        Assert.Null(await renderer.DispatchBurstAsync([new ConsoleKeyInfo('\0', key, false, false, false)],
            _ => false, default, checkSize: false));

    private static async Task Click(SessionRenderer renderer, int row)
    {
        var click = $"\u001b[<0;6;{row + 1}M";
        Assert.Null(await renderer.DispatchBurstAsync(click.Select(c => new ConsoleKeyInfo(c, default, false, false, false)).ToArray(),
            _ => false, default, checkSize: false));
    }
}
