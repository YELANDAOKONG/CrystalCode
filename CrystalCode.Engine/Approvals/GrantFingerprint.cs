using System.Text.Json;

using Crystal.Tools;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Images;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Approvals;

internal static class GrantFingerprint
{
    public static string Create(ToolCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.Name switch
        {
            WriteTool.ToolName when WriteTool.TryRead(call.Arguments, out var path, out _) =>
                path.Replace('\\', '/'),
            EditTool.ToolName when EditTool.TryRead(call.Arguments, out var path, out _, out _) =>
                path.Replace('\\', '/'),
            MultiEditTool.ToolName => JsonSerializer.Serialize(
                MultiEditTool.PathsOf(call.Arguments).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
            ApplyPatchTool.ToolName when ApplyPatchTool.TryReadPaths(call.Arguments, out var patchPaths)
                && patchPaths.Count > 0 =>
                string.Join('\n', patchPaths.Select(static p => p.Replace('\\', '/')).Distinct().Order(StringComparer.Ordinal)),
            MultiReadTool.ToolName => JsonSerializer.Serialize(
                MultiReadTool.PathsOf(call.Arguments).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
            ReadTool.ToolName when ToolArguments.TryReadRequiredString(call.Arguments, "path", out var readPath) =>
                readPath.Replace('\\', '/'),
            DescribeImageTool.ToolName or ViewResourceTool.ImageToolName
                or ViewResourceTool.AudioToolName or ViewResourceTool.VideoToolName or ViewResourceTool.DocumentToolName
                or DescribeResourceTool.AudioToolName or DescribeResourceTool.VideoToolName
                or DescribeResourceTool.DocumentToolName
                when ToolArguments.TryReadRequiredString(call.Arguments, "path", out var mediaPath) =>
                mediaPath.Replace('\\', '/'),
            ListTool.ToolName when ToolArguments.TryReadOptionalString(call.Arguments, "path", out var listPath)
                && !string.IsNullOrWhiteSpace(listPath) =>
                listPath.Replace('\\', '/'),
            TreeTool.ToolName when ToolArguments.TryReadOptionalString(call.Arguments, "path", out var treePath)
                && !string.IsNullOrWhiteSpace(treePath) =>
                treePath.Replace('\\', '/'),
            GlobTool.ToolName when ToolArguments.TryReadRequiredString(call.Arguments, "path", out var globPath) =>
                globPath.Replace('\\', '/'),
            GrepTool.ToolName when ToolArguments.TryReadRequiredString(call.Arguments, "path", out var grepPath) =>
                grepPath.Replace('\\', '/'),
            SearchTool.ToolName when ToolArguments.TryReadRequiredString(call.Arguments, "path", out var searchPath) =>
                searchPath.Replace('\\', '/'),
            BashTool.ToolName when BashTool.TryReadCommand(call.Arguments, out var command) =>
                command,
            BackgroundBashStartTool.ToolName when BashTool.TryReadCommand(call.Arguments, out var backgroundCommand) =>
                backgroundCommand,
            BackgroundBashStatusTool.ToolName
                or BackgroundBashLogsTool.ToolName
                or BackgroundBashStopTool.ToolName
                when ToolArguments.TryReadRequiredString(call.Arguments, "taskId", out var taskId) =>
                taskId,
            _ => call.Name
        };
    }
}
