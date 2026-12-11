using System.Globalization;
using System.Text;
using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Pursue;

namespace CrystalCode.Run;

/// <summary>
/// Projects the turn events of one conversation, the parent or one child,
/// onto JSON events. Text and thinking are emitted once per segment. A tool
/// result is paired with its call only by call id.
/// </summary>
internal sealed class RunJsonStream
{
    private readonly Action<string, Action<Utf8JsonWriter>> _emit;
    private readonly bool _showThinking;
    private int _round;
    private bool _roundOpen;
    private readonly StringBuilder _reply = new();
    private readonly StringBuilder _thinking = new();
    private readonly ReasoningStreamText _thinkingText = new();
    private readonly Dictionary<string, ToolCall> _calls = new(StringComparer.Ordinal);

    public RunJsonStream(Action<string, Action<Utf8JsonWriter>> emit, bool showThinking)
    {
        ArgumentNullException.ThrowIfNull(emit);
        _emit = emit;
        _showThinking = showThinking;
    }

    public void Apply(SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        switch (sessionEvent)
        {
            case StreamReceived received:
                Append(received.StreamEvent);
                break;
            case ModelRoundStarted:
                _round++;
                _roundOpen = true;
                Emit("round_started", static _ => { });
                break;
            case ModelRoundFinished round:
                FinishRound(round.Reason, round.Usage);
                break;
            case ApprovalReviewing reviewing:
                WriteApproval(reviewing.Call.CallId, reviewing.Stage.Value, "started", "review_started");
                break;
            case ApprovalDecisionReported decision:
                WriteApproval(decision.CallId, decision.Stage, decision.Outcome, decision.Reason);
                break;
            case OperatorInputUnavailable unavailable:
                Emit("input_unavailable", writer =>
                {
                    writer.WriteString("source", unavailable.Source);
                    if (unavailable.CallId is { } callId)
                    {
                        writer.WriteString("callId", callId);
                    }
                });
                break;
            case CompactionStarted compaction:
                Emit("compaction_started", writer =>
                {
                    writer.WriteString("id", compaction.Id);
                    writer.WriteBoolean("manual", compaction.Manual);
                });
                break;
            case CompactionFinished compaction:
                Emit("compaction_finished", writer =>
                {
                    writer.WriteString("id", compaction.Id);
                    writer.WriteString("status", compaction.Status);
                });
                break;
            case ModelRoundClosed:
                Flush();
                break;
            case ToolCallsIssued issued:
                Flush();
                foreach (var call in issued.Calls)
                {
                    _calls[call.CallId] = call;
                    Emit("tool_issued", writer =>
                    {
                        writer.WriteString("callId", call.CallId);
                        writer.WriteString("name", call.Name);
                        writer.WriteString("inputKind", call.InputKind.Value);
                    });
                }

                break;
            case ToolResultsReceived received:
                Flush();
                foreach (var result in received.Results)
                {
                    WriteTool(result);
                }

                break;
            case ErrorWritten error:
                Flush();
                Emit("error", writer =>
                {
                    writer.WriteString("reasonCode", error.TurnFailure ? "turn_failed" : "session_error");
                    writer.WriteBoolean("turnFailure", error.TurnFailure);
                    writer.WriteString("message", error.Failure?.ToDisplayText() ?? error.Text);
                    if (error.Failure is { } failure)
                    {
                        writer.WriteStartObject("failure");
                        writer.WriteString("summary", failure.Summary);
                        if (failure.HttpStatusCode is int statusCode)
                        {
                            writer.WriteNumber("httpStatusCode", statusCode);
                        }

                        if (failure.ErrorCode is not null)
                        {
                            writer.WriteString("errorCode", failure.ErrorCode);
                        }

                        writer.WriteString("message", failure.Message);
                        if (failure.ProviderMessage is not null)
                        {
                            writer.WriteString("providerMessage", failure.ProviderMessage);
                        }
                        writer.WriteEndObject();
                    }
                });
                break;
            case NoteWritten note:
                Flush();
                Emit("note", writer => writer.WriteString("message", note.Text));
                break;
            case PursueChecked pursueChecked:
                Flush();
                Emit("pursue_check", writer =>
                {
                    writer.WriteNumber("index", pursueChecked.Index);
                    writer.WriteString("verdict", pursueChecked.Verdict);
                    writer.WriteString("reason", pursueChecked.Reason);
                    writer.WriteString("nextStep", pursueChecked.NextStep);
                });
                break;
            case PursueChanged { Pursue: { Status: not PursueStatus.Active } stopped }:
                Flush();
                Emit("pursue", writer =>
                {
                    writer.WriteString("status", PursueState.StatusToken(stopped.Status));
                    writer.WriteString("reasonCode", stopped.ReasonCode);
                    writer.WriteString("reason", stopped.Reason);
                    writer.WriteNumber("checks", stopped.Checks);
                    writer.WriteNumber("continuations", stopped.Continuations);
                });
                break;
            case RetryScheduled retry:
                // The failed attempt's partial output is replaced by the retry.
                _reply.Clear();
                _thinking.Clear();
                _thinkingText.Reset();
                Emit(
                    "retry",
                    writer =>
                    {
                        writer.WriteNumber("attempt", retry.Attempt.Attempt);
                        writer.WriteNumber("delaySeconds", retry.Attempt.Delay.TotalSeconds);
                    });
                break;
            default:
                break;
        }
    }

    public void Close(string reason)
    {
        FinishRound(reason, null);
        Flush();
        _calls.Clear();
    }

    private void FinishRound(string reason, TokenUsage? usage)
    {
        if (!_roundOpen)
        {
            return;
        }

        Flush();
        Emit("round_finished", writer =>
        {
            writer.WriteString("reason", reason);
            RunJsonLog.WriteUsage(writer, "usage", usage);
            if (_calls.Count > 0)
            {
                writer.WriteStartArray("unresolvedCallIds");
                foreach (var callId in _calls.Keys)
                {
                    writer.WriteStringValue(callId);
                }

                writer.WriteEndArray();
            }
        });
        _roundOpen = false;
        _calls.Clear();
    }

    private void WriteApproval(string callId, string stage, string outcome, string reason) =>
        Emit("approval", writer =>
        {
            writer.WriteString("callId", callId);
            writer.WriteString("stage", stage);
            writer.WriteString("outcome", outcome);
            writer.WriteString("reasonCode", reason);
        });

    private void Emit(string type, Action<Utf8JsonWriter> write)
    {
        if (!_roundOpen)
        {
            _emit(type, write);
            return;
        }

        _emit(type, writer =>
        {
            writer.WriteNumber("round", _round);
            write(writer);
        });
    }

    private void Flush()
    {
        var thinking = Take(_thinking);
        _thinkingText.Reset();
        if (thinking.Length > 0)
        {
            Emit("reasoning", writer => writer.WriteString("text", thinking));
        }

        var text = Take(_reply);
        if (text.Length > 0)
        {
            Emit("text", writer => writer.WriteString("text", text));
        }
    }

    private void Append(ChatStreamEvent streamEvent)
    {
        switch (streamEvent)
        {
            case ChatTextDelta text:
                _reply.Append(text.Text);
                break;
            case ChatReasoningTextDelta reasoning when _showThinking:
                _thinking.Append(_thinkingText.Next(reasoning));
                break;
            default:
                break;
        }
    }

    private void WriteTool(ToolResult result)
    {
        _calls.Remove(result.CallId, out var call);
        var images = AttachmentMarkerText.ImageMatches(result.Text)
            .Select(static match => int.TryParse(match.Groups[1].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var number) ? number : 0)
            .Where(static number => number > 0)
            .Distinct()
            .ToArray();
        Emit(
            "tool_result",
            writer =>
            {
                writer.WriteString("callId", result.CallId);
                if (call is not null)
                {
                    writer.WriteString("name", call.Name);
                    writer.WriteString("inputKind", call.InputKind.Value);
                    if (call.InputKind == ToolInputKind.Text)
                    {
                        writer.WriteString("arguments", call.Arguments);
                    }
                    else
                    {
                        WriteArguments(writer, call.Arguments);
                    }
                }

                writer.WriteString(
                    "status",
                    result.Status == ToolResultStatus.Success ? "success" : "failure");
                writer.WriteString(
                    "output",
                    AttachmentMarkerText.Display(result.Text).Replace("\r\n", "\n", StringComparison.Ordinal));
                if (images.Length > 0)
                {
                    writer.WritePropertyName("images");
                    writer.WriteStartArray();
                    foreach (var number in images)
                    {
                        writer.WriteNumberValue(number);
                    }

                    writer.WriteEndArray();
                }
            });
    }

    private static void WriteArguments(Utf8JsonWriter writer, string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            writer.WriteString("arguments", string.Empty);
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(arguments);
            writer.WritePropertyName("arguments");
            document.RootElement.WriteTo(writer);
        }
        catch (JsonException)
        {
            writer.WriteString("arguments", arguments);
        }
    }

    private static string Take(StringBuilder buffer)
    {
        var text = buffer.ToString();
        buffer.Clear();
        return text;
    }
}
