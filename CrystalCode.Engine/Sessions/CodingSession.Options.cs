using System.Globalization;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Arguments;

namespace CrystalCode.Engine.Sessions;

public sealed partial class CodingSession
{
    internal async Task<SessionSettingResult> SetOptionAsync(
        string id, string value, bool operationInProgress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var option = ListOptions().FirstOrDefault(option => option.Id == id);
        if (option is null)
        {
            return new(false, "No such option  " + id, InvalidValue: true);
        }

        if (option.FindSelectableValue(value) is null)
        {
            return new(false, "value is not offered for " + option.Name + ".", InvalidValue: true);
        }

        var capture = new SessionInputCapture();
        using var scope = CaptureInput(capture);
        _recall.Close();
        var busy = SettingsBusy || operationInProgress;
        if (IsAgentOption(id))
        {
            if (!RefuseBusyAgentChange(busy))
            {
                SetAgentOption(id, value);
            }
        }
        else if (busy && id is not (
            "mode" or "model" or "thinking" or "context" or "tier" or "speed" or "approval"
            or "approval_thinking" or "extended_thinking" or "estimated_tokens"))
        {
            Error("Finish the current turn before changing " + option.Name + ".");
        }
        else if (id == "model")
        {
            await SelectModelAsync(OptionModel(value), busy, cancellationToken);
        }
        else
        {
            ApplyOption(id, value);
        }

        return new(capture.Pending, capture.Error);
    }

    internal SessionSettingResult SetPursueLimit(string name, int? value, bool operationInProgress)
    {
        if (!_pursueSettings.TrySelectLimit(name, value, out var next, out var error))
        {
            return new(false, error, InvalidValue: true);
        }

        var capture = new SessionInputCapture();
        using var scope = CaptureInput(capture);
        _recall.Close();
        if (SettingsBusy || operationInProgress)
        {
            Error("Finish the current turn before changing pursue limits.");
        }
        else
        {
            _pursueSettings.ApplyLimits(next);
        }

        return new(false, capture.Error);
    }

    private void ApplyOption(string id, string value)
    {
        var enabled = value == SessionOptionCatalog.On;
        switch (id)
        {
            case "mode":
                var busy = ReloadModesIfIdle();
                SelectMode(value, announce: !busy);
                break;
            case "thinking":
                ChangeThinking(value);
                break;
            case "context":
                SelectContext(int.Parse(value, CultureInfo.InvariantCulture));
                break;
            case "tier" or "speed":
                SelectCatalogSlot(serviceTier: id == "tier", value == SessionOptionCatalog.Unset ? null : value);
                break;
            case "approval":
                SelectApproval(ApprovalMode.Parse(value));
                break;
            case "approval_model_enabled" or "extended_approval":
                _reviewers.SetModelEnabled(extended: id == "extended_approval", enabled);
                break;
            case "approval_model" or "extended_model":
                _reviewers.SelectModel(extended: id == "extended_model", OptionModel(value));
                break;
            case "compaction_model_enabled":
                _compaction.SetModelEnabled(enabled);
                break;
            case "compaction_model":
                _compaction.SelectModel(OptionModel(value));
                break;
            case "micro_compaction":
                _compaction.ChangeMicro(enabled);
                break;
            case "topic":
                _topic.ChangeModel(new(TopicArguments.Action.Switch, Enabled: enabled));
                break;
            case "topic_model":
                _topic.ChangeModel(new(TopicArguments.Action.Model), OptionModelOrSession(value));
                break;
            case "pursue_model":
                _pursueSettings.ChangeModel(new(PursueArguments.Action.Model), OptionModelOrSession(value));
                break;
            case "pursue_compaction_model":
                _pursueSettings.ChangeCompaction(new(PursueArguments.Action.Compaction, Number: PursueArguments.CompactionModel),
                    OptionModelOrSession(value));
                break;
            case "prompt_set":
                SelectPromptSet(value);
                break;
            case "estimated_tokens":
                _preferences.SetEstimatedTokens(enabled);
                break;
            case "token_estimator":
                SelectEstimator(ListEstimators().First(choice => choice.ToString() == value));
                break;
            case "native_tools":
                SelectNativeToolsEnabled(enabled);
                break;
            default:
                if (!TrySetResourceModelOption(id, value) && !TrySetModelTuning(id, value))
                {
                    throw new InvalidOperationException("The offered option has no setting operation: " + id);
                }

                break;
        }
    }

    private static bool IsAgentOption(string id) =>
        id == "agents" || id.StartsWith("agent_default_", StringComparison.Ordinal);

    private void SetAgentOption(string id, string value) => RunAgentChange(() =>
    {
        var settings = _settings.Agents;
        switch (id)
        {
            case "agents":
                SetAgentsEnabled(value == SessionOptionCatalog.On);
                break;
            case "agent_default_model_enabled":
                SetAgentDefaultEnabled(value == SessionOptionCatalog.On, settings.DefaultModel);
                break;
            case "agent_default_model":
                SetAgentDefaultModel(OptionModel(value), settings);
                break;
            default:
                SetAgentDefaultTuning(settings.DefaultModel, id["agent_default_".Length..], value);
                break;
        }

        RefreshAgentSettings();
    });

    private bool TrySetResourceModelOption(string id, string value)
    {
        var separator = id.IndexOf('_');
        if (separator < 0 || !ResourceKinds.TryParse(id[..separator], out var kind))
        {
            return false;
        }

        switch (id[(separator + 1)..])
        {
            case "model_enabled":
                _resourceModels.ChangeModel(new(ResourceModelArguments.Action.Switch, kind, Enabled: value == SessionOptionCatalog.On));
                return true;
            case "model":
                _resourceModels.ChangeModel(new(ResourceModelArguments.Action.Model, kind), OptionModel(value));
                return true;
            default:
                return false;
        }
    }

    private bool TrySetModelTuning(string id, string value)
    {
        var separator = id.LastIndexOf('_');
        if (separator < 0)
        {
            return false;
        }

        var target = id[..separator];
        var field = id[(separator + 1)..];
        var slot = field switch
        {
            "tier" => new ApprovalSlotArguments.Request(SideModelSlot.ServiceTier, value),
            "speed" => new ApprovalSlotArguments.Request(SideModelSlot.Speed, value),
            "context" => new ApprovalSlotArguments.Request(SideModelSlot.Context, value),
            _ => (ApprovalSlotArguments.Request?)null
        };
        if (field != "thinking" && slot is null)
        {
            return false;
        }

        switch (target)
        {
            case "approval" or "extended":
                var extended = target == "extended";
                if (slot is { } reviewerSlot)
                {
                    _reviewers.ChangeSlot(extended, reviewerSlot);
                }
                else
                {
                    _reviewers.ChangeThinking(extended, value);
                }

                return true;
            case "compaction":
                if (slot is { } compactionSlot)
                {
                    _compaction.ChangeSlot(compactionSlot);
                }
                else
                {
                    _compaction.ChangeThinking(new(value));
                }

                return true;
            case "topic":
                _topic.ChangeModel(slot is { } topicSlot
                    ? new(TopicArguments.Action.Slot, Slot: topicSlot)
                    : new(TopicArguments.Action.Thinking, Value: value));
                return true;
            case "pursue":
                _pursueSettings.ChangeModel(slot is { } pursueSlot
                    ? new(PursueArguments.Action.Slot, Slot: pursueSlot)
                    : new(PursueArguments.Action.Thinking, Value: value));
                return true;
            case "pursue_compaction":
                _pursueSettings.ChangeCompaction(slot is { } pursueCompactionSlot
                    ? new(PursueArguments.Action.Compaction, Slot: pursueCompactionSlot, Number: PursueArguments.CompactionSlot)
                    : new(PursueArguments.Action.Compaction, Value: value, Number: PursueArguments.CompactionThinking));
                return true;
            default:
                if (!ResourceKinds.TryParse(target, out var kind))
                {
                    return false;
                }

                _resourceModels.ChangeModel(slot is { } resourceSlot
                    ? new(ResourceModelArguments.Action.Slot, kind, Slot: resourceSlot)
                    : new(ResourceModelArguments.Action.Thinking, kind, Value: value));
                return true;
        }
    }

    private static ModelSelection? OptionModelOrSession(string value) =>
        value == SessionOptionCatalog.SessionModel ? null : OptionModel(value);

    private static ModelSelection OptionModel(string value)
    {
        // The first slash separates the provider from the opaque, catalog-validated model id.
        var separator = value.IndexOf('/');
        return new(new ProviderName(value[..separator]), value[(separator + 1)..]);
    }
}
