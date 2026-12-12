using System.Text;
using System.Text.RegularExpressions;

using Crystal.Tools;

namespace CrystalCode.Engine.Tools;

/// <summary>
/// Searches workspace text files with a regular expression.
/// </summary>
public sealed class GrepTool : ITool
{
    public const string ToolName = "grep";

    private const string ContentMode = "content";

    private const string FilesMode = "files";

    private const string CountMode = "count";

    private static readonly string ToolDescription =
        "Searches text files under the requested path with one .NET regular expression. "
        + "Optional path may be workspace-relative or absolute and defaults to the workspace root; an optional file-name glob narrows the search. "
        + "output_mode content (the default) prints path:line:text. files lists only the paths that match. count prints path:count for each matching file. "
        + $"context adds up to {WorkspaceLimits.MaximumGrepContextLines} lines before and after each match in content mode, printed as path-line-text, with -- between separate groups. "
        + $"limit caps matching lines in content mode and files in files and count modes; it defaults to {WorkspaceLimits.DefaultGrepMatches} and is capped at {WorkspaceLimits.MaximumGrepMatches}. "
        + "Session read or write access permits searching an outside directory; unlisted outside paths may require approval. "
        + "Searches only the requested root, not all authorized directories. "
        + "Skips binary files and common build directories. "
        + "Chain glob and grep for open-ended search. Batch independent searches in parallel.";

    private readonly Workspace _workspace;

    public GrepTool(Workspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _workspace = workspace;
        Definition = ToolDefinition.Json(
            ToolName,
            ToolSchema.Parse(
                $$"""
                {
                  "type": "object",
                  "properties": {
                    "pattern": {
                      "type": "string",
                      "description": ".NET regular expression searched line by line."
                    },
                    "path": {
                      "type": "string",
                      "description": "Optional workspace-relative or absolute file or directory. Defaults to the workspace root."
                    },
                    "glob": {
                      "type": "string",
                      "description": "Optional file-name glob such as *.cs."
                    },
                    "output_mode": {
                      "type": "string",
                      "enum": ["{{ContentMode}}", "{{FilesMode}}", "{{CountMode}}"],
                      "description": "content prints matching lines (default). files lists matching paths only. count prints the matching-line count per file."
                    },
                    "context": {
                      "type": "integer",
                      "description": "Lines of context before and after each match in content mode, 0 to {{WorkspaceLimits.MaximumGrepContextLines}}. Defaults to 0."
                    },
                    "limit": {
                      "type": "integer",
                      "description": "Maximum matching lines in content mode, or files in files and count modes, up to {{WorkspaceLimits.MaximumGrepMatches}}; defaults to {{WorkspaceLimits.DefaultGrepMatches}}."
                    }
                  },
                  "required": ["pattern"]
                }
                """),
            ToolDescription);
    }

    public ToolDefinition Definition { get; }

    public async ValueTask<ToolOutput> InvokeAsync(
        ToolCall call,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(call);

        if (!ToolArguments.IsObjectOrEmpty(call.Arguments)
            || !ToolArguments.TryReadRequiredString(call.Arguments, "pattern", out var pattern))
        {
            return Fail("pattern must be a nonblank .NET regular expression.");
        }

        if (!ToolArguments.TryReadOptionalString(call.Arguments, "path", out var relativePath)
            || !ToolArguments.TryReadOptionalString(call.Arguments, "glob", out var globText)
            || !ToolArguments.TryReadOptionalString(call.Arguments, "output_mode", out var modeText)
            || !ToolArguments.TryReadOptionalInt32(call.Arguments, "context", out var contextValue)
            || !ToolArguments.TryReadOptionalInt32(call.Arguments, "limit", out var limitValue))
        {
            return Fail("path, glob, and output_mode must be strings, and context and limit must be integers.");
        }

        var mode = string.IsNullOrWhiteSpace(modeText) ? ContentMode : modeText.Trim();
        if (mode is not (ContentMode or FilesMode or CountMode))
        {
            return Fail($"output_mode must be {ContentMode}, {FilesMode}, or {CountMode}.");
        }

        if (contextValue is < 0 or > WorkspaceLimits.MaximumGrepContextLines)
        {
            return Fail($"context must be between 0 and {WorkspaceLimits.MaximumGrepContextLines}.");
        }

        if (limitValue is <= 0 or > WorkspaceLimits.MaximumGrepMatches)
        {
            return Fail($"limit must be between 1 and {WorkspaceLimits.MaximumGrepMatches}.");
        }

        var context = contextValue ?? 0;
        var limit = limitValue ?? WorkspaceLimits.DefaultGrepMatches;

        Regex expression;
        try
        {
            expression = new Regex(
                pattern,
                RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException exception)
        {
            return Fail("Invalid regular expression: " + exception.Message);
        }

        GlobPattern? fileGlob = null;
        if (!string.IsNullOrWhiteSpace(globText)
            && !GlobPattern.TryCreate(globText, out fileGlob, out var globError))
        {
            return Fail(globError);
        }

        if (!TextSearchFiles.TryEnumerate(_workspace, relativePath, out var files, out var error, cancellationToken))
        {
            return Fail(error);
        }

        var builder = new StringBuilder();
        var emitted = 0;
        var stopped = false;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = _workspace.ToRelative(file);
            if (fileGlob is not null
                && !fileGlob.IsMatch(relative)
                && !fileGlob.IsMatch(Path.GetFileName(file)))
            {
                continue;
            }

            using var reader = await TextSearchFiles.OpenTextAsync(file, cancellationToken);
            if (reader is null)
            {
                continue;
            }

            var remaining = limit - emitted;
            var (count, hasMore) = mode == ContentMode
                ? await AppendContentAsync(reader, relative, expression, context, remaining, builder, cancellationToken)
                : await AppendFileAsync(reader, relative, expression, mode, remaining, builder, cancellationToken);
            emitted += count;
            stopped = hasMore;
            if (stopped)
            {
                break;
            }
        }

        if (emitted == 0)
        {
            return new ToolOutput("No matches.");
        }

        var text = builder.ToString();
        if (text.Length > WorkspaceLimits.MaximumToolOutputCharacters + 1
            || (text.Length == WorkspaceLimits.MaximumToolOutputCharacters + 1
                && text[^1] != ToolOutputText.LineSeparator))
        {
            return new ToolOutput(ToolOutputText.Truncate(text));
        }

        text = text.TrimEnd();
        if (stopped)
        {
            var unit = mode == ContentMode ? "matches" : "files";
            text += ToolOutputText.LineSeparator + $"[truncated to {limit} {unit}]";
        }

        return new ToolOutput(text);
    }

    private static ToolOutput Fail(string message) => new(message, ToolResultStatus.Failure);

    private static async ValueTask<(int Count, bool Stopped)> AppendContentAsync(
        StreamReader reader,
        string relative,
        Regex expression,
        int context,
        int remaining,
        StringBuilder builder,
        CancellationToken cancellationToken)
    {
        var leading = new Queue<string>(context);
        var lineNumber = 0;
        var printedThrough = 0;
        var contextThrough = 0;
        var count = 0;
        var scanFinished = false;
        var hasMore = false;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            lineNumber++;
            var isMatch = false;
            if (!scanFinished)
            {
                try
                {
                    isMatch = expression.IsMatch(line);
                }
                catch (RegexMatchTimeoutException)
                {
                    scanFinished = true;
                }

                if (isMatch && count == remaining)
                {
                    hasMore = true;
                    scanFinished = true;
                    isMatch = false;
                }
            }

            if (isMatch)
            {
                var firstLine = lineNumber - leading.Count;
                if (context > 0 && builder.Length > 0
                    && (printedThrough == 0 || firstLine > printedThrough + 1))
                {
                    ToolOutputText.AppendLine(builder, "--");
                }

                count++;
                while (leading.TryDequeue(out var before))
                {
                    if (AppendContentLine(builder, relative, firstLine++, '-', before))
                    {
                        return (count, true);
                    }
                }

                contextThrough = lineNumber + context;
            }

            if (lineNumber <= contextThrough)
            {
                printedThrough = lineNumber;
                if (AppendContentLine(builder, relative, lineNumber, isMatch ? ':' : '-', line))
                {
                    return (count, true);
                }
            }
            else if (scanFinished)
            {
                break;
            }
            else if (context > 0)
            {
                if (leading.Count == context)
                {
                    leading.Dequeue();
                }

                leading.Enqueue(line);
            }
        }

        return (count, hasMore);
    }

    private static bool AppendContentLine(
        StringBuilder builder,
        string path,
        int lineNumber,
        char marker,
        string line)
    {
        builder.Append(path).Append(marker).Append(lineNumber).Append(marker);
        // Keep one extra character so the shared truncation marker is emitted.
        var capacity = Math.Max(0, WorkspaceLimits.MaximumToolOutputCharacters + 1 - builder.Length);
        if (line.Length > capacity)
        {
            builder.Append(line.AsSpan(0, capacity));
            return true;
        }

        ToolOutputText.AppendLine(builder, line);
        return builder.Length > WorkspaceLimits.MaximumToolOutputCharacters + 1;
    }

    private static async ValueTask<(int Count, bool Stopped)> AppendFileAsync(
        StreamReader reader,
        string relative,
        Regex expression,
        string mode,
        int remaining,
        StringBuilder builder,
        CancellationToken cancellationToken)
    {
        var count = 0;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            try
            {
                if (!expression.IsMatch(line))
                {
                    continue;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                break;
            }

            if (remaining == 0)
            {
                return (0, true);
            }

            count++;
            if (mode == FilesMode)
            {
                break;
            }
        }

        if (count == 0)
        {
            return (0, false);
        }

        var text = mode == FilesMode ? relative : FormattableString.Invariant($"{relative}:{count}");
        ToolOutputText.AppendLine(builder, text);
        return (1, builder.Length > WorkspaceLimits.MaximumToolOutputCharacters + 1);
    }
}
