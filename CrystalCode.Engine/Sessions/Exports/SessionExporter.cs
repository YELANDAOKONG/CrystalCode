using System.Text;

using Crystal.Chat;

using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Transcripts;
using CrystalCode.Engine.Tools.Todos;

namespace CrystalCode.Engine.Sessions.Exports;

internal sealed class SessionExporter(
    CrystalHome home,
    SessionStore sessionStore,
    Func<SessionExportMetadata> createMetadata,
    Func<IReadOnlyList<ChatItem>> readArchive,
    Func<IReadOnlyList<TodoItem>> readTodos,
    Func<SessionDocument> createDocument,
    Func<string> readSystemText)
{
    public bool TryRender(
        string sessionId,
        string format,
        bool includeSystem,
        out SessionExportContent? content,
        out string error)
    {
        if (FindFormat(format.Trim().ToLowerInvariant()) is not { } target)
        {
            content = null;
            error = "Export format must be markdown or json.";
            return false;
        }

        content = new SessionExportContent(sessionId + target.Extension, target.MediaType, target.Render(includeSystem));
        error = string.Empty;
        return true;
    }

    public bool TryRunCommand(
        string argument,
        string sessionId,
        string workspaceRoot,
        string? configuredDirectory,
        out string message)
    {
        IReadOnlyList<string> tokens;
        try
        {
            tokens = string.IsNullOrWhiteSpace(argument) ? [] : CommandArguments.Split(argument);
        }
        catch (ArgumentException exception)
        {
            message = exception.Message;
            return false;
        }

        if (!ExportSessionArguments.TryParse(tokens, out var options, out message) && message.Length > 0)
        {
            return false;
        }

        if (FindFormat(options.Format) is not { } target)
        {
            if (!ExportDirectory.TryResolve(configuredDirectory, home, workspaceRoot, out var directory, out message))
            {
                return false;
            }

            message = ExportText.Usage(sessionId, directory);
            return true;
        }

        if (!TryResolveOutputPath(
                options.Path, target.Extension, sessionId, workspaceRoot, configuredDirectory, out var path, out message))
        {
            return false;
        }

        return TryWriteFile(path, target.Render(options.IncludeSystem), out message);
    }

    private (string Extension, string MediaType, Func<bool, string> Render)? FindFormat(string format) =>
        format switch
        {
            "markdown" => (".md", "text/markdown", RenderMarkdown),
            "json" => (".json", "application/json", RenderJson),
            _ => null
        };

    private string RenderMarkdown(bool includeSystem) =>
        TranscriptExport.RenderMarkdown(
            createMetadata(),
            TranscriptExport.ConversationItems(readArchive()),
            readTodos(),
            includeSystem ? readSystemText() : null);

    private string RenderJson(bool includeSystem)
    {
        var metadata = createMetadata();
        var document = createDocument();
        document.Items = TranscriptCodec.Write(TranscriptExport.ConversationItems(readArchive()));
        document.UpdatedUtc = DateTimeOffset.UtcNow;
        document.Children = document.Children.Select(child =>
        {
            var available = sessionStore.ReadImages(child.Images);
            return child with
            {
                Images =
                [
                    .. SessionMapper.WriteImages(available.Values),
                    .. child.Images.Where(image => !available.ContainsKey(image.Number))
                ]
            };
        }).ToList();
        return SessionJsonExport.Render(metadata, document, includeSystem ? readSystemText() : null);
    }

    private bool TryResolveOutputPath(
        string? explicitPath,
        string extension,
        string sessionId,
        string workspaceRoot,
        string? configuredDirectory,
        out string fullPath,
        out string error)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(explicitPath))
        {
            if (!ExportDirectory.TryResolve(configuredDirectory, home, workspaceRoot, out var exportRoot, out error)
                || !ExportFilesystem.TryEnsureDirectory(exportRoot, out error))
            {
                return false;
            }

            fullPath = Path.Combine(exportRoot, sessionId + extension);
            return true;
        }

        if (!ExportPath.TryResolveOutputPath(explicitPath, workspaceRoot, home, out fullPath, out error))
        {
            return false;
        }

        if (Directory.Exists(fullPath) || explicitPath.EndsWith('/') || explicitPath.EndsWith('\\'))
        {
            if (!ExportFilesystem.TryEnsureDirectory(fullPath, out error))
            {
                return false;
            }

            fullPath = Path.Combine(fullPath, sessionId + extension);
        }

        return true;
    }

    private static bool TryWriteFile(string path, string contents, out string message)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)
                && !ExportFilesystem.TryEnsureDirectory(directory, out message))
            {
                return false;
            }

            File.WriteAllText(path, contents, Encoding.UTF8);
            message = "Exported  " + path;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            message = "Export failed  " + exception.Message;
            return false;
        }
    }
}
