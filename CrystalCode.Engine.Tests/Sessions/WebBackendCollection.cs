using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

/// <summary>
/// Tests that register search backends share one process-wide registry, so
/// they run alone, after the parallel tests.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WebBackendCollection
{
    public const string Name = "Web backends";
}
