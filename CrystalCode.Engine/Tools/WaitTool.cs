using System.Globalization;

using Crystal.Tools;

namespace CrystalCode.Engine.Tools;

/// <summary>
/// Pauses tool execution for a cancellable duration of at most 600 seconds.
/// </summary>
public sealed class WaitTool : ITool
{
    public const string ToolName = "wait";

    private const int MaximumSeconds = 600;
    private const long MillisecondsPerSecond = 1000;
    private const long MaximumMilliseconds = MaximumSeconds * MillisecondsPerSecond;

    public ToolDefinition Definition { get; } = ToolDefinition.Json(
        ToolName,
        ToolSchema.Parse(
            """
            {
              "type": "object",
              "properties": {
                "duration": {
                  "type": "integer",
                  "minimum": 0,
                  "description": "How long to wait. Must be a non-negative integer. Maximum 600 seconds or 600000 milliseconds."
                },
                "isMilliseconds": {
                  "type": "boolean",
                  "description": "True interprets duration as milliseconds. False interprets it as seconds."
                }
              },
              "required": ["duration", "isMilliseconds"]
            }
            """),
        "Waits for the requested duration without starting a shell process. "
        + "The maximum wait per call is 600 seconds. Longer requests are rejected before waiting. "
        + "User cancellation and turn budgets still apply. "
        + "Waiting does not confirm that a background task or external condition has completed.");

    public async ValueTask<ToolOutput> InvokeAsync(
        ToolCall call,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryReadDuration(call.Arguments, out var duration, out var isMilliseconds))
        {
            return new ToolOutput(
                "Arguments must include a non-negative integer duration and a boolean isMilliseconds.",
                ToolResultStatus.Failure);
        }

        var milliseconds = isMilliseconds ? duration : duration * MillisecondsPerSecond;
        if (milliseconds > MaximumMilliseconds)
        {
            return new ToolOutput("Requested wait exceeds the maximum of 600 seconds.", ToolResultStatus.Failure);
        }

        await Task.Delay(TimeSpan.FromMilliseconds(milliseconds), cancellationToken);
        var unit = isMilliseconds
            ? (duration == 1 ? "millisecond" : "milliseconds")
            : (duration == 1 ? "second" : "seconds");
        return new ToolOutput($"Waited {duration.ToString(CultureInfo.InvariantCulture)} {unit}.");
    }

    internal static bool TryReadDuration(string arguments, out int duration, out bool isMilliseconds)
    {
        duration = 0;
        isMilliseconds = false;
        if (!ToolArguments.IsObjectOrEmpty(arguments)
            || !ToolArguments.TryReadOptionalInt32(arguments, "duration", out var value)
            || value is null or < 0
            || !ToolArguments.TryReadOptionalBoolean(arguments, "isMilliseconds", out var milliseconds)
            || milliseconds is null)
        {
            return false;
        }

        duration = value.Value;
        isMilliseconds = milliseconds.Value;
        return true;
    }
}
