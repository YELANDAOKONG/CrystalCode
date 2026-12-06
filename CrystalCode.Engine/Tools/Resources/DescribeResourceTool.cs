using Crystal.Tools;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Tools.Resources;

/// <summary>
/// Describes an audio, video, or document file through its configured
/// description model so a model that cannot read it can still use it.
/// </summary>
public sealed class DescribeResourceTool : ITool
{
    public const string AudioToolName = "describe_audio";
    public const string VideoToolName = "describe_video";
    public const string DocumentToolName = "describe_document";

    private readonly Workspace _workspace;
    private readonly ResourceKind _kind;
    private readonly ResourceDescriber _describer;
    private readonly string _word;

    public DescribeResourceTool(Workspace workspace, ResourceKind kind, ResourceDescriber describer)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(describer);
        if (kind == ResourceKind.Image)
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Images use describe_image.");
        }

        _workspace = workspace;
        _kind = kind;
        _describer = describer;
        _word = ResourceKinds.Word(kind);
        Definition = ToolDefinition.Json(
            NameOf(kind),
            ToolSchema.Parse(
                $$"""
                {
                  "type": "object",
                  "properties": {
                    "path": {
                      "type": "string",
                      "description": "Workspace-relative or absolute {{_word}} path."
                    },
                    "question": {
                      "type": "string",
                      "description": "Optional question to answer from the {{_word}}."
                    }
                  },
                  "required": ["path"]
                }
                """),
            $"Describes a {_word} file through a {_word} model and returns text. "
            + "path may be workspace-relative or absolute. "
            + "Paths inside the workspace run without asking. "
            + "Paths outside the workspace require approval unless covered by session read or write access. "
            + $"Use question when you need a specific answer from the {_word}. "
            + $"{ResourceFile.Formats(kind)} files up to 20 MiB can be sent inline, subject to the provider's request limit. "
            + "Files that exceed the inline limit require upload support from the selected description model.");
    }

    public ToolDefinition Definition { get; }

    public static string NameOf(ResourceKind kind) => "describe_" + ResourceKinds.Word(kind);

    public async ValueTask<ToolOutput> InvokeAsync(
        ToolCall call,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(call);
        if (!ToolArguments.TryReadRequiredString(call.Arguments, "path", out var path)
            || !ToolArguments.TryReadOptionalString(call.Arguments, "question", out var question))
        {
            return new ToolOutput(
                "Arguments must include path, with an optional question string.",
                ToolResultStatus.Failure);
        }

        if (string.IsNullOrWhiteSpace(question))
        {
            question = null;
        }

        if (!ReadablePath.TryResolve(_workspace, path, out var fullPath, out var error))
        {
            return new ToolOutput(error, ToolResultStatus.Failure);
        }

        try
        {
            var text = await _describer.DescribeFileAsync(_kind, fullPath, question, cancellationToken);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new ToolOutput(
                    $"The {_word} model returned no description.",
                    ToolResultStatus.Failure);
            }

            return new ToolOutput(ToolOutputText.Truncate(text.Trim()));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ResourceInputException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ToolOutput(exception.Message, ToolResultStatus.Failure);
        }
        catch (Exception exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ToolOutput(
                $"The {_word} model failed: " + exception.Message,
                ToolResultStatus.Failure);
        }
    }
}
