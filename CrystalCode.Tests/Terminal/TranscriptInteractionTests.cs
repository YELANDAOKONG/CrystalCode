using System.Text.Json;
using Crystal.Chat;
using Crystal.Reasoning;
using CrystalCode.Terminal;
using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class TranscriptInteractionTests
{
    [Fact]
    public async Task Dispatch_KeyboardAndClick_ToggleSameCardWithoutSubmittingDraft()
    {
        using var renderer = new SessionRenderer();
        renderer.LoadLayout(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        renderer.SeedComposer("draft");
        renderer.WriteHistory([new ChatReasoningItem(new ReasoningContent(
            [new ReasoningText("sample", ReasoningTextKind.Summary)]))]);
        string Frame() => string.Join("\n", renderer.TranscriptRows(80, 16).Select(line => line.Plain));
        Assert.DoesNotContain("sample", Frame());
        await Press(renderer, ConsoleKey.F5);
        var selected = Assert.Single(renderer.TranscriptRows(80, 16), line => line.Plain.StartsWith("› "));
        Assert.DoesNotContain("reverse", selected.Markup);
        await Press(renderer, ConsoleKey.Enter);
        Assert.Contains("sample", Frame());
        await Press(renderer, ConsoleKey.Escape);
        var header = Array.FindIndex(Frame().Split('\n'), line => line.Contains("▾"));
        Assert.True(header >= 0);
        var click = $"\u001b[<0;5;{header + 1}M";
        Assert.Null(await renderer.DispatchBurstAsync(click.Select(c => new ConsoleKeyInfo(c, default, false, false, false)).ToArray(),
            _ => false, default, checkSize: false));
        Assert.DoesNotContain("sample", Frame());
        Assert.Contains("draft", renderer.ProjectComposer(80, 8).Lines[0].Plain);
    }

    [Fact]
    public void LoadLayout_OldWidthSetting_KeepsWideComposerAndUserCardLeftAligned()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "transcript.json"), """{"fullWidth":false}""");
            using var renderer = new SessionRenderer();
            renderer.LoadLayout(root.FullName);
            renderer.SeedComposer("draft");
            Assert.StartsWith("Work", renderer.ProjectComposer(180, 8).Lines[0].Plain);
            renderer.WriteHistory([new ChatMessage(ChatRole.User, string.Join("\n", Enumerable.Repeat("preview", 57)))]);
            var rows = renderer.TranscriptRows(178, 20);
            Assert.Single(rows, row => row.Plain.Contains("You · 16 of 57 lines"));
            Assert.Single(rows, row => row.Plain.Contains('╭'));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task Dispatch_LayoutMenu_SavesWebDefaultsAndCyclesGrouping()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var renderer = new SessionRenderer();
            renderer.LoadLayout(root.FullName);
            await Press(renderer, ConsoleKey.F4);
            await Press(renderer, ConsoleKey.RightArrow);
            await Press(renderer, ConsoleKey.Escape);
            using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "transcript.json")));
            var values = file.RootElement;
            Assert.Equal("each", values.GetProperty("toolGrouping").GetString());
            Assert.Equal("done", values.GetProperty("process").GetString());
            Assert.Equal("done", values.GetProperty("thinking").GetString());
            Assert.Equal("done", values.GetProperty("tools").GetString());
            Assert.False(values.GetProperty("reopenPrevious").GetBoolean());
            Assert.Equal(16, values.GetProperty("preview").GetInt32());
            Assert.True(values.GetProperty("fadeIn").GetBoolean());
            Assert.False(values.TryGetProperty("fullWidth", out _));
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static async Task Press(SessionRenderer renderer, ConsoleKey key) =>
        Assert.Null(await renderer.DispatchBurstAsync([new ConsoleKeyInfo('\0', key, false, false, false)],
            _ => false, default, checkSize: false));
}
