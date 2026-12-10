using Crystal.Tools;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Engine.Tools.Resources;

/// <summary>
/// Describes an image, audio, video, or document file through its configured
/// description model so a model that cannot read it can still use it.
/// </summary>
public sealed class DescribeResourceTool : ITool
{
    public const string ImageToolName = "describe_image";
    public const string AudioToolName = "describe_audio";
    public const string VideoToolName = "describe_video";
    public const string DocumentToolName = "describe_document";

    internal static IReadOnlyList<string> Names { get; } = [ImageToolName, AudioToolName, VideoToolName, DocumentToolName];

    private readonly Workspace _workspace;
    private readonly ResourceKind _kind;
    private readonly ResourceDescriber _describer;
    private readonly string _word;

    public DescribeResourceTool(Workspace workspace, ResourceKind kind, ResourceDescriber describer)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(describer);
        _workspace = workspace;
        _kind = kind;
        _describer = describer;
        _word = ResourceKinds.Word(kind);
        // Tool descriptions are model-facing prompts and retain their existing wording.
        var (subject, inputLimit) = kind switch
        {
            ResourceKind.Image => ("an image file through a vision model", "PNG, JPEG, GIF, and WebP files up to 20 MiB are accepted."),
            _ => ($"a {_word} file through a {_word} model",
                $"{ResourceFile.Formats(kind)} files up to 20 MiB can be sent inline, subject to the provider's request limit. "
                + "Files that exceed the inline limit require upload support from the selected description model.")
        };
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
            $"Describes {subject} and returns text. "
            + "path may be workspace-relative or absolute. "
            + "Paths inside the workspace run without asking. "
            + "Paths outside the workspace require approval unless covered by session read or write access. "
            + $"Use question when you need a specific answer from the {_word}. "
            + inputLimit);
    }

    public ToolDefinition Definition { get; }

    public static string NameOf(ResourceKind kind) => kind switch
    {
        ResourceKind.Image => ImageToolName,
        ResourceKind.Audio => AudioToolName,
        ResourceKind.Video => VideoToolName,
        ResourceKind.Document => DocumentToolName,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown resource kind.")
    };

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
            var message = exception is FileAttachmentPreparationException preparation
                ? AttachmentFailureMessage(preparation)
                : exception.Message;
            return new ToolOutput($"The {_word} model failed: " + message, ToolResultStatus.Failure);
        }
    }

    private static string AttachmentFailureMessage(FileAttachmentPreparationException exception) =>
        exception.InnerException switch
        {
            ChatProviderException { StatusCode: 401 or 403 }
                or ChatProviderException { ErrorCode: "API_KEY_INVALID" or "API_KEY_EXPIRED" or "API_KEY_SERVICE_BLOCKED" } =>
                "The provider rejected the credentials or permissions for the file upload.",
            ChatProviderException { StatusCode: 429 } =>
                "The provider's file upload quota or rate limit was reached.",
            TimeoutException or ChatProviderException { StatusCode: 408 or 504 } =>
                "The file upload or processing timed out.",
            _ => exception.Message
        };
}
