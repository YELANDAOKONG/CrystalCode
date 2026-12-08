using System.Diagnostics.CodeAnalysis;
using System.Text;

using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Transcripts;

namespace CrystalCode.Engine.Sessions.Exports;

internal sealed class SessionExporter(CrystalHome home, SessionStore sessionStore)
{
    public static bool TryPrepare(
        string sessionId,
        string format,
        bool includeSystem,
        [NotNullWhen(true)] out SessionExportTarget? target,
        out string error)
    {
        target = format.Trim().ToLowerInvariant() switch
        {
            "markdown" => new SessionExportTarget("markdown", includeSystem, sessionId + ".md", "text/markdown"),
            "json" => new SessionExportTarget("json", includeSystem, sessionId + ".json", "application/json"),
            _ => null
        };
        error = target is null ? "Export format must be markdown or json." : string.Empty;
        return target is not null;
    }

    public bool TryPrepareCommand(
        string argument,
        string sessionId,
        string workspaceRoot,
        string? configuredDirectory,
        out SessionExportTarget? target,
        out string message)
    {
        target = null;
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

        if (options.Format.Length == 0)
        {
            if (!ExportDirectory.TryResolve(configuredDirectory, home, workspaceRoot, out var directory, out message))
            {
                return false;
            }

            message = ExportText.Usage(sessionId, directory);
            return true;
        }

        if (!TryPrepare(sessionId, options.Format, options.IncludeSystem, out target, out message))
        {
            return false;
        }

        if (!TryResolveOutputPath(
                options.Path, target.FileName, workspaceRoot, configuredDirectory, out var path, out message))
        {
            return false;
        }

        target = target with { OutputPath = path };
        return true;
    }

    public SessionExportContent Render(SessionExportTarget target, SessionExportData data)
    {
        var text = target.Format switch
        {
            "markdown" => TranscriptExport.RenderMarkdown(
                data.Metadata, TranscriptExport.ConversationItems(data.Archive), data.Todos, data.SystemText),
            "json" => RenderJson(data),
            _ => throw new ArgumentException("Export format must be markdown or json.", nameof(target))
        };
        return new SessionExportContent(target.FileName, target.MediaType, text);
    }

    public bool TryWrite(SessionExportTarget target, SessionExportData data, out string message) =>
        TryWriteFile(
            target.OutputPath ?? throw new ArgumentException("Export output path is required.", nameof(target)),
            Render(target, data).Text,
            out message);

    private string RenderJson(SessionExportData data)
    {
        var document = data.Document
            ?? throw new ArgumentException("JSON export requires a session document.", nameof(data));
        document.Items = TranscriptCodec.Write(TranscriptExport.ConversationItems(data.Archive));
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
        return SessionJsonExport.Render(data.Metadata, document, data.SystemText);
    }

    private bool TryResolveOutputPath(
        string? explicitPath,
        string fileName,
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

            fullPath = Path.Combine(exportRoot, fileName);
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

            fullPath = Path.Combine(fullPath, fileName);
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
