using Crystal;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Tests.Sessions;

/// <summary>A catalog with a plain main model and a thinking, tiered, wide-context side model.</summary>
internal static class SideModelTestSettings
{
    public static readonly ProviderName Provider = new("local");

    public static HarnessSettings Create()
    {
        var catalog = new ProviderCatalog(
        [
            new ProviderDefinition(
                Provider,
                ProviderProtocol.OpenAI,
                new Uri("https://example.test/v1/"),
                new Dictionary<string, ModelSettings>(StringComparer.Ordinal)
                {
                    ["main"] = new(2000),
                    ["side"] = new(
                        2000,
                        contextWindows: [1000, 2000],
                        thinking: true,
                        thinkingEfforts: ["low", "high"],
                        serviceTiers: ["fast", "slow"]),
                    ["vision"] = new(2000, imageInput: true)
                })
        ]);
        return new HarnessSettings(Provider, "main", ApprovalMode.Default, 0.8, catalog);
    }
}
