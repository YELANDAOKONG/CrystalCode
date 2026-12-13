using CrystalCode.Display.Composer;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Exports;
using CrystalCode.Terminal;

using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class SlashOptionMapTests
{
    [Fact]
    public void From_CopySelect_IsOnlyOfferedAtTopLevel()
    {
        var commands = SlashOptionMap.From(SlashMenu.Create(null));
        Assert.Equal("/copy range ", SlashPicker.Create("/copy ra", commands)?.CompletedText);
        Assert.Equal("/copy select ", SlashPicker.Create("/copy se", commands)?.CompletedText);
        Assert.DoesNotContain(commands.SelectMany(option => option.ArgumentOptions), option => option.Name == "copy");
    }

    [Fact]
    public void From_KeepsNestedAndTrailingArguments()
    {
        var export = Assert.Single(ExportCompletions.All, option => option.Name == "markdown");

        var mapped = SlashOptionMap.From(export);

        Assert.Equal(["markdown", "md"], mapped.Keys);
        Assert.True(mapped.ArgumentsOptional);
        Assert.Equal("--system", Assert.Single(mapped.ArgumentOptions).Name);
        Assert.Equal("--system", Assert.Single(mapped.TrailingArgumentOptions).Name);
    }

    [Fact]
    public void Title_CompletesAsACommandAndOffersNoTopicSubcommands()
    {
        var commands = SlashMenu.Create(null).Select(SlashOptionMap.From).ToArray();

        var picker = SlashPicker.Create("/tit", commands);

        Assert.NotNull(picker);
        Assert.Equal("/title ", picker.CompletedText);
        Assert.Null(SlashPicker.Create("/title cl", commands));
    }

    [Fact]
    public void From_AddsTheTerminalPursueInspectorCompletion()
    {
        var commands = SlashOptionMap.From(SlashMenu.Create(null));
        var picker = SlashPicker.Create("/pursue vi", commands);
        Assert.NotNull(picker);
        Assert.Equal("/pursue view ", picker.CompletedText);
    }

    [Fact]
    public void From_ToolPolicyCompletesThroughThePicker()
    {
        var menu = new SlashCompletion("tools", "tools", ["tools"], ToolCompletions.All);

        var picker = SlashPicker.Create("/tools home a", [SlashOptionMap.From(menu)]);

        Assert.NotNull(picker);
        Assert.Equal("/tools home author ", picker.CompletedText);
    }
}
