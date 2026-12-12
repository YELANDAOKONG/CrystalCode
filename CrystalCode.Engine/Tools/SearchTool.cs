using System.Text;
using System.Text.RegularExpressions;

using Crystal.Tools;

namespace CrystalCode.Engine.Tools;

/// <summary>
/// Ranks workspace files by matching a regular expression against their
/// relative paths and text contents.
/// </summary>
public sealed class SearchTool : ITool
{
    public const string ToolName = "search";

    private static readonly string ToolDescription =
        "Finds candidate files under the requested path by matching a .NET regular expression against both relative paths "
        + "and file contents. Use it when you do not know which files matter, then read the best candidates. "
        + "One line per file, ranked with name matches first, then by matching-line count; each file line shows "
        + $"its count (capped at {WorkspaceLimits.MaximumSearchMatchesPerFile} with a + suffix) and up to "
        + $"{WorkspaceLimits.MaximumSearchPreviewLinesPerFile} matching lines as previews. "
        + "Case-insensitive by default; set caseSensitive true for exact case. "
        + "Optional path may be workspace-relative or absolute and defaults to the workspace root; an optional file-name glob narrows the search. "
        + "Session read or write access permits searching an outside directory; unlisted outside paths may require approval. "
        + "Searches only the requested root, not all authorized directories. "
        + $"Use offset (1-based) and limit to page through the ranked files; limit defaults to "
        + $"{WorkspaceLimits.DefaultSearchFileLimit} files and is capped at {WorkspaceLimits.MaximumSearchFiles}. "
        + "The output size may shorten a page; use the continuation offset. "
        + "Binary and oversized files can match by name only. Skips credential paths and common build directories. "
        + "Batch independent searches in parallel.";

    private readonly Workspace _workspace;

    public SearchTool(Workspace workspace)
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
                    "query": {
                      "type": "string",
                      "description": ".NET regular expression matched against workspace-relative paths and file contents."
                    },
                    "path": {
                      "type": "string",
                      "description": "Optional workspace-relative or absolute file or directory. Defaults to the workspace root."
                    },
                    "glob": {
                      "type": "string",
                      "description": "Optional file-name glob such as *.cs."
                    },
                    "caseSensitive": {
                      "type": "boolean",
                      "description": "Match case exactly. Defaults to false (case-insensitive)."
                    },
                    "offset": {
                      "type": "integer",
                      "description": "1-based candidate file to start from."
                    },
                    "limit": {
                      "type": "integer",
                      "description": "Maximum number of candidate files to return, up to {{WorkspaceLimits.MaximumSearchFiles}}; defaults to {{WorkspaceLimits.DefaultSearchFileLimit}}."
                    }
                  },
                  "required": ["query"]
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

        if (!ToolArguments.TryReadRequiredString(call.Arguments, "query", out var query)
            || !ToolArguments.TryReadOptionalString(call.Arguments, "path", out var relativePath)
            || !ToolArguments.TryReadOptionalString(call.Arguments, "glob", out var globText)
            || !ToolArguments.TryReadOptionalBoolean(call.Arguments, "caseSensitive", out var caseSensitive)
            || !ToolArguments.TryReadOptionalInt32(call.Arguments, "offset", out var offset)
            || !ToolArguments.TryReadOptionalInt32(call.Arguments, "limit", out var limit))
        {
            return new ToolOutput(
                "Arguments must include query, with optional path and glob strings, "
                + "caseSensitive boolean, and offset and limit integers.",
                ToolResultStatus.Failure);
        }

        if (offset is <= 0 || limit is <= 0)
        {
            return new ToolOutput("offset and limit must be positive when supplied.", ToolResultStatus.Failure);
        }

        var options = RegexOptions.CultureInvariant;
        if (caseSensitive != true)
        {
            options |= RegexOptions.IgnoreCase;
        }

        Regex regex;
        try
        {
            regex = new Regex(query, options, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException exception)
        {
            return new ToolOutput("Invalid regular expression: " + exception.Message, ToolResultStatus.Failure);
        }

        GlobPattern? fileGlob = null;
        if (!string.IsNullOrWhiteSpace(globText)
            && !GlobPattern.TryCreate(globText, out fileGlob, out var globError))
        {
            return new ToolOutput(globError, ToolResultStatus.Failure);
        }

        if (!TextSearchFiles.TryEnumerate(_workspace, relativePath, out var files, out var error, cancellationToken))
        {
            return new ToolOutput(error, ToolResultStatus.Failure);
        }

        var candidates = new List<Candidate>();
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

            var nameMatch = TryIsMatch(regex, relative);
            var count = 0;
            var capped = false;
            List<PreviewLine>? previews = null;
            using var reader = await TextSearchFiles.OpenTextAsync(file, cancellationToken);
            if (reader is not null)
            {
                var lineNumber = 0;
                while (await reader.ReadLineAsync(cancellationToken) is { } line)
                {
                    lineNumber++;
                    if (!TryIsMatch(regex, line))
                    {
                        continue;
                    }

                    if (count >= WorkspaceLimits.MaximumSearchMatchesPerFile)
                    {
                        capped = true;
                        break;
                    }

                    count++;
                    if (count <= WorkspaceLimits.MaximumSearchPreviewLinesPerFile)
                    {
                        previews ??= [];
                        var text = line.Length > WorkspaceLimits.MaximumSearchPreviewCharacters
                            ? line[..WorkspaceLimits.MaximumSearchPreviewCharacters] + "..."
                            : line;
                        previews.Add(new PreviewLine(lineNumber, text));
                    }
                }
            }

            if (nameMatch || count > 0)
            {
                candidates.Add(new Candidate(relative, nameMatch, count, capped, previews));
            }
        }

        if (candidates.Count == 0)
        {
            return new ToolOutput("No matches.");
        }

        candidates.Sort(static (left, right) =>
        {
            if (left.NameMatch != right.NameMatch)
            {
                return left.NameMatch ? -1 : 1;
            }

            if (left.Count != right.Count)
            {
                return right.Count.CompareTo(left.Count);
            }

            return string.CompareOrdinal(left.RelativePath, right.RelativePath);
        });

        var start = offset ?? 1;
        if (start > candidates.Count)
        {
            var noun = candidates.Count == 1 ? "file" : "files";
            return new ToolOutput(
                $"Search matched {candidates.Count} {noun}; offset {start} is past the end.",
                ToolResultStatus.Failure);
        }

        var maximum = Math.Min(
            limit ?? WorkspaceLimits.DefaultSearchFileLimit,
            WorkspaceLimits.MaximumSearchFiles);
        return new ToolOutput(RenderPage(candidates, start, maximum, cancellationToken));
    }

    private static string RenderPage(
        List<Candidate> candidates,
        int start,
        int maximum,
        CancellationToken cancellationToken)
    {
        var pageCount = Math.Min(maximum, candidates.Count - start + 1);
        var builder = new StringBuilder();
        var entry = new StringBuilder();
        // Reserve enough room to resume even when the character cap shortens the page.
        var maximumNote = Continuation(pageCount, candidates.Count, candidates.Count);
        var shown = 0;
        for (; shown < pageCount; shown++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entry.Clear();
            AppendCandidate(entry, candidates[start - 1 + shown]);
            if (builder.Length + entry.Length + maximumNote.Length + 1 > WorkspaceLimits.MaximumToolOutputCharacters)
            {
                break;
            }

            builder.Append(entry);
        }

        if (start - 1 + shown < candidates.Count)
        {
            ToolOutputText.AppendLine(builder, Continuation(shown, candidates.Count, start + shown));
        }

        return builder.ToString().TrimEnd();
    }

    private static string Continuation(int shown, int total, int next) =>
        $"[showing {shown} of {total} files; continue with offset {next}]";

    private static bool TryIsMatch(Regex regex, string text)
    {
        try
        {
            return regex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static void AppendCandidate(StringBuilder builder, Candidate candidate)
    {
        builder.Append(candidate.RelativePath);
        if (candidate.NameMatch)
        {
            builder.Append("  (name)");
        }

        if (candidate.Count > 0)
        {
            builder.Append(candidate.NameMatch ? " " : "  ");
            builder.Append(candidate.Count);
            if (candidate.Capped)
            {
                builder.Append('+');
            }

            builder.Append(candidate.Count == 1 && !candidate.Capped ? " match" : " matches");
        }

        builder.Append(ToolOutputText.LineSeparator);
        if (candidate.Previews is null)
        {
            return;
        }

        foreach (var preview in candidate.Previews)
        {
            ToolOutputText.AppendLine(builder, $"  {preview.LineNumber}: {preview.Text}");
        }
    }

    private sealed record Candidate(
        string RelativePath,
        bool NameMatch,
        int Count,
        bool Capped,
        List<PreviewLine>? Previews);

    private sealed record PreviewLine(int LineNumber, string Text);
}
