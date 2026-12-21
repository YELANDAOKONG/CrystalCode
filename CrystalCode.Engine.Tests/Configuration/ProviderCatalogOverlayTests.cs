using CrystalCode.Engine.Configuration;

using Xunit;

namespace CrystalCode.Engine.Tests.Configuration;

public sealed class ProviderCatalogOverlayTests
{
    private static readonly ProviderName Name = new("vendor");

    private static ModelSettings Model(int window = 1000) => new(window);

    private static ProviderDefinition Endpoint(ProviderProtocol protocol, params string[] models) => new(
        Name,
        protocol,
        new Uri("https://example.test/v1/"),
        models.ToDictionary(static model => model, _ => Model(), StringComparer.Ordinal));

    [Fact]
    public void Overlay_ReplacesABuiltInModelListedUnderAnotherProtocol()
    {
        var builtIn = new ProviderCatalog([Endpoint(ProviderProtocol.Responses, "a", "b")]);

        var merged = builtIn.Overlay([Endpoint(ProviderProtocol.OpenAI, "a", "c")]);

        var variants = merged.Get(Name);
        Assert.Equal(["b"], variants.Single(variant => variant.Protocol == ProviderProtocol.Responses).Models.Keys);
        Assert.Equal(
            ["a", "c"],
            variants.Single(variant => variant.Protocol == ProviderProtocol.OpenAI).Models.Keys.Order());
        Assert.Equal(ProviderProtocol.OpenAI, merged.GetModelProvider(Name, "a").Protocol);
        Assert.Equal(ProviderProtocol.Responses, merged.GetModelProvider(Name, "b").Protocol);
    }

    [Fact]
    public void Overlay_DropsABuiltInVariantWhoseModelsAreAllReplaced()
    {
        var builtIn = new ProviderCatalog([Endpoint(ProviderProtocol.Responses, "a")]);

        var merged = builtIn.Overlay([Endpoint(ProviderProtocol.OpenAI, "a")]);

        Assert.Equal(ProviderProtocol.OpenAI, Assert.Single(merged.Get(Name)).Protocol);
    }

    [Fact]
    public void Overlay_KeepsTheBuiltInEndpointSettingsOfTheModelsItKeeps()
    {
        var builtIn = new ProviderCatalog([
            new ProviderDefinition(
                Name,
                ProviderProtocol.Responses,
                new Uri("https://built-in.test/v1/"),
                new Dictionary<string, ModelSettings> { ["a"] = Model(), ["b"] = Model() },
                project: "proj")]);

        var kept = builtIn.Overlay([Endpoint(ProviderProtocol.OpenAI, "a")])
            .Get(Name).Single(variant => variant.Protocol == ProviderProtocol.Responses);

        Assert.Equal("proj", kept.Project);
        Assert.Equal(new Uri("https://built-in.test/v1/"), kept.BaseUri);
    }

    [Fact]
    public void Overlay_StillRejectsAModelListedTwiceByTheOperator()
    {
        var builtIn = new ProviderCatalog([Endpoint(ProviderProtocol.Responses, "x")]);

        var error = Assert.Throws<InvalidOperationException>(
            () => builtIn.Overlay([Endpoint(ProviderProtocol.OpenAI, "a"), Endpoint(ProviderProtocol.Anthropic, "a")]));

        Assert.Contains("'a'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Overlay_RepeatedProtocolRoutesEachModelToItsEndpoint()
    {
        var builtIn = new ProviderCatalog([Endpoint(ProviderProtocol.Gemini, "default", "gemini-pro")]);
        var release = new Uri("https://example.test/v1/release/");
        var beta = new Uri("https://example.test/v1/beta/");

        var merged = builtIn.Overlay([
            new ProviderDefinition(Name, ProviderProtocol.Gemini, release,
                new Dictionary<string, ModelSettings> { ["gemini-pro"] = Model() }),
            new ProviderDefinition(Name, ProviderProtocol.Gemini, beta,
                new Dictionary<string, ModelSettings> { ["gemini-next"] = Model() })]);

        Assert.Equal(release, merged.GetModelProvider(Name, "gemini-pro").BaseUri);
        Assert.Equal(beta, merged.GetModelProvider(Name, "gemini-next").BaseUri);
        Assert.Equal(new Uri("https://example.test/v1/"), merged.GetModelProvider(Name, "default").BaseUri);
    }

    [Fact]
    public void Overlay_SameProtocolStillMergesByModelId()
    {
        var builtIn = new ProviderCatalog([Endpoint(ProviderProtocol.Responses, "a", "b")]);

        var merged = builtIn.Overlay([Endpoint(ProviderProtocol.Responses, "b", "c")]);

        Assert.Equal(["a", "b", "c"], Assert.Single(merged.Get(Name)).Models.Keys.Order());
    }
}
