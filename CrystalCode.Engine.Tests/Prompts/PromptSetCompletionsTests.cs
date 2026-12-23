using CrystalCode.Engine.Prompts;

using Xunit;

namespace CrystalCode.Engine.Tests.Prompts;

public sealed class PromptSetCompletionsTests
{
    [Fact]
    public void For_ListsDefaultBeforeDiscoveredSets()
    {
        var resolution = new PromptResolution(
            new PromptSet("work", "plan", "review", string.Empty),
            "concise",
            ["concise", "reload", "strict-review"],
            PromptSource.PromptSet,
            PromptSource.BuiltIn,
            PromptSource.BuiltIn,
            [],
            [],
            []);

        var options = PromptSetCompletions.For(resolution);

        Assert.Equal(
            ["default", "export", "--reload", "concise", "reload", "strict-review"],
            options.Select(option => option.Name));
        Assert.Equal([".", "./prompts"], options[1].ArgumentOptions.Select(option => option.Name));
    }
}
