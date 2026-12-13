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
    public async Task Click_NormalTranscript_DoesNotSelectOrCopyMessages()
    {
        using var renderer = Create();
        renderer.WriteHistory([new ChatMessage(ChatRole.User, "prompt"), new ChatMessage(ChatRole.Assistant, Markdown)]);
        renderer.SeedComposer("draft");
        var rows = renderer.TranscriptRows(80, 20).ToArray();
        var row = Array.FindIndex(rows, line => line.Plain.Contains("Title"));
        Assert.True(row >= 0);
        var prompt = Array.FindIndex(rows, line => line.Plain.Contains("prompt"));
        Assert.True(prompt >= 0);
        foreach (var index in new[] { row, row, prompt, prompt })
        {
            await Click(renderer, index);
            Assert.DoesNotContain(renderer.TranscriptRows(80, 20), line => line.Plain.StartsWith('▌'));
        }
        Assert.Empty(_copies);
        Assert.Contains("draft", renderer.ProjectComposer(80, 8).Lines[0].Plain);
    }

    [Fact]
    public async Task Click_ExplicitCopyMode_SwitchesMessageAndCopiesOnConfirmation()
    {
        using var renderer = Create();
        renderer.WriteHistory([new ChatMessage(ChatRole.User, "**prompt**"), new ChatMessage(ChatRole.Assistant, Markdown)]);
        renderer.TranscriptRows(80, 20);
        renderer.SeedComposer("/copy select");
        await Press(renderer, ConsoleKey.Enter);
        var rows = renderer.TranscriptRows(80, 20).ToArray();
        var prompt = Array.FindIndex(rows, line => line.Plain.Contains("prompt"));
        Assert.True(prompt >= 0);
        await Click(renderer, prompt);
        Assert.Empty(_copies);
        Assert.StartsWith("▌", renderer.TranscriptRows(80, 20)[prompt].Plain);
        await Click(renderer, prompt);
        Assert.Equal("**prompt**", Assert.Single(_copies));
        await Click(renderer, prompt);
        Assert.DoesNotContain(renderer.TranscriptRows(80, 20), line => line.Plain.StartsWith('▌'));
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

    [Fact]
    public async Task Drag_List_KeepsHighlightUntilHighlightClickAndRestoresSource()
    {
        using var renderer = Create();
        renderer.WriteHistory([new ChatMessage(ChatRole.Assistant, "intro\r\n- **你好** [site]\r\n- next\r\nend")]);
        renderer.SeedComposer("draft");
        var rows = renderer.TranscriptRows(80, 20).ToArray();
        var row = Array.FindIndex(rows, line => line.Plain.Contains("你好"));
        await Mouse(renderer, 4, row, "0");
        await Mouse(renderer, 7, row + 1, "32");
        await Mouse(renderer, 7, row + 1, "0", release: true);
        Assert.Empty(_copies);
        var marked = renderer.TranscriptRows(80, 20);
        Assert.Contains("[reverse]你好", marked[row].Markup);
        Assert.Contains("[reverse]next", marked[row + 1].Markup);
        _ = new Spectre.Console.Markup(marked[row].Markup);
        await Mouse(renderer, 10, row, "2");
        Assert.Empty(_copies);
        await Mouse(renderer, 5, row, "0");
        await Mouse(renderer, 5, row, "0", release: true);
        Assert.Equal("- **你好** [site]\r\n- next", Assert.Single(_copies));
        Assert.DoesNotContain("[reverse]", renderer.TranscriptRows(80, 20)[row].Markup);
        Assert.Contains("draft", renderer.ProjectComposer(80, 8).Lines[0].Plain);
    }

    [Fact]
    public async Task Drag_UserCard_BackwardsAcrossSoftWrap_PreservesGraphemes()
    {
        using var renderer = Create();
        renderer.WriteHistory([new ChatMessage(ChatRole.User, new string('x', 32) + "你好e\u0301abc")]);
        var rows = renderer.TranscriptRows(40, 20).ToArray();
        var row = Array.FindIndex(rows, line => line.Plain.Contains("你"));
        await Mouse(renderer, 6, row + 1, "0");
        await Mouse(renderer, 37, row, "32");
        await Mouse(renderer, 37, row, "0", release: true);
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal("你好e\u0301", Assert.Single(_copies));
    }

    [Fact]
    public async Task Range_Keyboard_MovesBetweenMessagesAndSupportsShiftAndMarking()
    {
        using var renderer = Create();
        renderer.WriteHistory([new ChatMessage(ChatRole.User, "xyz"), new ChatMessage(ChatRole.Assistant, "**你好**abc")]);
        renderer.TranscriptRows(80, 20);
        renderer.SeedComposer("/copy range");
        await Press(renderer, ConsoleKey.Enter);
        Assert.Null(await renderer.DispatchBurstAsync([new ConsoleKeyInfo(' ', default, false, false, false)],
            _ => false, default, checkSize: false));
        await Press(renderer, ConsoleKey.RightArrow);
        await Press(renderer, ConsoleKey.RightArrow);
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal("**你好**", Assert.Single(_copies));
        renderer.SeedComposer("/copy range");
        await Press(renderer, ConsoleKey.Enter);
        await Press(renderer, ConsoleKey.UpArrow);
        await Press(renderer, ConsoleKey.DownArrow);
        Assert.Contains("[reverse]你", renderer.TranscriptRows(80, 20)[19].Markup);
        await Press(renderer, ConsoleKey.UpArrow);
        await Press(renderer, ConsoleKey.RightArrow);
        await Press(renderer, ConsoleKey.RightArrow, shift: true);
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal(["**你好**", "y"], _copies);
    }

    [Fact]
    public async Task Drag_EscapeCancelsWithoutSubmittingDraft()
    {
        using var renderer = Create();
        renderer.WriteHistory([new ChatMessage(ChatRole.Assistant, "some text")]);
        renderer.SeedComposer("draft");
        renderer.TranscriptRows(80, 20);
        await Mouse(renderer, 2, 19, "0");
        await Mouse(renderer, 5, 19, "32");
        await Mouse(renderer, 5, 19, "0", release: true);
        await Press(renderer, ConsoleKey.Escape);
        await Mouse(renderer, 5, 19, "2");
        Assert.Empty(_copies);
        Assert.Contains("draft", renderer.ProjectComposer(80, 8).Lines[0].Plain);
        Assert.DoesNotContain("[reverse]", renderer.TranscriptRows(80, 20)[19].Markup);
    }

    [Theory]
    [InlineData("before\n```cs\n\tvar n = 1;\n```\nafter", "var", 8, 10, "var")]
    [InlineData("| A | B |\n| --- | --- |\n| **left** | right |", "left", 2, 5, "**left**")]
    [InlineData("> **中文** and text", "中文", 4, 7, "> **中文**")]
    [InlineData("some **bold** text", "bold", 8, 9, "ol")]
    public async Task Drag_RenderedMarkdown_UsesSourceOffsets(string markdown, string find, int start, int end, string expected)
    {
        using var renderer = Create();
        renderer.WriteHistory([new ChatMessage(ChatRole.Assistant, markdown)]);
        var rows = renderer.TranscriptRows(80, 20).ToArray();
        var row = Array.FindIndex(rows, line => line.Plain.Contains(find));
        Assert.True(row >= 0);
        await Mouse(renderer, start, row, "0");
        await Mouse(renderer, end, row, "32");
        await Mouse(renderer, end, row, "0", release: true);
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal(expected, Assert.Single(_copies));
    }

    [Fact]
    public async Task Drag_MotionAlongEdge_PreservesScrollDeadline()
    {
        using var renderer = Create();
        var text = string.Join("\n", Enumerable.Range(1, 40).Select(i => $"- line {i}"));
        renderer.WriteHistory([new ChatMessage(ChatRole.Assistant, text)]);
        renderer.TranscriptRows(80, 10);
        await Mouse(renderer, 5, 4, "0");
        await Mouse(renderer, 5, 0, "32");
        var now = Environment.TickCount64 + 1000;
        Assert.True(renderer.ScrollDrag(now));
        await Mouse(renderer, 6, 0, "32");
        Assert.False(renderer.ScrollDrag(now));
        Assert.True(renderer.ScrollDrag(now + 100));
        await Mouse(renderer, 6, 0, "0", release: true);
        Assert.False(renderer.ScrollDrag(now + 200));
    }

    [Fact]
    public async Task Range_SelectAll_StopsAtFoldedPreview()
    {
        using var renderer = Create();
        var lines = Enumerable.Range(1, 40).Select(i => $"line {i}").ToArray();
        renderer.WriteHistory([new ChatMessage(ChatRole.User, string.Join("\n", lines))]);
        renderer.TranscriptRows(80, 26);
        renderer.SeedComposer("/copy range");
        await Press(renderer, ConsoleKey.Enter);
        Assert.Null(await renderer.DispatchBurstAsync([new ConsoleKeyInfo('\u0001', ConsoleKey.A, false, false, true)],
            _ => false, default, checkSize: false));
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal(string.Join("\n", lines.Take(16)), Assert.Single(_copies));
    }

    private static async Task Mouse(SessionRenderer renderer, int column, int row, string button, bool release = false)
    {
        var report = $"\u001b[<{button};{column + 1};{row + 1}{(release ? 'm' : 'M')}";
        Assert.Null(await renderer.DispatchBurstAsync(report.Select(c => new ConsoleKeyInfo(c, default, false, false, false)).ToArray(),
            _ => false, default, checkSize: false));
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

    private static async Task Press(SessionRenderer renderer, ConsoleKey key, bool shift = false) =>
        Assert.Null(await renderer.DispatchBurstAsync([new ConsoleKeyInfo('\0', key, shift, false, false)],
            _ => false, default, checkSize: false));

    private static async Task Click(SessionRenderer renderer, int row)
    {
        var click = $"\u001b[<0;6;{row + 1}M";
        Assert.Null(await renderer.DispatchBurstAsync(click.Select(c => new ConsoleKeyInfo(c, default, false, false, false)).ToArray(),
            _ => false, default, checkSize: false));
    }
}
