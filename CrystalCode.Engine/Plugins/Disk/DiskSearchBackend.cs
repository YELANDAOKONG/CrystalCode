using CrystalCode.Engine.Tools.Web;
using CrystalCode.Engine.Tools.Web.Interfaces;
using CrystalCode.Plugins.Search;
using CrystalCode.Plugins.Search.Interfaces;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>
/// Serves a plugin's search provider to the web search tool. A plugin failure
/// reaches the model as a search failure that names the plugin; an exception
/// message is shown only when the plugin raised <see cref="PluginSearchException"/>.
/// </summary>
internal sealed class DiskSearchBackend : IWebSearchBackend
{
    private readonly string _plugin;
    private readonly IPluginSearchBackend _backend;

    public DiskSearchBackend(string plugin, IPluginSearchBackend backend)
    {
        _plugin = plugin;
        _backend = backend;
        Name = backend.Name;
        Title = string.IsNullOrWhiteSpace(backend.Title) ? backend.Name : backend.Title.Trim();
        RequiresKey = backend.RequiresKey;
        KeyVariable = string.IsNullOrWhiteSpace(backend.KeyVariable) ? null : backend.KeyVariable.Trim();
    }

    public string Name { get; }

    public string Title { get; }

    public bool RequiresKey { get; }

    public string? KeyVariable { get; }

    public async Task<string> SearchAsync(WebSearchQuery query, string? apiKey, CancellationToken cancellationToken)
    {
        try
        {
            return await _backend
                .SearchAsync(
                    new PluginSearchRequest(query.Query, query.NumResults, query.Effort, query.MaxCharacters),
                    apiKey,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PluginSearchException exception)
        {
            throw new WebToolException(exception.Message, exception.CanFallBack);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new WebToolException($"Plugin '{_plugin}' failed to search.");
        }
    }
}
