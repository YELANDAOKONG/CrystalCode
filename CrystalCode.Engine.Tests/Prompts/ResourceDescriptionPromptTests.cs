using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Prompts;

using Xunit;

namespace CrystalCode.Engine.Tests.Prompts;

public sealed class ResourceDescriptionPromptTests
{
    private static readonly ResourceDescriptionPrompt Image = ResourceDescriptionPrompt.BuiltIns
        .Single(prompt => prompt.Kind == ResourceKind.Image);

    [Fact]
    public void SystemText_TellsTheVisionModelHowATextAgentWillUseTheReply()
    {
        Assert.Contains("{{product_name}}", Image.SystemTemplate, StringComparison.Ordinal);
        Assert.Contains("{{env}}", Image.SystemTemplate, StringComparison.Ordinal);
        Assert.Contains(
            "cannot see the image",
            Image.SystemTemplate,
            StringComparison.Ordinal);
        Assert.Contains(
            "Do not invent",
            Image.SystemTemplate,
            StringComparison.Ordinal);
        Assert.Contains(
            "When the user message includes a question",
            Image.SystemTemplate,
            StringComparison.Ordinal);

        var composed = Image.ComposeSystem(
            PromptContext.InstructionsOnly(string.Empty));

        Assert.Contains("Crystal Code", composed, StringComparison.Ordinal);
        Assert.DoesNotContain("{{product_name}}", composed, StringComparison.Ordinal);
        Assert.DoesNotContain("{{env}}", composed, StringComparison.Ordinal);
    }

    [Fact]
    public void ComposeUser_AsksForADescriptionOrCarriesTheQuestion()
    {
        Assert.Equal(
            "Describe this image.",
            Image.ComposeUser(null));
        Assert.Equal(
            "Describe this image.",
            Image.ComposeUser("  "));
        Assert.Equal(
            "Question: what error is shown",
            Image.ComposeUser("  what error is shown  "));
        var focused = Image with { UserTemplate = "Focus.\n{{question}}" };
        Assert.Contains(
            "Question: the color",
            focused.ComposeUser("the color"),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("  what color  ", "what color|image|Describe this image.|Question: what color")]
    [InlineData("  ", "|image|Describe this image.|Describe this image.")]
    public void ComposeUser_BindsResourceQuestionAndDefaultRequestSeparately(string question, string expected)
    {
        const string template = "{{resource_question}}|{{resource_kind}}|{{resource_default_request}}|{{question}}";

        var prompt = Image with { UserTemplate = template };
        Assert.Equal(expected, prompt.ComposeUser(question));
    }
}
