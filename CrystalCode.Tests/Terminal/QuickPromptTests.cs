using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Terminal;

using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class QuickPromptTests
{
    [Fact]
    public async Task Fill_InsertsAtCursorAndKeepsImageProvenance()
    {
        using var renderer = Create();
        renderer.SeedComposer("ab");
        await Press(renderer, ConsoleKey.LeftArrow);
        renderer.PasteAttachmentsAsync = _ => Task.FromResult<IReadOnlyList<SessionAttachmentPart>>([new(ResourceKind.Image, 7)]);
        await renderer.DispatchBurstAsync([new('\u0016', ConsoleKey.V, false, false, true)],
            _ => false, CancellationToken.None, checkSize: false);
        await Press(renderer, ConsoleKey.F6);
        Assert.Null(await Press(renderer, ConsoleKey.Enter));
        var submitted = Assert.IsType<SessionContent>(await Press(renderer, ConsoleKey.Enter));
        Assert.Collection(submitted.Parts,
            part => Assert.Equal(new SessionTextPart("a"), part),
            part => Assert.Equal(new SessionAttachmentPart(ResourceKind.Image, 7), part),
            part => Assert.Equal(new SessionTextPart("中文\n第二行b"), part));
    }

    [Fact]
    public async Task Send_LeavesDraftAndCancelLeavesItUnchanged()
    {
        using var renderer = Create();
        renderer.SeedComposer("draft");
        await Press(renderer, ConsoleKey.F6);
        await Press(renderer, ConsoleKey.Tab);
        Assert.Equal("中文\n第二行", (await Press(renderer, ConsoleKey.Enter))?.Text);
        await Press(renderer, ConsoleKey.F6);
        await Press(renderer, ConsoleKey.Escape);
        Assert.Equal("draft", (await Press(renderer, ConsoleKey.Enter))?.Text);
    }

    [Fact]
    public async Task Send_PreservesDraftImageAndReopeningDefaultsToFill()
    {
        using var renderer = Create();
        renderer.SeedComposer("draft");
        renderer.PasteAttachmentsAsync = _ => Task.FromResult<IReadOnlyList<SessionAttachmentPart>>([new(ResourceKind.Image, 7)]);
        await renderer.DispatchBurstAsync([new('\u0016', ConsoleKey.V, false, false, true)],
            _ => false, CancellationToken.None, checkSize: false);
        await Press(renderer, ConsoleKey.F6);
        await Press(renderer, ConsoleKey.Tab);
        Assert.Equal("中文\n第二行", (await Press(renderer, ConsoleKey.Enter))?.Text);
        await Press(renderer, ConsoleKey.F6);
        Assert.Null(await Press(renderer, ConsoleKey.Enter));
        var submitted = Assert.IsType<SessionContent>(await Press(renderer, ConsoleKey.Enter));
        Assert.Collection(submitted.Parts,
            part => Assert.Equal(new SessionTextPart("draft"), part),
            part => Assert.Equal(new SessionAttachmentPart(ResourceKind.Image, 7), part),
            part => Assert.Equal(new SessionTextPart("中文\n第二行"), part));
    }

    [Fact]
    public async Task F6_DoesNotLoadDuringModalOrPause()
    {
        using var renderer = Create();
        renderer.LoadQuickPromptsAsync = _ => throw new InvalidOperationException("Unexpected load");
        renderer.SetOverlay(["approval"]);
        await Press(renderer, ConsoleKey.F6);
        renderer.ClearOverlay();
        renderer.PauseComposer();
        await Press(renderer, ConsoleKey.F6);
        renderer.ResumeComposer();
    }

    [Fact]
    public async Task RawF6_OpensPicker()
    {
        using var renderer = Create();
        var burst = "\u001b[17~".Select(ch => new ConsoleKeyInfo(ch, default, false, false, false)).ToArray();
        await renderer.DispatchBurstAsync(burst, _ => false, CancellationToken.None, checkSize: false);
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal("中文\n第二行", (await Press(renderer, ConsoleKey.Enter))?.Text);
    }

    private static SessionRenderer Create() => new()
    {
        LoadQuickPromptsAsync = _ => Task.FromResult(new QuickPromptCatalog("shortcuts",
            [new QuickPrompt("test", "中文\n第二行")]))
    };

    private static Task<SessionContent?> Press(SessionRenderer renderer, ConsoleKey key) =>
        renderer.DispatchBurstAsync([new('\0', key, false, false, false)],
            _ => false, CancellationToken.None, checkSize: false);
}
