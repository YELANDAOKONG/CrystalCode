using CrystalCode.Searching;
using CrystalCode.Searching.Interfaces;

namespace CrystalCode.Engine.Tests.Tools.Web;

/// <summary>
/// A scripted search backend that records the key it was given.
/// </summary>
internal sealed class FakeWebSearchBackend(
    string name,
    bool requiresKey = false,
    string? text = null,
    SearchException? failure = null) : IWebSearchBackend
{
    public string Name => name;

    public string Title => name.ToUpperInvariant();

    public bool RequiresKey => requiresKey;

    public string? KeyVariable => null;

    public int Calls { get; private set; }

    public string? LastKey { get; private set; }

    public Task<string> SearchAsync(SearchRequest query, string? apiKey, CancellationToken cancellationToken)
    {
        Calls++;
        LastKey = apiKey;
        if (failure is not null)
        {
            throw failure;
        }

        return Task.FromResult(text ?? name + " result");
    }
}
