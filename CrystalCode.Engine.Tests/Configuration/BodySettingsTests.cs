using System.Text.Json;

using CrystalCode.Engine.Configuration;

using Xunit;

namespace CrystalCode.Engine.Tests.Configuration;

public sealed class BodySettingsTests
{
    [Fact]
    public void Merge_KeepsATopLevelNullSoItCanRemoveAField()
    {
        using var baseline = JsonDocument.Parse("""{"a":1}""");
        using var overlay = JsonDocument.Parse("""{"stream":null}""");

        var merged = BodySettings.Merge(baseline.RootElement.Clone(), overlay.RootElement.Clone());

        Assert.Equal(JsonValueKind.Null, merged!.Value.GetProperty("stream").ValueKind);
        Assert.Equal(1, merged.Value.GetProperty("a").GetInt32());
    }

    [Fact]
    public void Merge_DeepMergesObjectsAndKeepsNestedNullsUnderANewObject()
    {
        using var baseline = JsonDocument.Parse("""{"gen":{"keep":true}}""");
        using var overlay = JsonDocument.Parse("""{"gen":{"top_p":0.5},"other":{"x":null}}""");

        var merged = BodySettings.Merge(baseline.RootElement.Clone(), overlay.RootElement.Clone())!.Value;

        Assert.True(merged.GetProperty("gen").GetProperty("keep").GetBoolean());
        Assert.Equal(0.5, merged.GetProperty("gen").GetProperty("top_p").GetDouble());
        Assert.Equal(JsonValueKind.Null, merged.GetProperty("other").GetProperty("x").ValueKind);
    }
}
