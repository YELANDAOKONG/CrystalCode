using CrystalCode.Engine.Tools.Web.Interfaces;

namespace CrystalCode.Engine.Tools.Web;

/// <summary>
/// The web search backends the host process registered at startup. The first
/// registered backend answers until the operator selects another. The engine
/// ships none; without a registration <c>websearch</c> is not offered.
/// </summary>
public static class WebBackendRegistry
{
    private static readonly object Gate = new();
    private static IReadOnlyList<IWebSearchBackend> _backends = [];

    /// <summary>Gets the registered backends, in the order a fresh configuration tries them.</summary>
    public static IReadOnlyList<IWebSearchBackend> Backends
    {
        get
        {
            lock (Gate)
            {
                return _backends;
            }
        }
    }

    /// <summary>Replaces the registered backends. A test registers what it needs.</summary>
    public static void Register(IEnumerable<IWebSearchBackend> backends)
    {
        ArgumentNullException.ThrowIfNull(backends);
        var next = backends.ToArray();
        if (next.Select(static backend => backend.Name).Distinct(StringComparer.Ordinal).Count() != next.Length)
        {
            throw new ArgumentException("Web search backend names must be unique.", nameof(backends));
        }

        if (next.Any(static backend => !CrystalCode.Engine.Configuration.WebToolSettings.IsValidName(backend.Name)
            || backend.Name != backend.Name.ToLowerInvariant()))
        {
            throw new ArgumentException(
                "A web search backend name is lower-case letters, digits, hyphen, or underscore.",
                nameof(backends));
        }

        lock (Gate)
        {
            _backends = next;
        }
    }
}
