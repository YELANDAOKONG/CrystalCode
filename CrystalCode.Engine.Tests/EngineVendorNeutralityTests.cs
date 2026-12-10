using Xunit;

namespace CrystalCode.Engine.Tests;

/// <summary>
/// The engine knows a web search service only through <c>IPluginSearchBackend</c>.
/// No service name, endpoint, or service-specific field belongs in its source.
/// </summary>
public sealed class EngineVendorNeutralityTests
{
    private static readonly string[] SearchProviderDetails =
    [
        "parallel.ai", "PARALLEL_API_KEY", "CRYSTAL_PARALLEL_MCP_URL",
        "\"exa\"", "exa.ai", "EXA_API_KEY", "CRYSTAL_EXA_MCP_URL",
        "\"jina\"", "jina.ai", "JINA_API_KEY", "CRYSTAL_JINA_MCP_URL",
        "tavily", "bocha", "perplexity", "firecrawl",
        "web_search_exa", "search_queries", "livecrawl", "contextMaxCharacters",
        "max_results", "search_depth", "include_answer", "include_published_date", "search_type"
    ];

    [Fact]
    public void EngineSource_ContainsNoSearchProviderDetails()
    {
        var root = FindEngineDirectory();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            foreach (var detail in SearchProviderDetails)
            {
                if (text.Contains(detail, StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{Path.GetRelativePath(root, file)}: {detail}");
                }
            }
        }

        Assert.True(offenders.Count == 0, "Engine source contains search provider details: " + string.Join(", ", offenders));
    }

    private static string FindEngineDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "CrystalCode.Engine");
            if (File.Exists(Path.Combine(candidate, "CrystalCode.Engine.csproj")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("The engine source directory was not found above the test output.");
    }
}
