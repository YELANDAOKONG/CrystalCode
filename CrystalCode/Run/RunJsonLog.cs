using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

using Crystal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Pursue;
using CrystalCode.Run.Interfaces;

namespace CrystalCode.Run;

/// <summary>
/// JSON Lines transcript for one unattended run. Each stdout line is one
/// object with <c>type</c>, <c>timestamp</c>, and the session ID once known. Child
/// events use the parent shapes under a <c>child_</c> type prefix and add
/// <c>childSessionID</c> and <c>invocationID</c>. Thinking text is emitted
/// only when requested. The observer is called from the turn thread and from
/// concurrent child invocations.
/// </summary>
internal sealed class RunJsonLog : IRunLog
{
    private const int MaximumRetainedCapacity = 256 * 1024;
    private const string ChildPrefix = "child_";

    private readonly TextWriter _output;
    private readonly bool _showThinking;
    private readonly object _gate = new();
    private readonly RunJsonStream _parent;
    private readonly Dictionary<(string SessionId, Guid InvocationId), RunJsonStream> _children = [];
    private ArrayBufferWriter<byte> _buffer = new();
    private PursueState? _pursue;
    private long _sequence;
    private string _sessionId = string.Empty;
    private bool _turnOpen;
    private bool _finished;

    public RunJsonLog(TextWriter output, bool showThinking)
    {
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
        _showThinking = showThinking;
        _parent = new RunJsonStream(Emit, showThinking);
    }

    public void Start()
    {
        lock (_gate)
        {
            Emit("run_started");
        }
    }

    public void BindSession(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
        {
            _sessionId = sessionId.Trim();
        }
    }

    public void Finish(RunResult result)
    {
        lock (_gate)
        {
            if (_finished)
            {
                return;
            }

            _finished = true;
            var reason = result.TurnReason?.Value
                ?? (result.Code == RunExit.Interrupted ? TurnStopReason.Interrupted : TurnStopReason.Failed).Value;
            foreach (var child in _children.Values)
            {
                child.Close(reason);
            }

            _children.Clear();
            _parent.Close(reason);
            if (_turnOpen)
            {
                _turnOpen = false;
                Emit("turn_finished", writer => writer.WriteString("reason", reason));
            }

            WriteResult(result);
        }
    }

    private void WriteResult(RunResult result) => Emit("run_finished", writer =>
    {
        writer.WriteString("status", RunExit.Token(result.Code));
        writer.WriteString("reasonCode", result.Reason);
        writer.WriteNumber("exitCode", result.Code);
        if (result.Closure is { } closure)
        {
            writer.WriteBoolean("sessionSaved", closure.Saved);
        }

        if (result.CloseFailure is not null)
        {
            writer.WriteString("closeFailure", result.CloseFailure);
        }

        if (result.TurnReason is { } turn)
        {
            writer.WriteString("turnStopReason", turn.Value);
        }

        if (_pursue is { Status: not PursueStatus.Active } pursue)
        {
            writer.WriteString("pursueStatus", PursueState.StatusToken(pursue.Status));
            writer.WriteString("pursueReasonCode", pursue.ReasonCode);
        }
    });

    public void OnEvent(SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        lock (_gate)
        {
            if (_finished)
            {
                return;
            }

            switch (sessionEvent)
            {
                case ChildSessionChanged child:
                    WriteChildStatus(child);
                    break;
                case ChildEventReceived child:
                    ChildStream(child.ChildSessionId, child.InvocationId).Apply(child.Event);
                    break;
                case TurnStarted:
                    _turnOpen = true;
                    Emit("turn_started");
                    break;
                case TurnFinished finished:
                    _parent.Close(finished.Result.StopReason.Value);
                    _turnOpen = false;
                    WriteTurnFinished(finished);
                    break;
                case PursueChanged changed:
                    _pursue = changed.Pursue;
                    _parent.Apply(changed);
                    break;
                default:
                    _parent.Apply(sessionEvent);
                    break;
            }
        }
    }

    private RunJsonStream ChildStream(string childSessionId, Guid invocationId)
    {
        var key = (childSessionId, invocationId);
        if (!_children.TryGetValue(key, out var stream))
        {
            stream = new RunJsonStream(
                (type, write) => Emit(
                    ChildPrefix + type,
                    writer =>
                    {
                        WriteChildIdentity(writer, childSessionId, invocationId);
                        write(writer);
                    }),
                _showThinking);
            _children.Add(key, stream);
        }

        return stream;
    }

    private void WriteChildStatus(ChildSessionChanged changed)
    {
        var child = changed.Child;
        // A settled child flushes its last segment before its final status.
        // A later continuation of the same child is a new invocation.
        if (child.Status is not ("queued" or "running")
            && _children.Remove((child.Id, changed.InvocationId), out var stream))
        {
            stream.Close(child.Status);
        }

        Emit(
            ChildPrefix + "status",
            writer =>
            {
                WriteChildIdentity(writer, child.Id, changed.InvocationId);
                writer.WriteString("agent", child.Agent);
                writer.WriteString("label", child.Label);
                writer.WriteString("status", child.Status);
                writer.WriteNumber("modelCalls", child.ModelCalls);
                writer.WriteNumber("toolCalls", child.ToolCalls);
                writer.WritePropertyName("images");
                writer.WriteStartArray();
                foreach (var image in child.Attachments.Where(static attachment =>
                    attachment.Kind == ResourceKind.Image))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("number", image.Number);
                    writer.WriteString("mimeType", image.MimeType);
                    writer.WriteString("contentHash", image.ContentHash);
                    writer.WriteString("source", "child_tool");
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                if (child.CumulativeUsage is { } usage)
                {
                    WriteUsage(
                        writer,
                        "usage",
                        usage.InputTokenCount,
                        usage.OutputTokenCount,
                        usage.ReasoningTokenCount);
                }
            });
    }

    private void WriteTurnFinished(TurnFinished finished)
    {
        Emit(
            "turn_finished",
            writer =>
            {
                writer.WriteString("reason", finished.Result.StopReason.Value);
                writer.WriteNumber("modelCalls", finished.Result.ModelCallCount);
                writer.WriteNumber("toolCalls", finished.Result.ToolCallCount);
                // Usage is omitted when a provider did not report every round.
                WriteUsage(writer, "usage", finished.Result.AccumulatedUsage);
                WriteUsage(writer, "lastRequestUsage", finished.Usage);
                WriteUsage(writer, "cumulativeUsage", finished.CumulativeUsage);
                writer.WriteNumber("contextWindow", finished.ContextWindow);
            });
    }

    private static void WriteChildIdentity(Utf8JsonWriter writer, string childSessionId, Guid invocationId)
    {
        writer.WriteString("childSessionID", childSessionId);
        writer.WriteString("invocationID", invocationId);
    }

    internal static void WriteUsage(Utf8JsonWriter writer, string name, TokenUsage? usage)
    {
        if (usage is null)
        {
            return;
        }

        WriteUsage(
            writer,
            name,
            usage.InputTokenCount,
            usage.OutputTokenCount,
            usage.ReasoningTokenCount);
    }

    private static void WriteUsage(
        Utf8JsonWriter writer,
        string name,
        long inputTokens,
        long outputTokens,
        long? reasoningTokens)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("inputTokens", inputTokens);
        writer.WriteNumber("outputTokens", outputTokens);
        if (reasoningTokens is long reasoning)
        {
            writer.WriteNumber("reasoningTokens", reasoning);
        }

        writer.WriteEndObject();
    }

    private void Emit(string type) => Emit(type, static _ => { });

    private void Emit(string type, Action<Utf8JsonWriter> write)
    {
        _buffer.ResetWrittenCount();
        using (var writer = new Utf8JsonWriter(_buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteNumber("sequence", ++_sequence);

            writer.WriteString(
                "timestamp",
                DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            if (_sessionId.Length > 0)
            {
                writer.WriteString("sessionID", _sessionId);
            }

            write(writer);
            writer.WriteEndObject();
        }

        _output.WriteLine(Encoding.UTF8.GetString(_buffer.WrittenSpan));
        if (_buffer.Capacity > MaximumRetainedCapacity)
        {
            _buffer = new ArrayBufferWriter<byte>();
        }
    }
}
