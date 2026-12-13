using System.Text.Json;

using Crystal.Chat;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Server.Wire;

namespace CrystalCode.Server.Events;

/// <summary>Folds parent progress independently of the bounded event log.</summary>
internal sealed class ProgressClock(TimeProvider time)
{
    private string? _phase;
    private string? _detail;
    private string? _loadingName;
    private long _started;
    private bool _turnActive;
    private RetryScheduled? _retry;

    public void Apply(SessionEvent item)
    {
        switch (item)
        {
            case TurnStarted:
                _turnActive = true;
                Set("waiting", restart: true);
                break;
            case TurnFinished or ErrorWritten { TurnFailure: true } or ConversationCleared or HistoryReplayed:
                _turnActive = false;
                Set(null);
                break;
            case ActivityChanged { Activity: SessionActivity.Idle }:
                if (_phase is "activity" or "loading")
                {
                    Set(_turnActive ? "waiting" : null);
                }
                break;
            case ActivityChanged { Activity: SessionActivity.WaitingForModel } or ToolResultsReceived:
                Set("waiting");
                break;
            case ActivityChanged activity:
                Set("activity", WireEvents.ActivityName(activity.Activity));
                break;
            case LoadingProgressed loading when _phase == "loading"
                || (_phase == "activity" && _detail is "loading_tools" or "loading_plugins"):
                Set("loading", WireEvents.LoadingKindName(loading.Kind), restart: _loadingName != loading.Name);
                _loadingName = loading.Name;
                break;
            case StreamReceived { StreamEvent: ChatReasoningTextDelta { CandidateIndex: 0 } }:
                Set("thinking");
                break;
            case StreamReceived { StreamEvent: ChatTextDelta { CandidateIndex: 0 } }:
                Set("writing");
                break;
            case StreamReceived { StreamEvent: ChatToolCallDelta { CandidateIndex: 0 } call }:
                Set("calling", restart: call.NameDelta.Length > 0);
                break;
            case ToolCallsIssued calls when calls.Calls.Count > 0:
                Set("running", calls.Calls[0].Name);
                break;
            case ApprovalPassed passed:
                Set("running", passed.Call.Name);
                break;
            case ApprovalReviewing reviewing:
                Set("reviewing", reviewing.Stage.Value);
                break;
            case RetryScheduled retry:
                Set("retrying", restart: true);
                _retry = retry;
                break;
            default:
                break;
        }
    }

    private void Set(string? phase, string? detail = null, bool restart = false)
    {
        if (restart || _phase != phase || _detail != detail)
        {
            _started = time.GetTimestamp();
            _phase = phase;
            _detail = detail;
            _retry = null;
            _loadingName = null;
        }
    }

    public void Write(Utf8JsonWriter writer)
    {
        if (_phase is null)
        {
            return;
        }

        writer.WriteStartObject("progress");
        writer.WriteString("phase", _phase);
        writer.WriteNumber("elapsedMilliseconds", (long)time.GetElapsedTime(_started).TotalMilliseconds);
        if (_detail is not null)
        {
            writer.WriteString("detail", _detail);
        }
        if (_loadingName is not null)
        {
            writer.WriteString("name", _loadingName);
        }
        if (_retry is not null)
        {
            writer.WriteNumber("attempt", _retry.Attempt.Attempt);
            writer.WriteNumber("delayMilliseconds", (long)_retry.Attempt.Delay.TotalMilliseconds);
        }
        writer.WriteEndObject();
    }
}
