using System.Text;

using Spectre.Console;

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
    private readonly StringWriter? _formattedOutput;
    private readonly IAnsiConsole? _console;
    private readonly bool _colorOutput;
    private readonly ReasoningStreamText _thinkingText = new();
    private readonly Dictionary<string, ToolCall> _calls = new(StringComparer.Ordinal);
    private bool _wrote;
    private int _round;

    public RunLog(TextWriter output, bool showThinking, bool richFormatting = false, bool colorOutput = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
        _showThinking = showThinking;
        _colorOutput = colorOutput;
        if (richFormatting)
        {
            _formattedOutput = new StringWriter();
            _console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(_formattedOutput),
                Ansi = colorOutput ? AnsiSupport.Yes : AnsiSupport.No,
                ColorSystem = colorOutput ? ColorSystemSupport.Standard : ColorSystemSupport.NoColors
            });
        }
    }

    public void BindSession(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
    }

    public void Finish(RunResult result)
    {
        var hint = result.Closure?.Hint;
        lock (_gate)
        {
            Flush();
            var status = RunExit.Token(result.Code);
            var detail = result.PlainStatus ?? (result.Reason == status ? null : result.Reason);
            WriteSection("[Run]", detail is null ? Humanize(status) : $"{Humanize(status)} ({Humanize(detail)})");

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
                case ModelRoundStarted:
                    _round++;
                    break;
                case ModelRoundFinished round:
                    Flush();
                    WriteSection($"[Round ({_round})]", FormatRound(round));
                    break;
                case ApprovalReviewing reviewing:
                    Flush();
                    var toolName = string.IsNullOrWhiteSpace(reviewing.Call.Name) ? "tool" : reviewing.Call.Name;
                    WriteSection("[Approval]", $"Reviewing {toolName} ({Humanize(reviewing.Stage.Value)})");
                    break;
                case ApprovalDecisionReported decision:
                    Flush();
                    var approval = $"{Humanize(decision.Stage)}: {Humanize(decision.Outcome)}";
                    if (!string.Equals(decision.Reason, decision.Stage, StringComparison.OrdinalIgnoreCase))
                    {
                        approval += $" ({Humanize(decision.Reason)})";
                    }

                    WriteSection("[Approval]", approval);
                    break;
                case OperatorInputUnavailable unavailable:
                    Flush();
                    WriteSection("[Input Unavailable]", unavailable.Source);
                    break;
                case CompactionStarted compaction:
                    Flush();
                    WriteSection("[Compaction]", compaction.Manual ? "Started (Manual)" : "Started");
                    break;
                case CompactionFinished compaction:
                    Flush();
                    WriteSection("[Compaction]", Humanize(compaction.Status));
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
                    WriteSection("[Error]", error.Failure?.ToDisplayText() ?? error.Text);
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
                case TurnFinished finished:
                    Flush();
                    _calls.Clear();
                    WriteSection("[Turn]", FormatTurn(finished));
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

    private static string FormatRound(ModelRoundFinished round)
    {
        var summary = Humanize(round.Reason);
        if (round.Usage is { } usage)
        {
            summary += " · " + FormatUsage(usage);
        }

        return summary;
    }

    private static string FormatTurn(TurnFinished finished)
    {
        var result = finished.Result;
        var summary = $"{Humanize(result.StopReason.Value)} · {result.ModelCallCount} model calls · {result.ToolCallCount} tool calls";
        if (result.AccumulatedUsage is { } usage)
        {
            summary += " · Turn " + FormatUsage(usage);
        }

        if (finished.CumulativeUsage is { } cumulative)
        {
            summary += " · Session " + FormatUsage(cumulative);
        }

        return summary;
    }

    private static string Humanize(string value)
    {
        var text = value.Replace('_', ' ');
        return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static string FormatUsage(Crystal.TokenUsage usage)
    {
        var summary = $"Input {usage.InputTokenCount} / Output {usage.OutputTokenCount}";
        if (usage.ReasoningTokenCount is { } reasoning)
        {
            summary += $" / Reasoning {reasoning}";
        }

        return summary;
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
        if (_console is null || !_colorOutput)
        {
            _output.WriteLine(label);
        }
        else
        {
            WriteFormattedLine($"[{StyleFor(label)}]{Markup.Escape(label)}[/]");
        }

        if (normalized.Length > 0)
        {
            WriteNormalized(normalized, indent: _console is not null);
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

    private void WriteNormalized(string text, bool indent = false)
    {
        foreach (var line in text.Split('\n'))
        {
            _output.WriteLine(indent && line.Length > 0 ? "  " + line : line);
        }
    }

    private static string StyleFor(string label) => label switch
    {
        "[Approval]" => "bold yellow",
        "[Compaction]" => "bold magenta",
        "[Error]" or "[Input Unavailable]" => "bold red",
        "[Run]" or "[Turn]" => "bold cyan",
        _ when label.StartsWith("[Round (", StringComparison.Ordinal) => "bold cyan",
        _ => "bold blue"
    };

    private void WriteFormattedLine(string markup)
    {
        _formattedOutput!.GetStringBuilder().Clear();
        _console!.MarkupLine(markup);
        _output.WriteLine(_formattedOutput.ToString().TrimEnd('\r', '\n'));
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
