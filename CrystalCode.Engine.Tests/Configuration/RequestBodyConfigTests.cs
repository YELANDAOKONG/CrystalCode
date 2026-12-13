using System.Text.Json;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home.Settings;

using Xunit;

namespace CrystalCode.Engine.Tests.Configuration;

public sealed class RequestBodyConfigTests
{
    private static ProviderDefinition Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        return SettingsMapper.ReadProviders(document.RootElement).Single();
    }

    [Fact]
    public void Read_KeepsEndpointAndModelBodyAndWritesThemBack()
    {
        var provider = Read(
            """
            {
              "gateway": {
                "protocol": "openai",
                "baseUri": "https://example.test/v1/",
                "body": { "seed": 7, "extra": { "a": 1 } },
                "models": { "m": { "contextWindow": 1024, "body": { "extra": { "b": 2 }, "seed": null } } }
              }
            }
            """);

        Assert.Equal(7, provider.Body!.Value.GetProperty("seed").GetInt32());
        Assert.Equal(2, provider.Models["m"].Body!.Value.GetProperty("extra").GetProperty("b").GetInt32());
        var written = SettingsMapper.WriteProviders(new ProviderCatalog([provider])).GetProperty("gateway");
        Assert.Equal(7, written.GetProperty("body").GetProperty("seed").GetInt32());
        Assert.Equal(2, written.GetProperty("models").GetProperty("m").GetProperty("body").GetProperty("extra").GetProperty("b").GetInt32());
    }

    [Fact]
    public void EffectiveRequestBody_MergesModelBodyOverEndpointBody()
    {
        var provider = Read(
            """
            {
              "gateway": {
                "protocol": "openai",
                "baseUri": "https://example.test/v1/",
                "body": { "seed": 7, "extra": { "a": 1 } },
                "models": { "m": { "contextWindow": 1024, "body": { "extra": { "b": 2 }, "seed": null } } }
              }
            }
            """);
        var settings = new HarnessSettings(provider.Name, "m", CrystalCode.Engine.Approvals.ApprovalMode.Default,
            HarnessSettings.DefaultCompactionThreshold, new ProviderCatalog([provider]));

        var body = settings.EffectiveRequestBody!.Value;

        Assert.Equal(JsonValueKind.Null, body.GetProperty("seed").ValueKind);
        Assert.Equal(1, body.GetProperty("extra").GetProperty("a").GetInt32());
        Assert.Equal(2, body.GetProperty("extra").GetProperty("b").GetInt32());
    }

    [Fact]
    public void EffectiveRequestBody_IsNullWhenNothingIsSet()
    {
        var settings = HarnessSettings.CreateDefault();

        Assert.Null(settings.EffectiveRequestBody);
    }

    [Theory]
    [InlineData("""[]""", "body must be a JSON object")]
    [InlineData("""true""", "body must be a JSON object")]
    public void Read_RejectsABodyThatIsNotAnObject(string body, string message)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Read(
            $$"""
            {
              "gateway": {
                "protocol": "openai",
                "baseUri": "https://example.test/v1/",
                "body": {{body}},
                "models": { "m": { "contextWindow": 1024 } }
              }
            }
            """));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("temperature")]
    [InlineData("topP")]
    [InlineData("top_p")]
    [InlineData("topK")]
    public void Read_RejectsRemovedSamplingOptionsAndPointsToBody(string key)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Read(
            $$"""
            {
              "gateway": {
                "protocol": "openai",
                "baseUri": "https://example.test/v1/",
                "models": { "m": { "contextWindow": 1024, "options": { "{{key}}": 0.2 } } }
              }
            }
            """));

        Assert.Contains(key, error.Message, StringComparison.Ordinal);
        Assert.Contains("body", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_RejectsTheRemovedOmitSamplingSwitch()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Read(
            """
            {
              "gateway": {
                "protocol": "responses",
                "baseUri": "https://example.test/v1/",
                "models": { "m": { "contextWindow": 1024, "responses": { "omitSampling": true } } }
              }
            }
            """));

        Assert.Contains("omitMaxOutputTokens", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a", 1)]
    [InlineData("b", 0)]
    [InlineData("c", 2)]
    public void NativeTools_RoundTripAndReplaceEndpointList(string model, int count)
    {
        var provider = Read("""
            {"gateway":{"protocol":"openai","baseUri":"https://example.test/v1/",
              "nativeTools":[{"type":"remote"}],"models":{
                "a":{"contextWindow":1024},
                "b":{"contextWindow":1024,"nativeTools":[]},
                "c":{"contextWindow":1024,"nativeTools":[{"lookup":{}},{"type":"other"}]}}}}
            """);
        var saved = Read(SettingsMapper.WriteProviders(new ProviderCatalog([provider])).GetRawText());
        var settings = new HarnessSettings(saved.Name, model, CrystalCode.Engine.Approvals.ApprovalMode.Default,
            HarnessSettings.DefaultCompactionThreshold, new ProviderCatalog([saved]));
        Assert.Equal(count, settings.EffectiveNativeTools!.Value.GetArrayLength());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[1]")]
    public void NativeTools_RejectInvalidShapes(string json)
    {
        using var value = JsonDocument.Parse(json);
        Assert.Throws<InvalidOperationException>(() => new ModelSettings(1024, nativeTools: value.RootElement));
    }
}
