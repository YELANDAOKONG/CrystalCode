using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Prompts;
using CrystalCode.Plugins.Placeholders;
using CrystalCode.Plugins.Placeholders.Interfaces;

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
    [InlineData(ResourceKind.Image, "image")]
    [InlineData(ResourceKind.Audio, "audio")]
    [InlineData(ResourceKind.Video, "video")]
    [InlineData(ResourceKind.Document, "document")]
    public void ComposeUser_BindsResourcePlaceholdersAndMode(ResourceKind kind, string name)
    {
        const string template = "{{resource_question}}|{{resource_kind}}|{{resource_default_request}}|{{question}}|{{description_mode}}";
        var table = new PluginPlaceholderTable(
            [new PluginPlaceholderRegistration("description_mode", "test", new DescriptionModePlaceholder())],
            _ => { });
        var builtIn = ResourceDescriptionPrompt.BuiltIns.Single(prompt => prompt.Kind == kind);
        var prompt = builtIn with { UserTemplate = template };

        const string question = "what is {{resource_kind}}";
        var defaultRequest = $"Describe this {name}.";
        Assert.Equal(defaultRequest, builtIn.ComposeUser(null));
        Assert.Equal($"|{name}|{defaultRequest}|{defaultRequest}|{name}", prompt.ComposeUser("  ", table));
        Assert.Equal($"{question}|{name}|{defaultRequest}|Question: {question}|{name}",
            prompt.ComposeUser($"  {question}  ", table));
    }

    private sealed class DescriptionModePlaceholder : IPluginPlaceholder
    {
        public string Name => "description_mode";

        public string Resolve(PluginPlaceholderContext context) => context.Mode;
    }
}
