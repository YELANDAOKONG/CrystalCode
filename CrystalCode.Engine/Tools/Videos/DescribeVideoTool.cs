using Crystal.Tools;

namespace CrystalCode.Engine.Tools.Videos;

/// <summary>
/// Describes a video file through a configured video model so a model that
/// cannot watch video can still read one.
/// </summary>
public sealed class DescribeVideoTool : ITool
{
    public const string ToolName = "describe_video";

    private const string ToolDescription =
        "Describes a video file through a video model and returns text. "
        + "path may be workspace-relative or absolute. "
        + "Paths inside the workspace run without asking. "
        + "Paths outside the workspace require approval unless covered by session read or write access. "
        + "Use question when you need a specific answer from the video. "
        + "MP4, MOV, WebM, AVI, FLV, MPEG, WMV, and 3GPP files up to 20 MiB are accepted.";

    private readonly Workspace _workspace;
    private readonly VideoDescriber _describer;

    public DescribeVideoTool(Workspace workspace, VideoDescriber describer)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(describer);
        _workspace = workspace;
        _describer = describer;
        Definition = ToolDefinition.Json(
            ToolName,
            ToolSchema.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "path": {
                      "type": "string",
                      "description": "Workspace-relative or absolute video path."
                    },
                    "question": {
                      "type": "string",
                      "description": "Optional question to answer from the video."
                    }
                  },
                  "required": ["path"]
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

        if (!VideoAccess.TryLoad(_workspace, path, out var video, out var error) || video is null)
        {
            return new ToolOutput(error, ToolResultStatus.Failure);
        }

        try
        {
            var text = await _describer.DescribeAsync(
                video.Data,
                video.MimeType,
                question,
                cancellationToken);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new ToolOutput(
                    "The video model returned no description.",
                    ToolResultStatus.Failure);
            }

            return new ToolOutput(ToolOutputText.Truncate(text.Trim()));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new ToolOutput(
                "The video model failed: " + exception.Message,
                ToolResultStatus.Failure);
        }
    }
}
