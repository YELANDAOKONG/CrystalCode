using System.Text;

using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Run.Interfaces;
using CrystalCode.Terminal;

namespace CrystalCode.Run;

/// <summary>
/// Readable plain-text trace for one unattended run. Tool bodies are shortened.
/// Thinking text is kept only when requested. With that request, each assistant
/// reply is labeled so a blank line inside the thinking cannot hide the reply.
/// The observer is called from the turn thread.
/// </summary>
internal sealed class RunLog : IRunLog
{
    private readonly TextWriter _output;
    private readonly bool _showThinking;
    private readonly object _gate = new();
    private readonly StringBuilder _reply = new();
    private readonly StringBuilder _thinking = new();
    private readonly ReasoningStreamText _thinkingText = new();
    private readonly Dictionary<string, ToolCall> _calls = new(StringComparer.Ordinal);
    private bool _wrote;

    public RunLog(TextWriter output, bool showThinking)
    {
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
        _showThinking = showThinking;
    }

    public void BindSession(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
    }

    public void Finish(RunResult result)
    {
        var status = result.PlainStatus;
        var hint = result.Closure?.Hint;
        lock (_gate)
        {
            Flush();
            if (status is not null)
            {
                WriteBreak();
                _output.WriteLine("[Stopped] " + status);
                _wrote = true;
            }

            if (hint is not null)
            {
                _output.WriteLine();
                _output.WriteLine(hint);
            }
        }
    }

    public void OnEvent(SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        lock (_gate)
        {
            switch (sessionEvent)
            {
                case ChildSessionChanged child:
                    if (child.Child.Status is not ("running" or "queued"))
                    {
                        Flush();
                        WriteSection($"[Child {child.Child.Id} · {child.Child.Agent}]",
                            $"{child.Child.Label}: {child.Child.Status}\n"
                            + $"Input {child.Child.CumulativeUsage?.InputTokenCount.ToString() ?? "?"} / "
                            + $"Output {child.Child.CumulativeUsage?.OutputTokenCount.ToString() ?? "?"}");
                    }
                    break;
                case ChildEventReceived child when child.Event is RetryScheduled retry:
                    WriteSection($"[Child {child.ChildSessionId}]", $"Retry {retry.Attempt.Attempt}: {retry.Attempt.Message}");
                    break;
                case StreamReceived received:
                    Apply(received.StreamEvent);
                    break;
                case ToolCallsIssued issued:
                    Flush();
                    foreach (var call in issued.Calls)
                    {
                        _calls[call.CallId] = call;
                    }

                    break;
                case ToolResultsReceived received:
                    Flush();
                    foreach (var result in received.Results)
                    {
                        _calls.Remove(result.CallId, out var call);
                        WriteTool(call, result);
                    }

                    break;
                case ErrorWritten error:
                    Flush();
                    WriteSection("[Error]", error.Text);
                    break;
                case NoteWritten note:
                    Flush();
                    WriteSection("[Note]", note.Text);
                    break;
                case PursueChecked pursueChecked:
                    Flush();
                    WriteSection("[Pursue]", $"Check {pursueChecked.Index}: {pursueChecked.Verdict}. {pursueChecked.Reason}");
                    break;
                case PursueChanged { Pursue: { Status: not Engine.Sessions.Pursue.PursueStatus.Active } stopped }:
                    Flush();
                    WriteSection("[Pursue]", Engine.Sessions.Pursue.PursueState.StatusToken(stopped.Status) + " (" + stopped.ReasonCode + "). " + stopped.Reason);
                    break;
                case TurnStarted:
                    _calls.Clear();
                    break;
                case TurnFinished:
                    Flush();
                    _calls.Clear();
                    break;
                case ModelRoundClosed:
                    Flush();
                    break;
                case RetryScheduled retry:
                    _reply.Clear();
                    _thinking.Clear();
                    _thinkingText.Reset();
                    WriteSection("[Retry]", $"Attempt {retry.Attempt.Attempt}: {retry.Attempt.Message}");
                    break;
                default:
                    break;
            }
        }
    }

    private void Apply(ChatStreamEvent streamEvent)
    {
        switch (streamEvent)
        {
            case ChatTextDelta text when text.Text.Length > 0:
                _reply.Append(text.Text);
                break;
            case ChatReasoningTextDelta reasoning when _showThinking && reasoning.Text.Length > 0:
                _thinking.Append(_thinkingText.Next(reasoning));
                break;
            default:
                break;
        }
    }

    private void Flush()
    {
        _thinkingText.Reset();
        if (_thinking.Length > 0)
        {
            var thinking = _thinking.ToString();
            _thinking.Clear();
            WriteSection("[Thinking]", thinking);
        }

        if (_reply.Length == 0)
        {
            return;
        }

        var text = _reply.ToString();
        _reply.Clear();
        if (_showThinking && Normalize(text).Length > 0)
        {
            WriteSection("[Assistant]", text);
            return;
        }

        WriteParagraph(text);
    }

    private void WriteTool(ToolCall? call, ToolResult result)
    {
        var summary = call is null ? "Tool" : Summary(call);
        var body = Indent(RunToolBody.Format(call?.Name, result.Status, result.Text));
        WriteSection(Heading(summary), body);
    }

    private void WriteParagraph(string text)
    {
        var normalized = Normalize(text);
        if (normalized.Length == 0)
        {
            return;
        }

        WriteBreak();
        WriteNormalized(normalized);
        _wrote = true;
    }

    private void WriteSection(string label, string body)
    {
        var normalized = Normalize(body);
        WriteBreak();
        _output.WriteLine(label);
        if (normalized.Length > 0)
        {
            WriteNormalized(normalized);
        }

        _wrote = true;
    }

    private void WriteBreak()
    {
        if (_wrote)
        {
            _output.WriteLine();
        }
    }

    private void WriteNormalized(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            _output.WriteLine(line);
        }
    }

    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');

    private static string Indent(string text)
    {
        if (text.Length == 0)
        {
            return text;
        }

        var lines = text.Split('\n');
        var builder = new StringBuilder();
        for (var index = 0; index < lines.Length; index++)
        {
            if (index > 0)
            {
                builder.Append('\n');
            }

            if (lines[index].Length > 0)
            {
                builder.Append("  ");
                builder.Append(lines[index]);
            }
        }

        return builder.ToString();
    }

    private static string Heading(string summary)
    {
        var split = summary.IndexOf("  ", StringComparison.Ordinal);
        if (split < 0)
        {
            return "[" + summary + "]";
        }

        return "[" + summary[..split] + "] " + summary[(split + 2)..];
    }

    private static string Summary(ToolCall call)
    {
        var name = string.IsNullOrWhiteSpace(call.Name) ? "tool" : call.Name;
        try
        {
            return ToolCallText.Summary(name, call.Arguments ?? string.Empty);
        }
        catch (ArgumentException)
        {
            return name;
        }
    }
}
