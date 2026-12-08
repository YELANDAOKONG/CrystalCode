using Xunit;

namespace CrystalCode.Engine.Tests;

/// <summary>
/// The engine knows a web search service only through <c>IWebSearchBackend</c>.
/// No service name, endpoint, or service-specific field belongs in its source.
/// </summary>
public sealed class EngineVendorNeutralityTests
{
    private static readonly string[] SearchServices =
        ["parallel.ai", "exa.ai", "tavily", "bocha", "perplexity", "jina.ai", "firecrawl", "livecrawl"];

    [Fact]
    public void EngineSource_NamesNoWebSearchService()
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
            foreach (var service in SearchServices)
            {
                if (text.Contains(service, StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{Path.GetRelativePath(root, file)}: {service}");
                }
            }
        }

        Assert.True(offenders.Count == 0, "Engine source names a search service: " + string.Join("; ", offenders));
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
