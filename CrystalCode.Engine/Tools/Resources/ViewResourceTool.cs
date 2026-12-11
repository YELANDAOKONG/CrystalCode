using System.Text.Json;

using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Tools;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Tools.Resources;

/// <summary>Returns a local image, audio, video, or document file to the current model.</summary>
public sealed class ViewResourceTool : IMultimodalTool
{
    private const string NamePrefix = "view_";

    public const string ImageToolName = NamePrefix + "image";
    public const string AudioToolName = NamePrefix + "audio";
    public const string VideoToolName = NamePrefix + "video";
    public const string DocumentToolName = NamePrefix + "document";

    private static readonly JsonElement PathSchema = ToolSchema.Parse(
        """
        {
          "type": "object",
          "properties": {
            "path": {
              "type": "string",
              "description": "Workspace-relative or absolute file path."
            }
          },
          "required": ["path"]
        }
        """);

    internal static IReadOnlyList<string> Names { get; } = Array.AsReadOnly(ResourceKinds.All.Select(NameOf).ToArray());

    private readonly Workspace _workspace;
    private readonly ResourceKind _kind;

    public ViewResourceTool(Workspace workspace, ResourceKind kind)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _workspace = workspace;
        _kind = kind;
        var word = ResourceKinds.Word(kind);
        Definition = ToolDefinition.Json(
            NameOf(kind),
            PathSchema,
            $"Loads a local {word} file for you to inspect directly. "
            + "path may be workspace-relative or absolute. "
            + "Paths inside the workspace run without asking. "
            + "Paths outside the workspace require approval unless covered by session read or write access. "
            + $"Supported formats ({ResourceFile.Formats(kind)}) are accepted up to 20 MiB, subject to the provider's request limit.");
    }

    public ToolDefinition Definition { get; }

    public static string NameOf(ResourceKind kind) => NamePrefix + ResourceKinds.Word(kind);

    internal static bool IsAvailable(ResourceKind kind, ModelSettings model, MultimodalChatCapabilities capabilities) =>
        ResourceKinds.Accepts(model, kind) && capabilities.SupportsTools
        && capabilities.Inputs.Any(input => input.Modality == ResourceKinds.Modality(kind)
            && input.SourceKinds.Contains(MediaSourceKind.Inline));

    internal static IEnumerable<IMultimodalTool> ForSession(
        Workspace workspace, ModelSettings model, MultimodalChatCapabilities capabilities) =>
        ResourceKinds.All.Where(kind => IsAvailable(kind, model, capabilities))
            .Select(kind => new ViewResourceTool(workspace, kind));

    public async ValueTask<MultimodalToolOutput> InvokeAsync(
        MultimodalToolCall call,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(call);
        if (!ToolArguments.TryReadRequiredString(call.Arguments, "path", out var path))
        {
            return Failed("Arguments must include path.");
        }

        if (!ReadablePath.TryResolve(_workspace, path, out var fullPath, out var error))
        {
            return Failed(error);
        }

        var title = ResourceKinds.Title(_kind);
        try
        {
            await using var stream = ResourceFile.Open(fullPath);
            var length = stream.Length;
            if (length > ResourceFile.MaximumBytes)
            {
                return Failed($"The {ResourceKinds.Word(_kind)} file exceeds the 20 MiB host limit.");
            }

            var (resource, _) = await ResourceFile.ReadInlineAsync(
                _kind, stream, (int)length, Path.GetFileName(fullPath), cancellationToken);
            return new MultimodalToolOutput([new TextContent($"{title} loaded."), resource]);
        }
        catch (ResourceInputException exception)
        {
            return Failed(exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Failed($"The {ResourceKinds.Word(_kind)} file could not be read.");
        }
    }

    private static MultimodalToolOutput Failed(string text) =>
        new([new TextContent(text)], MultimodalToolResultStatus.Failure);
}
